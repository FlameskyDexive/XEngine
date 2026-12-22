// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

using FairyGUI.Utils;

using XEngine.Async;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace FairyGUI
{
    /// <summary>
    /// Binary FairyGUI package loader (<c>_fui.bytes</c>, magic <c>0x46475549</c>, v1 &amp; v2+).
    /// Supports loading from byte arrays + custom <see cref="LoadResource"/> delegates, filesystem
    /// paths (auto-loading sibling PNG/JPG atlases and WAV/OGG sounds), and async over <see cref="XTask"/>.
    /// </summary>
    public class UIPackage
    {
        public static bool unloadBundleByFGUI = true;
        public static event Action<PackageItem>? onReleaseResource;

        public string id { get; private set; } = string.Empty;
        public string name { get; private set; } = string.Empty;

        public delegate object? LoadResource(string name, string extension, Type type, out DestroyMethod destroyMethod);
        public delegate void LoadResourceAsync(string name, string extension, Type type, PackageItem item);
        public delegate void CreateObjectCallback(GObject? result);

        private readonly List<PackageItem> _items;
        private readonly Dictionary<string, PackageItem> _itemsById;
        private readonly Dictionary<string, PackageItem> _itemsByName;
        private Dictionary<string, string>[] _dependencies = Array.Empty<Dictionary<string, string>>();
        private string? _assetPath;
        private string[]? _branches;
        internal int _branchIndex;
        private string? _customId;
        private LoadResource? _loadFunc;
        private LoadResourceAsync? _loadAsyncFunc;

        private sealed class AtlasSprite
        {
            public PackageItem atlas = null!;
            public Rect rect = new Rect();
            public Vector2 offset = new Vector2();
            public Vector2 originalSize = new Vector2();
            public bool rotated;
        }

        private readonly Dictionary<string, AtlasSprite> _sprites;

        private static readonly Dictionary<string, UIPackage> _packageInstById = new();
        private static readonly Dictionary<string, UIPackage> _packageInstByName = new();
        private static readonly List<UIPackage> _packageList = new();
        private static string? _branch;
        private static readonly Dictionary<string, string> _vars = new();

        internal static int _constructing;

        public const string URL_PREFIX = "ui://";

        /// <summary>Optional hook for Node 7 Spine skeleton loading inside <see cref="UIPackage"/>.</summary>
        internal static Action<UIPackage, PackageItem, LoadResource?, LoadResourceAsync?>? CustomLoadSpine;

        /// <summary>Optional global asset resolver override (e.g. XEngine AssetDatabase / AssetBundle loader).</summary>
        public static LoadResource? DefaultResourceLoader;

        static UIPackage()
        {
            FairyRuntimeSettings.resolvePackageFont = url => GetItemAssetByURL(url) as BaseFont;
            FairyRuntimeSettings.onApplicationQuitCleanup = RemoveAllPackages;
        }

        private static object? LoadFromFilesystem(string nameWithoutExt, string extension, Type type, out DestroyMethod destroyMethod)
        {
            destroyMethod = DestroyMethod.Destroy;

            string fullPath = nameWithoutExt + extension;
            if (!File.Exists(fullPath))
            {
                // Try matching alternate extensions when .fui stores .png/.bytes
                if (type == typeof(byte[]) && File.Exists(nameWithoutExt + ".bytes"))
                    fullPath = nameWithoutExt + ".bytes";
                else if (type == typeof(byte[]) && File.Exists(nameWithoutExt + ".fui"))
                    fullPath = nameWithoutExt + ".fui";
                else if (type == typeof(Texture2D) || type == typeof(Texture))
                {
                    if (File.Exists(nameWithoutExt + ".png"))
                        fullPath = nameWithoutExt + ".png";
                    else if (File.Exists(nameWithoutExt + ".jpg"))
                        fullPath = nameWithoutExt + ".jpg";
                    else
                        return null;
                }
                else
                {
                    return null;
                }
            }

            if (type == typeof(byte[]))
                return File.ReadAllBytes(fullPath);

            if (type == typeof(Texture2D) || type == typeof(Texture))
            {
                if (Graphics.Device == null)
                    return null;
                return Texture2D.FromFile(fullPath, generateMipmaps: false, srgbSampling: false);
            }

            if (type == typeof(AudioClip))
            {
                try
                {
                    return new AudioClip(fullPath, streamFromDisk: false);
                }
                catch
                {
                    return null;
                }
            }

            return null;
        }

        public UIPackage()
        {
            _items = new List<PackageItem>();
            _itemsById = new Dictionary<string, PackageItem>();
            _itemsByName = new Dictionary<string, PackageItem>();
            _sprites = new Dictionary<string, AtlasSprite>();
            _branchIndex = -1;
        }

        public static string? branch
        {
            get => _branch;
            set
            {
                _branch = value;
                bool empty = string.IsNullOrEmpty(_branch);
                foreach (KeyValuePair<string, UIPackage> kv in _packageInstById)
                {
                    UIPackage pkg = kv.Value;
                    if (empty)
                        pkg._branchIndex = -1;
                    else if (pkg._branches != null)
                        pkg._branchIndex = Array.IndexOf(pkg._branches, value);
                }
            }
        }

        public static string? GetVar(string key)
            => _vars.TryGetValue(key, out string? value) ? value : null;

        public static void SetVar(string key, string? value)
        {
            if (value == null)
                _vars.Remove(key);
            else
                _vars[key] = value;
        }

        public static UIPackage? GetById(string id)
            => _packageInstById.TryGetValue(id, out UIPackage? pkg) ? pkg : null;

        public static UIPackage? GetByName(string name)
            => _packageInstByName.TryGetValue(name, out UIPackage? pkg) ? pkg : null;

        /// <summary>
        /// Loads a UI package from a filesystem or project path (accepts either a prefix like
        /// <c>"path/to/Basics"</c> or a direct <c>"path/to/Basics_fui.bytes"</c> / <c>".fui"</c> file path).
        /// </summary>
        public static UIPackage? AddPackage(string descFilePath)
        {
            if (string.IsNullOrEmpty(descFilePath))
                return null;

            string prefix = NormalizePackagePrefix(descFilePath);
            LoadResource loader = DefaultResourceLoader ?? LoadFromFilesystem;
            return AddPackage(prefix, loader);
        }

        public static UIPackage? AddPackage(string assetPath, LoadResource loadFunc)
        {
            if (_packageInstById.TryGetValue(assetPath, out UIPackage? existing))
                return existing;

            object? raw = loadFunc(assetPath + "_fui", ".bytes", typeof(byte[]), out _);
            if (raw == null)
                raw = loadFunc(assetPath, ".fui", typeof(byte[]), out _);

            byte[]? bytes = raw as byte[];
            if (bytes == null)
                throw new Exception("FairyGUI: Cannot load ui package in '" + assetPath + "'");

            ByteBuffer buffer = new ByteBuffer(bytes);
            UIPackage pkg = new UIPackage
            {
                _loadFunc = loadFunc,
                _assetPath = assetPath
            };

            if (!pkg.LoadPackage(buffer, assetPath))
                return null;

            _packageInstById[pkg.id] = pkg;
            _packageInstByName[pkg.name] = pkg;
            _packageInstById[assetPath] = pkg;
            _packageList.Add(pkg);
            return pkg;
        }

        public static UIPackage? AddPackage(byte[] descData, string assetNamePrefix, LoadResource loadFunc)
        {
            ByteBuffer buffer = new ByteBuffer(descData);
            UIPackage pkg = new UIPackage { _loadFunc = loadFunc };
            if (!pkg.LoadPackage(buffer, assetNamePrefix ?? string.Empty))
                return null;

            _packageInstById[pkg.id] = pkg;
            _packageInstByName[pkg.name] = pkg;
            _packageList.Add(pkg);
            return pkg;
        }

        public static UIPackage? AddPackage(byte[] descData, string assetNamePrefix, LoadResourceAsync loadFunc)
        {
            ByteBuffer buffer = new ByteBuffer(descData);
            UIPackage pkg = new UIPackage { _loadAsyncFunc = loadFunc };
            if (!pkg.LoadPackage(buffer, assetNamePrefix ?? string.Empty))
                return null;

            _packageInstById[pkg.id] = pkg;
            _packageInstByName[pkg.name] = pkg;
            _packageList.Add(pkg);
            return pkg;
        }

        /// <summary>Loads a UI package asynchronously on the XTask frame loop.</summary>
        public static async XTask<UIPackage?> AddPackageAsync(string descFilePath, CancellationToken cancellationToken = default)
        {
            await XTask.NextFrame(FrameTiming.Update, cancellationToken);
            return AddPackage(descFilePath);
        }

        public static void RemovePackage(string packageIdOrName)
        {
            UIPackage? pkg = null;
            if (!_packageInstById.TryGetValue(packageIdOrName, out pkg))
            {
                if (!_packageInstByName.TryGetValue(packageIdOrName, out pkg))
                    throw new Exception("FairyGUI: '" + packageIdOrName + "' is not a valid package name or id.");
            }

            pkg.Dispose();
            _packageInstById.Remove(pkg.id);
            if (pkg._customId != null)
                _packageInstById.Remove(pkg._customId);
            if (pkg._assetPath != null)
                _packageInstById.Remove(pkg._assetPath);
            _packageInstByName.Remove(pkg.name);
            _packageList.Remove(pkg);
        }

        public static void RemoveAllPackages()
        {
            if (_packageList.Count > 0)
            {
                UIPackage[] pkgList = _packageList.ToArray();
                for (int i = 0; i < pkgList.Length; i++)
                    pkgList[i].Dispose();
            }
            _packageList.Clear();
            _packageInstById.Clear();
            _packageInstByName.Clear();
        }

        public static List<UIPackage> GetPackages() => _packageList;

        public static GObject? CreateObject(string pkgName, string resName)
        {
            UIPackage? pkg = GetByName(pkgName);
            if (pkg != null)
                return pkg.CreateObject(resName);

            Debug.LogError("FairyGUI: package not found - " + pkgName);
            return null;
        }

        public static GObject? CreateObject(string pkgName, string resName, Type userClass)
        {
            UIPackage? pkg = GetByName(pkgName);
            if (pkg != null)
                return pkg.CreateObject(resName, userClass);

            Debug.LogError("FairyGUI: package not found - " + pkgName);
            return null;
        }

        public static GObject? CreateObjectFromURL(string url)
        {
            PackageItem? pi = GetItemByURL(url);
            if (pi != null)
                return pi.owner.CreateObject(pi, null);

            Debug.LogError("FairyGUI: resource not found - " + url);
            return null;
        }

        public static GObject? CreateObjectFromURL(string url, Type userClass)
        {
            PackageItem? pi = GetItemByURL(url);
            if (pi != null)
                return pi.owner.CreateObject(pi, userClass);

            Debug.LogError("FairyGUI: resource not found - " + url);
            return null;
        }

        public static void CreateObjectAsync(string pkgName, string resName, CreateObjectCallback callback)
        {
            UIPackage? pkg = GetByName(pkgName);
            if (pkg != null)
                pkg.CreateObjectAsync(resName, callback);
            else
                Debug.LogError("FairyGUI: package not found - " + pkgName);
        }

        public static void CreateObjectFromURL(string url, CreateObjectCallback callback)
        {
            PackageItem? pi = GetItemByURL(url);
            if (pi != null)
                AsyncCreationHelper.CreateObject(pi, callback);
            else
                Debug.LogError("FairyGUI: resource not found - " + url);
        }

        public static object? GetItemAsset(string pkgName, string resName)
        {
            UIPackage? pkg = GetByName(pkgName);
            return pkg?.GetItemAsset(resName);
        }

        public static object? GetItemAssetByURL(string url)
        {
            PackageItem? item = GetItemByURL(url);
            return item?.owner.GetItemAsset(item);
        }

        public static string? GetItemURL(string pkgName, string resName)
        {
            UIPackage? pkg = GetByName(pkgName);
            if (pkg == null)
                return null;

            if (!pkg._itemsByName.TryGetValue(resName, out PackageItem? pi))
                return null;

            return URL_PREFIX + pkg.id + pi.id;
        }

        public static PackageItem? GetItemByURL(string? url)
        {
            if (url == null)
                return null;

            int pos1 = url.IndexOf("//", StringComparison.Ordinal);
            if (pos1 == -1)
                return null;

            int pos2 = url.IndexOf('/', pos1 + 2);
            if (pos2 == -1)
            {
                if (url.Length > 13)
                {
                    string pkgId = url.Substring(5, 8);
                    UIPackage? pkg = GetById(pkgId);
                    if (pkg != null)
                    {
                        string srcId = url.Substring(13);
                        return pkg.GetItem(srcId);
                    }
                }
            }
            else
            {
                string pkgName = url.Substring(pos1 + 2, pos2 - pos1 - 2);
                UIPackage? pkg = GetByName(pkgName);
                if (pkg != null)
                {
                    string srcName = url.Substring(pos2 + 1);
                    return pkg.GetItemByName(srcName);
                }
            }

            return null;
        }

        public static string? NormalizeURL(string? url)
        {
            if (url == null)
                return null;

            int pos1 = url.IndexOf("//", StringComparison.Ordinal);
            if (pos1 == -1)
                return null;

            int pos2 = url.IndexOf('/', pos1 + 2);
            if (pos2 == -1)
                return url;

            string pkgName = url.Substring(pos1 + 2, pos2 - pos1 - 2);
            string srcName = url.Substring(pos2 + 1);
            return GetItemURL(pkgName, srcName);
        }

        public static void SetStringsSource(XML source)
        {
            TranslationHelper.LoadFromXML(source);
        }

        public string? assetPath => _assetPath;

        public string? customId
        {
            get => _customId;
            set
            {
                if (_customId != null)
                    _packageInstById.Remove(_customId);
                _customId = value;
                if (_customId != null)
                    _packageInstById[_customId] = this;
            }
        }

        public Dictionary<string, string>[] dependencies => _dependencies;

        private static string NormalizePackagePrefix(string path)
        {
            string normalized = path.Replace('\\', '/');
            if (normalized.EndsWith("_fui.bytes", StringComparison.OrdinalIgnoreCase))
                return normalized.Substring(0, normalized.Length - "_fui.bytes".Length);
            if (normalized.EndsWith(".fui", StringComparison.OrdinalIgnoreCase))
                return normalized.Substring(0, normalized.Length - ".fui".Length);
            return normalized;
        }

        private bool LoadPackage(ByteBuffer buffer, string assetNamePrefix)
        {
            if (buffer.ReadUint() != 0x46475549)
                throw new Exception("FairyGUI: old or invalid package format found in '" + assetNamePrefix + "'");

            buffer.version = buffer.ReadInt();
            bool ver2 = buffer.version >= 2;
            buffer.ReadBool(); // compressed
            id = buffer.ReadString();
            name = buffer.ReadString();

            if (_packageInstById.TryGetValue(id, out UIPackage? existingPkg) && name != existingPkg.name)
                Debug.LogWarning("FairyGUI: Package conflicts, '" + name + "' and '" + existingPkg.name + "'");

            buffer.Skip(20);
            int indexTablePos = buffer.position;
            int cnt;

            buffer.Seek(indexTablePos, 4);

            cnt = buffer.ReadInt();
            string[] stringTable = new string[cnt];
            for (int i = 0; i < cnt; i++)
                stringTable[i] = buffer.ReadString();
            buffer.stringTable = stringTable;

            if (buffer.Seek(indexTablePos, 5))
            {
                cnt = buffer.ReadInt();
                for (int i = 0; i < cnt; i++)
                {
                    int index = buffer.ReadUshort();
                    int len = buffer.ReadInt();
                    stringTable[index] = buffer.ReadString(len);
                }
            }

            buffer.Seek(indexTablePos, 0);

            cnt = buffer.ReadShort();
            _dependencies = new Dictionary<string, string>[cnt];
            for (int i = 0; i < cnt; i++)
            {
                Dictionary<string, string> kv = new Dictionary<string, string>
                {
                    { "id", buffer.ReadS() ?? string.Empty },
                    { "name", buffer.ReadS() ?? string.Empty }
                };
                _dependencies[i] = kv;
            }

            bool branchIncluded = false;
            if (ver2)
            {
                cnt = buffer.ReadShort();
                if (cnt > 0)
                {
                    _branches = buffer.ReadSArray(cnt);
                    if (!string.IsNullOrEmpty(_branch))
                        _branchIndex = Array.IndexOf(_branches, _branch);
                }
                branchIncluded = cnt > 0;
            }

            buffer.Seek(indexTablePos, 1);

            string assetDir;
            if (assetNamePrefix.Length > 0)
            {
                assetDir = Path.GetDirectoryName(assetNamePrefix)?.Replace('\\', '/') ?? string.Empty;
                if (assetDir.Length > 0)
                    assetDir += "/";
                assetNamePrefix = assetNamePrefix + "_";
            }
            else
            {
                assetDir = string.Empty;
            }

            cnt = buffer.ReadShort();
            for (int i = 0; i < cnt; i++)
            {
                int nextPos = buffer.ReadInt();
                nextPos += buffer.position;

                PackageItem pi = new PackageItem
                {
                    owner = this,
                    type = (PackageItemType)buffer.ReadByte(),
                    id = buffer.ReadS() ?? string.Empty,
                    name = buffer.ReadS() ?? string.Empty
                };
                buffer.ReadS(); // path
                pi.file = buffer.ReadS();
                pi.exported = buffer.ReadBool();
                pi.width = buffer.ReadInt();
                pi.height = buffer.ReadInt();

                switch (pi.type)
                {
                    case PackageItemType.Image:
                        pi.objectType = ObjectType.Image;
                        int scaleOption = buffer.ReadByte();
                        if (scaleOption == 1)
                        {
                            Rect rect = new Rect
                            {
                                x = buffer.ReadInt(),
                                y = buffer.ReadInt(),
                                width = buffer.ReadInt(),
                                height = buffer.ReadInt()
                            };
                            pi.scale9Grid = rect;
                            pi.tileGridIndice = buffer.ReadInt();
                        }
                        else if (scaleOption == 2)
                        {
                            pi.scaleByTile = true;
                        }
                        buffer.ReadBool(); // smoothing
                        break;

                    case PackageItemType.MovieClip:
                        buffer.ReadBool(); // smoothing
                        pi.objectType = ObjectType.MovieClip;
                        pi.rawData = buffer.ReadBuffer();
                        break;

                    case PackageItemType.Font:
                        pi.rawData = buffer.ReadBuffer();
                        break;

                    case PackageItemType.Component:
                        int extension = buffer.ReadByte();
                        pi.objectType = extension > 0 ? (ObjectType)extension : ObjectType.Component;
                        pi.rawData = buffer.ReadBuffer();
                        UIObjectFactory.ResolvePackageItemExtension(pi);
                        break;

                    case PackageItemType.Atlas:
                    case PackageItemType.Sound:
                    case PackageItemType.Misc:
                        pi.file = assetNamePrefix + pi.file;
                        break;

                    case PackageItemType.Spine:
                    case PackageItemType.DragoneBones:
                        pi.file = assetDir + pi.file;
                        pi.skeletonAnchor.x = buffer.ReadFloat();
                        pi.skeletonAnchor.y = buffer.ReadFloat();
                        pi.skeletonLoaders = new HashSet<GObject>();
                        break;
                }

                if (ver2)
                {
                    string? str = buffer.ReadS();
                    if (str != null)
                        pi.name = str + "/" + pi.name;

                    int branchCnt = buffer.ReadByte();
                    if (branchCnt > 0)
                    {
                        if (branchIncluded)
                            pi.branches = buffer.ReadSArray(branchCnt);
                        else
                        {
                            string? branchId = buffer.ReadS();
                            if (branchId != null)
                                _itemsById[branchId] = pi;
                        }
                    }

                    int highResCnt = buffer.ReadByte();
                    if (highResCnt > 0)
                        pi.highResolution = buffer.ReadSArray(highResCnt);
                }

                _items.Add(pi);
                _itemsById[pi.id] = pi;
                if (!string.IsNullOrEmpty(pi.name))
                    _itemsByName[pi.name] = pi;

                buffer.position = nextPos;
            }

            buffer.Seek(indexTablePos, 2);

            cnt = buffer.ReadShort();
            for (int i = 0; i < cnt; i++)
            {
                int nextPos = buffer.ReadUshort();
                nextPos += buffer.position;

                string itemId = buffer.ReadS() ?? string.Empty;
                string atlasId = buffer.ReadS() ?? string.Empty;
                if (_itemsById.TryGetValue(atlasId, out PackageItem? atlasPi))
                {
                    AtlasSprite sprite = new AtlasSprite { atlas = atlasPi };
                    sprite.rect.x = buffer.ReadInt();
                    sprite.rect.y = buffer.ReadInt();
                    sprite.rect.width = buffer.ReadInt();
                    sprite.rect.height = buffer.ReadInt();
                    sprite.rotated = buffer.ReadBool();
                    if (ver2 && buffer.ReadBool())
                    {
                        sprite.offset.x = buffer.ReadInt();
                        sprite.offset.y = buffer.ReadInt();
                        sprite.originalSize.x = buffer.ReadInt();
                        sprite.originalSize.y = buffer.ReadInt();
                    }
                    else if (sprite.rotated)
                    {
                        sprite.originalSize.x = sprite.rect.height;
                        sprite.originalSize.y = sprite.rect.width;
                    }
                    else
                    {
                        sprite.originalSize.x = sprite.rect.width;
                        sprite.originalSize.y = sprite.rect.height;
                    }

                    _sprites[itemId] = sprite;
                }

                buffer.position = nextPos;
            }

            if (buffer.Seek(indexTablePos, 3))
            {
                cnt = buffer.ReadShort();
                for (int i = 0; i < cnt; i++)
                {
                    int nextPos = buffer.ReadInt();
                    nextPos += buffer.position;

                    string? itemId = buffer.ReadS();
                    if (itemId != null && _itemsById.TryGetValue(itemId, out PackageItem? pi) && pi.type == PackageItemType.Image)
                    {
                        pi.pixelHitTestData = new PixelHitTestData();
                        pi.pixelHitTestData.Load(buffer);
                    }

                    buffer.position = nextPos;
                }
            }

            return true;
        }

        public void LoadAllAssets()
        {
            int cnt = _items.Count;
            for (int i = 0; i < cnt; i++)
                GetItemAsset(_items[i]);
        }

        public void UnloadAssets()
        {
            int cnt = _items.Count;
            for (int i = 0; i < cnt; i++)
            {
                PackageItem pi = _items[i];
                if (pi.type == PackageItemType.Atlas)
                    pi.texture?.Unload();
                else if (pi.type == PackageItemType.Sound)
                    pi.audioClip?.Unload();
            }
        }

        public void ReloadAssets()
        {
            int cnt = _items.Count;
            for (int i = 0; i < cnt; i++)
            {
                PackageItem pi = _items[i];
                if (pi.type == PackageItemType.Atlas && pi.texture != null && pi.texture.nativeTexture == null)
                    LoadAtlas(pi);
                else if (pi.type == PackageItemType.Sound && pi.audioClip != null && pi.audioClip.nativeClip == null)
                    LoadSound(pi);
            }
        }

        private void Dispose()
        {
            int cnt = _items.Count;
            for (int i = 0; i < cnt; i++)
            {
                PackageItem pi = _items[i];
                if (pi.type == PackageItemType.Atlas && pi.texture != null)
                {
                    pi.texture.Dispose();
                    pi.texture = null;
                }
                else if (pi.type == PackageItemType.Sound && pi.audioClip != null)
                {
                    pi.audioClip.Unload();
                    pi.audioClip = null;
                }
            }
            _items.Clear();
        }

        public GObject? CreateObject(string resName)
        {
            if (!_itemsByName.TryGetValue(resName, out PackageItem? pi))
            {
                Debug.LogError("FairyGUI: resource not found - " + resName + " in " + name);
                return null;
            }
            return CreateObject(pi, null);
        }

        public GObject? CreateObject(string resName, Type userClass)
        {
            if (!_itemsByName.TryGetValue(resName, out PackageItem? pi))
            {
                Debug.LogError("FairyGUI: resource not found - " + resName + " in " + name);
                return null;
            }
            return CreateObject(pi, userClass);
        }

        public void CreateObjectAsync(string resName, CreateObjectCallback callback)
        {
            if (!_itemsByName.TryGetValue(resName, out PackageItem? pi))
            {
                Debug.LogError("FairyGUI: resource not found - " + resName + " in " + name);
                return;
            }
            AsyncCreationHelper.CreateObject(pi, callback);
        }

        public XTask<GObject?> CreateObjectAsync(string resName, CancellationToken cancellationToken = default)
        {
            if (!_itemsByName.TryGetValue(resName, out PackageItem? pi))
            {
                Debug.LogError("FairyGUI: resource not found - " + resName + " in " + name);
                return XTask.FromResult<GObject?>(null);
            }
            return AsyncCreationHelper.CreateObjectAsync(pi, cancellationToken);
        }

        private GObject? CreateObject(PackageItem item, Type? userClass)
        {
            Stats.LatestObjectCreation = 0;
            Stats.LatestGraphicsCreation = 0;

            GetItemAsset(item);

            GObject? g = UIObjectFactory.NewObject(item, userClass);
            if (g == null)
                return null;

            _constructing++;
            try
            {
                g.ConstructFromResource();
            }
            finally
            {
                _constructing--;
            }

            return g;
        }

        public object? GetItemAsset(string resName)
        {
            if (!_itemsByName.TryGetValue(resName, out PackageItem? pi))
            {
                Debug.LogError("FairyGUI: Resource not found - " + resName + " in " + name);
                return null;
            }
            return GetItemAsset(pi);
        }

        public List<PackageItem> GetItems() => _items;

        public PackageItem? GetItem(string itemId)
            => _itemsById.TryGetValue(itemId, out PackageItem? pi) ? pi : null;

        public PackageItem? GetItemByName(string itemName)
            => _itemsByName.TryGetValue(itemName, out PackageItem? pi) ? pi : null;

        public object? GetItemAsset(PackageItem item)
        {
            switch (item.type)
            {
                case PackageItemType.Image:
                    if (item.texture == null)
                        LoadImage(item);
                    return item.texture;

                case PackageItemType.Atlas:
                    if (item.texture == null)
                        LoadAtlas(item);
                    return item.texture;

                case PackageItemType.Sound:
                    if (item.audioClip == null)
                        LoadSound(item);
                    return item.audioClip;

                case PackageItemType.Font:
                    if (item.bitmapFont == null)
                        LoadFont(item);
                    return item.bitmapFont;

                case PackageItemType.MovieClip:
                    if (item.frames == null)
                        LoadMovieClip(item);
                    return item.frames;

                case PackageItemType.Component:
                    return item.rawData;

                case PackageItemType.Misc:
                    return LoadBinary(item);

                case PackageItemType.Spine:
                    if (item.skeletonAsset == null)
                        CustomLoadSpine?.Invoke(this, item, _loadFunc, _loadAsyncFunc);
                    return item.skeletonAsset;

                default:
                    return null;
            }
        }

        public void SetItemAsset(PackageItem item, object? asset, DestroyMethod destroyMethod)
        {
            switch (item.type)
            {
                case PackageItemType.Atlas:
                    if (item.texture == null)
                        item.texture = new NTexture((Texture2D?)null, new Rect(0, 0, item.width, item.height));
                    item.texture.Reload(asset as Texture2D, null);
                    item.texture.destroyMethod = destroyMethod;
                    break;

                case PackageItemType.Sound:
                    if (item.audioClip == null)
                        item.audioClip = new NAudioClip(null);
                    item.audioClip.Reload(asset as AudioClip);
                    item.audioClip.destroyMethod = destroyMethod;
                    break;

                case PackageItemType.Spine:
                    item.skeletonAsset = asset;
                    break;
            }
        }

        private void LoadAtlas(PackageItem item)
        {
            string file = item.file ?? string.Empty;
            string ext = Path.GetExtension(file);
            string fileName = ext.Length > 0 ? file.Substring(0, file.Length - ext.Length) : file;

            if (_loadAsyncFunc != null)
            {
                _loadAsyncFunc(fileName, ext, typeof(Texture2D), item);
                if (item.texture == null)
                    item.texture = new NTexture((Texture2D?)null, new Rect(0, 0, item.width, item.height));
                item.texture.destroyMethod = DestroyMethod.None;
                return;
            }

            Texture2D? tex = null;
            Texture2D? alphaTex = null;
            DestroyMethod dm = DestroyMethod.None;

            if (_loadFunc != null)
            {
                object? loaded = _loadFunc(fileName, ext, typeof(Texture2D), out dm);
                tex = loaded as Texture2D;
            }

            if (tex == null)
            {
                tex = NTexture.CreateEmptyTexture();
                dm = tex != null ? DestroyMethod.Destroy : DestroyMethod.None;
            }

            if (item.texture == null)
            {
                if (tex != null && item.width > 0 && item.height > 0)
                {
                    item.texture = new NTexture(tex, alphaTex, (float)tex.Width / item.width, (float)tex.Height / item.height);
                }
                else
                {
                    item.texture = new NTexture(tex, new Rect(0, 0, Math.Max(1, item.width), Math.Max(1, item.height)));
                }
                item.texture.onRelease += _ => onReleaseResource?.Invoke(item);
            }
            else
            {
                item.texture.Reload(tex, alphaTex);
            }
            item.texture.destroyMethod = dm;
        }

        private void LoadImage(PackageItem item)
        {
            if (_sprites.TryGetValue(item.id, out AtlasSprite? sprite))
            {
                NTexture? atlas = GetItemAsset(sprite.atlas) as NTexture;
                if (atlas == null)
                {
                    item.texture = NTexture.Empty;
                }
                else if (atlas.width == sprite.rect.width && atlas.height == sprite.rect.height)
                {
                    item.texture = atlas;
                }
                else
                {
                    item.texture = new NTexture(atlas, sprite.rect, sprite.rotated, sprite.originalSize, sprite.offset);
                }
            }
            else
            {
                item.texture = NTexture.Empty;
            }
        }

        private void LoadSound(PackageItem item)
        {
            string file = item.file ?? string.Empty;
            string ext = Path.GetExtension(file);
            string fileName = ext.Length > 0 ? file.Substring(0, file.Length - ext.Length) : file;

            if (_loadAsyncFunc != null)
            {
                _loadAsyncFunc(fileName, ext, typeof(AudioClip), item);
                if (item.audioClip == null)
                    item.audioClip = new NAudioClip(null);
                item.audioClip.destroyMethod = DestroyMethod.None;
                return;
            }

            AudioClip? audioClip = null;
            DestroyMethod dm = DestroyMethod.None;
            if (_loadFunc != null)
                audioClip = _loadFunc(fileName, ext, typeof(AudioClip), out dm) as AudioClip;

            if (item.audioClip == null)
                item.audioClip = new NAudioClip(audioClip);
            else
                item.audioClip.Reload(audioClip);
            item.audioClip.destroyMethod = dm;
        }

        private byte[]? LoadBinary(PackageItem item)
        {
            string file = item.file ?? string.Empty;
            string ext = Path.GetExtension(file);
            string fileName = ext.Length > 0 ? file.Substring(0, file.Length - ext.Length) : file;
            return _loadFunc?.Invoke(fileName, ext, typeof(byte[]), out _) as byte[];
        }

        private void LoadMovieClip(PackageItem item)
        {
            ByteBuffer? buffer = item.rawData;
            if (buffer == null)
                return;

            buffer.Seek(0, 0);
            item.interval = buffer.ReadInt() / 1000f;
            item.swing = buffer.ReadBool();
            item.repeatDelay = buffer.ReadInt() / 1000f;

            buffer.Seek(0, 1);
            int frameCount = buffer.ReadShort();
            item.frames = new MovieClip.Frame[frameCount];

            Rect frameRect = new Rect();
            for (int i = 0; i < frameCount; i++)
            {
                int nextPos = buffer.ReadUshort();
                nextPos += buffer.position;

                MovieClip.Frame frame = new MovieClip.Frame();
                frameRect.x = buffer.ReadInt();
                frameRect.y = buffer.ReadInt();
                frameRect.width = buffer.ReadInt();
                frameRect.height = buffer.ReadInt();
                frame.addDelay = buffer.ReadInt() / 1000f;
                string? spriteId = buffer.ReadS();

                if (spriteId != null && _sprites.TryGetValue(spriteId, out AtlasSprite? sprite))
                {
                    NTexture? atlas = GetItemAsset(sprite.atlas) as NTexture;
                    if (atlas != null)
                    {
                        frame.texture = new NTexture(atlas, sprite.rect, sprite.rotated,
                            new Vector2(item.width, item.height), frameRect.position);
                    }
                }
                item.frames[i] = frame;
                buffer.position = nextPos;
            }
        }

        private void LoadFont(PackageItem item)
        {
            BitmapFont font = new BitmapFont { name = URL_PREFIX + id + item.id };
            item.bitmapFont = font;
            ByteBuffer? buffer = item.rawData;
            if (buffer == null)
                return;

            buffer.Seek(0, 0);
            bool ttf = buffer.ReadBool();
            font.canTint = buffer.ReadBool();
            font.resizable = buffer.ReadBool();
            font.hasChannel = buffer.ReadBool();
            int fontSize = buffer.ReadInt();
            int xadvance = buffer.ReadInt();
            int lineHeight = buffer.ReadInt();

            float texScaleX = 1f;
            float texScaleY = 1f;
            NTexture? mainTexture = null;
            AtlasSprite? mainSprite = null;
            if (ttf && _sprites.TryGetValue(item.id, out mainSprite))
            {
                mainTexture = GetItemAsset(mainSprite.atlas) as NTexture;
                if (mainTexture != null && mainTexture.width > 0 && mainTexture.height > 0)
                {
                    texScaleX = mainTexture.root.uvRect.width / mainTexture.width;
                    texScaleY = mainTexture.root.uvRect.height / mainTexture.height;
                }
            }

            buffer.Seek(0, 1);

            int cnt = buffer.ReadInt();
            for (int i = 0; i < cnt; i++)
            {
                int nextPos = buffer.ReadUshort();
                nextPos += buffer.position;

                BitmapFont.BMGlyph bg = new BitmapFont.BMGlyph();
                char ch = buffer.ReadChar();
                font.AddChar(ch, bg);

                string? img = buffer.ReadS();
                int bx = buffer.ReadInt();
                int by = buffer.ReadInt();
                int bgX = buffer.ReadInt();
                int bgY = buffer.ReadInt();
                int bgWidth = buffer.ReadInt();
                int bgHeight = buffer.ReadInt();
                bg.advance = buffer.ReadInt();
                bg.channel = buffer.ReadByte();
                if (bg.channel == 1)
                    bg.channel = 2;
                else if (bg.channel == 2)
                    bg.channel = 1;
                else if (bg.channel == 4)
                    bg.channel = 0;
                else if (bg.channel == 8)
                    bg.channel = 3;

                if (ttf && mainSprite != null)
                {
                    if (mainSprite.rotated)
                    {
                        bg.uv[0] = new Vector2((by + bgHeight + mainSprite.rect.x) * texScaleX,
                            1f - (mainSprite.rect.yMax - bx) * texScaleY);
                        bg.uv[1] = new Vector2(bg.uv[0].x - bgHeight * texScaleX, bg.uv[0].y);
                        bg.uv[2] = new Vector2(bg.uv[1].x, bg.uv[0].y + bgWidth * texScaleY);
                        bg.uv[3] = new Vector2(bg.uv[0].x, bg.uv[2].y);
                    }
                    else
                    {
                        bg.uv[0] = new Vector2((bx + mainSprite.rect.x) * texScaleX,
                            1f - (by + bgHeight + mainSprite.rect.y) * texScaleY);
                        bg.uv[1] = new Vector2(bg.uv[0].x, bg.uv[0].y + bgHeight * texScaleY);
                        bg.uv[2] = new Vector2(bg.uv[0].x + bgWidth * texScaleX, bg.uv[1].y);
                        bg.uv[3] = new Vector2(bg.uv[2].x, bg.uv[0].y);
                    }

                    bg.lineHeight = lineHeight;
                    bg.x = bgX;
                    bg.y = bgY;
                    bg.width = bgWidth;
                    bg.height = bgHeight;
                }
                else
                {
                    if (img != null && _itemsById.TryGetValue(img, out PackageItem? charImg))
                    {
                        charImg = charImg.getBranch();
                        bgWidth = charImg.width;
                        bgHeight = charImg.height;
                        charImg = charImg.getHighResolution();
                        GetItemAsset(charImg);
                        if (charImg.texture != null)
                        {
                            charImg.texture.GetUV(bg.uv);
                            texScaleX = charImg.width > 0 ? (float)bgWidth / charImg.width : 1f;
                            texScaleY = charImg.height > 0 ? (float)bgHeight / charImg.height : 1f;

                            bg.x = bgX + charImg.texture.offset.x * texScaleX;
                            bg.y = bgY + charImg.texture.offset.y * texScaleY;
                            bg.width = charImg.texture.width * texScaleX;
                            bg.height = charImg.texture.height * texScaleY;

                            mainTexture ??= charImg.texture.root;
                        }
                    }

                    if (fontSize == 0)
                        fontSize = bgHeight;

                    if (bg.advance == 0)
                        bg.advance = xadvance == 0 ? (bgX + bgWidth) : xadvance;

                    bg.lineHeight = bgY < 0 ? bgHeight : (bgY + bgHeight);
                    if (bg.lineHeight < fontSize)
                        bg.lineHeight = fontSize;
                }

                buffer.position = nextPos;
            }

            font.size = fontSize;
            font.mainTexture = mainTexture;
            if (!font.hasChannel)
                font.shader = ShaderConfig.imageShader;
        }

        [OnAssemblyUnload]
        internal static void ResetStatics()
        {
            RemoveAllPackages();
            _branch = null;
            _vars.Clear();
            _constructing = 0;
        }
    }
}
