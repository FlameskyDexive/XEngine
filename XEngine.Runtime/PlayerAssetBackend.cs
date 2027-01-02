using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Threading.Tasks;

using XEngine.Echo;
using XEngine.Runtime.AssetStreaming;
using XEngine.Runtime.SceneManagement;

using Scene = XEngine.Runtime.Resources.Scene;

namespace XEngine.Runtime;

/// <summary>
/// Asset database for built standalone players.
/// Loads binary Echo cache files from loose files, XEnginePak archives, or embedded resources.
/// </summary>
public class PlayerAssetBackend : PlayerAssetBackendBase
{
    private readonly AssetPackagingMode _mode;
    private readonly string _basePath;
    private readonly string _providerBasePath;
    private readonly IAssetStreamProvider? _streamProvider;
    private readonly bool _ownsStreamProvider;
    private readonly Dictionary<Guid, string> _guidToPath = new();
    private readonly List<BuildSceneEntry> _buildScenes = new();
    private readonly List<ZipArchive> _pakArchives = new();

    public override Dictionary<string, Guid> ResourcesMap { get; } = new(StringComparer.OrdinalIgnoreCase);
    public override Guid DefaultSceneGuid { get; protected set; }

    public PlayerAssetBackend(AssetPackagingMode mode, string basePath = "Content")
    {
        _mode = mode;
        _basePath = Path.Combine(Application.DataPath, basePath);
        _providerBasePath = string.Empty;
        if (mode != AssetPackagingMode.Embedded)
        {
            _streamProvider = new DirectoryAssetStreamProvider(_basePath);
            _ownsStreamProvider = true;
        }
        Initialize();
    }

    /// <summary>
    /// Creates a player backend over a platform stream provider, such as an Android package VFS.
    /// The caller retains ownership of <paramref name="streamProvider"/>.
    /// </summary>
    public PlayerAssetBackend(
        AssetPackagingMode mode,
        IAssetStreamProvider streamProvider,
        string basePath = "")
    {
        ArgumentNullException.ThrowIfNull(streamProvider);
        if (mode == AssetPackagingMode.Embedded)
            throw new ArgumentException("Embedded assets use assembly resources, not a stream provider.", nameof(mode));
        _mode = mode;
        _providerBasePath = AssetStreamPath.Normalize(basePath, allowEmpty: true);
        _basePath = _providerBasePath.Length == 0
            ? streamProvider.Description
            : streamProvider.Description + "/" + _providerBasePath;
        _streamProvider = streamProvider;
        Initialize();
    }

    private void Initialize()
    {
        switch (_mode)
        {
            case AssetPackagingMode.LooseFiles:
            case AssetPackagingMode.XEnginePak:
                LoadManifestFromProvider("asset_manifest.bin");
                if (_mode == AssetPackagingMode.XEnginePak) LoadPakArchives();
                break;
            case AssetPackagingMode.Embedded:
                LoadManifestFromEmbedded();
                break;
        }
    }

    protected override bool SupportsConcurrentLoads => true;

    protected override EngineObject? LoadFresh(Guid assetId)
    {
        try
        {
            var echo = LoadAssetData(assetId);
            if (echo == null) return null;

            if (echo.TagType == EchoType.Compound && echo.TryGet(Resources.SpriteAtlasPixels.Key, out var copies))
                Resources.SpriteAtlasPixels.Restore(echo, copies.ByteArrayValue, LoadAssetData);
            var obj = Serializer.Deserialize<EngineObject>(echo);
            if (obj != null)
            {
                obj.AssetID = assetId;
                SetLoaded(assetId, obj);
            }
            return obj;
        }
        catch (Exception ex)
        {
            Debug.LogError($"[PlayerAssetBackend] Failed to load asset {assetId}: {ex.Message}");
            return null;
        }
    }

    protected internal override Task<EchoObject?> ReadSceneAsync(Guid sceneGuid) => RunSceneReader(() =>
        LoadAssetData(sceneGuid));

    protected internal override Scene? LoadSceneSync(Guid sceneGuid)
    {
        Scene? scene = LoadScene(sceneGuid);
        if (scene != null && sceneGuid != Guid.Empty)
            scene.AssetID = sceneGuid;
        return scene;
    }

    public override int SceneCountInBuildSettings => _buildScenes.Count;

    public override bool TryResolveSceneByBuildIndex(int buildIndex, out BuildSceneEntry entry)
    {
        if ((uint)buildIndex < (uint)_buildScenes.Count)
        {
            entry = _buildScenes[buildIndex];
            return true;
        }
        entry = default;
        return false;
    }

    public override bool TryResolveSceneByNameOrPath(string nameOrPath, out BuildSceneEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(nameOrPath))
        {
            string normalized = SceneManager.NormalizeScenePath(nameOrPath);
            for (int i = 0; i < _buildScenes.Count; i++)
            {
                BuildSceneEntry candidate = _buildScenes[i];
                if (SceneManager.PathsMatch(candidate.Path, normalized)
                    || string.Equals(candidate.Name, normalized, StringComparison.OrdinalIgnoreCase))
                {
                    entry = candidate;
                    return true;
                }
            }
        }
        entry = default;
        return false;
    }

    public override bool TryResolveSceneByGuid(Guid sceneGuid, out BuildSceneEntry entry)
    {
        if (sceneGuid != Guid.Empty)
        {
            for (int i = 0; i < _buildScenes.Count; i++)
            {
                if (_buildScenes[i].Guid == sceneGuid)
                {
                    entry = _buildScenes[i];
                    return true;
                }
            }
        }
        entry = default;
        return false;
    }

    /// <summary>Load a scene by GUID.</summary>
    public override Scene? LoadScene(Guid sceneGuid)
    {
        try
        {
            var echo = LoadAssetData(sceneGuid);
            if (echo == null) { Debug.LogError($"[PlayerAssetBackend] Scene not found: {sceneGuid}"); return null; }

            return Serializer.Deserialize<Scene>(echo);
        }
        catch (Exception ex)
        {
            Debug.LogError($"[PlayerAssetBackend] Failed to load scene {sceneGuid}: {ex.Message}");
            return null;
        }
    }

    // ================================================================
    //  Raw asset loading
    // ================================================================

    private EchoObject? LoadAssetData(Guid guid)
    {
        string name = $"{guid}.asset";
        if (_mode == AssetPackagingMode.XEnginePak)
            return LoadFromPak(name);

        using Stream? source = _mode switch
        {
            AssetPackagingMode.LooseFiles => _streamProvider!.OpenRead(GetProviderPath(name)),
            AssetPackagingMode.Embedded => (Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly())
                .GetManifestResourceStream($"Assets.{name}"),
            _ => null,
        };
        return source == null ? null : ReadEchoBinary(new BufferedStream(source));
    }

    private EchoObject? LoadFromPak(string entryName)
    {
        byte[]? data = null;
        // ZipArchive shares a stream position. Desktop builds parse outside
        // this lock so asset workers can deserialize concurrently.
        lock (_pakArchives)
        {
            foreach (var pak in _pakArchives)
            {
                var entry = pak.GetEntry(entryName);
                if (entry == null) continue;

                using var stream = entry.Open();
                // Browser players load synchronously on a small WASM32 heap.
                // Decode Echo directly from the entry, avoiding both a growing
                // MemoryStream and its full-sized ToArray copy.
                if (OperatingSystem.IsBrowser())
                    return ReadEchoBinary(new BufferedStream(stream));

                data = GC.AllocateUninitializedArray<byte>(checked((int)entry.Length));
                stream.ReadExactly(data);
                break;
            }
        }
        return data == null ? null : ReadEchoBinary(data);
    }

    // ================================================================
    //  Manifest loading
    // ================================================================

    private void LoadManifestFromProvider(string manifestPath)
    {
        using Stream? stream = _streamProvider!.OpenRead(GetProviderPath(manifestPath));
        if (stream == null)
        {
            Debug.LogError($"[PlayerAssetBackend] Manifest not found in {_basePath}: {manifestPath}");
            return;
        }

        try
        {
            ParseManifest(ReadEchoBinary(stream));
        }
        catch (Exception ex)
        {
            Debug.LogError($"[PlayerAssetBackend] Failed to parse manifest: {ex.Message}");
        }
    }

    private void LoadPakArchives()
    {
        IReadOnlyList<string> pakFiles = _streamProvider!.GetFiles(_providerBasePath, ".xenginepak");
        for (int i = 0; i < pakFiles.Count; i++)
        {
            Stream? stream = null;
            try
            {
                stream = _streamProvider.OpenRead(pakFiles[i]);
                if (stream == null)
                    continue;
                _pakArchives.Add(new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false));
                stream = null;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[PlayerAssetBackend] Failed to open pak {pakFiles[i]}: {ex.Message}");
            }
            finally
            {
                stream?.Dispose();
            }
        }
    }

    private void LoadManifestFromEmbedded()
    {
        var assembly = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream("Assets._manifest.bin");
        if (stream == null) { Debug.LogError("[PlayerAssetBackend] Embedded manifest not found."); return; }

        ParseManifest(ReadEchoBinary(stream));
    }

    private void ParseManifest(EchoObject? echo)
    {
        if (echo == null) return;

        if (echo.TryGet("defaultScene", out var dsTag) && Guid.TryParse(dsTag.StringValue, out var ds))
            DefaultSceneGuid = ds;

        if (echo.TryGet("assets", out var assetsTag) && assetsTag.TagType == EchoType.Compound)
            foreach (var kvp in assetsTag.Tags)
                if (Guid.TryParse(kvp.Key, out var guid))
                    _guidToPath[guid] = kvp.Value.StringValue;

        if (echo.TryGet("resources", out var resTag) && resTag.TagType == EchoType.Compound)
            foreach (var kvp in resTag.Tags)
                if (Guid.TryParse(kvp.Value.StringValue, out var guid))
                    ResourcesMap[kvp.Key] = guid;

        _buildScenes.Clear();
        if (echo.TryGet("buildScenes", out var scenesTag) && scenesTag.TagType == EchoType.List)
        {
            int idx = 0;
            foreach (var item in scenesTag.List)
            {
                if (item.TagType != EchoType.Compound) continue;
                string scenePath = item.TryGet("path", out var pTag) ? pTag.StringValue ?? string.Empty : string.Empty;
                string sceneName = item.TryGet("name", out var nTag) && !string.IsNullOrEmpty(nTag.StringValue)
                    ? nTag.StringValue
                    : Path.GetFileNameWithoutExtension(scenePath);
                if (item.TryGet("guid", out var gTag) && Guid.TryParse(gTag.StringValue, out var guid) && guid != Guid.Empty)
                {
                    _buildScenes.Add(new BuildSceneEntry(idx++, scenePath, sceneName, guid));
                }
            }
        }
        else if (DefaultSceneGuid != Guid.Empty)
        {
            // Backward compatibility with legacy asset_manifest.bin files lacking a buildScenes list.
            string fallbackPath = _guidToPath.TryGetValue(DefaultSceneGuid, out string? p) ? p : string.Empty;
            string fallbackName = string.IsNullOrEmpty(fallbackPath)
                ? string.Empty
                : Path.GetFileNameWithoutExtension(fallbackPath);
            _buildScenes.Add(new BuildSceneEntry(0, fallbackPath, fallbackName, DefaultSceneGuid));
        }
    }

    /// <summary>Read Echo binary from byte array.</summary>
    private static EchoObject? ReadEchoBinary(byte[] data)
    {
        using var ms = new MemoryStream(data);
        return ReadEchoBinary(ms);
    }

    private static EchoObject? ReadEchoBinary(Stream stream)
    {
        using var reader = new BinaryReader(stream);
        return EchoObject.ReadFromBinary(reader);
    }

    internal override (IAssetStreamProvider? Provider, string[] Roots) WorldPageSource()
        => (_streamProvider, [_providerBasePath]);

    private string GetProviderPath(string fileName) =>
        AssetStreamPath.Combine(_providerBasePath, fileName);

    public override void Dispose()
    {
        foreach (var pak in _pakArchives) pak.Dispose();
        _pakArchives.Clear();
        if (_ownsStreamProvider)
            _streamProvider?.Dispose();
        _loadedAssets.Clear();
    }
}
