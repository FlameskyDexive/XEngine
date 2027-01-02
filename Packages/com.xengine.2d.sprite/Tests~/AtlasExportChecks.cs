// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

using XEngine.Echo;
using XEngine.Editor.AssetBundles.Collector;
using XEngine.Editor.Build;
using XEngine.Editor.Importers;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Settings;
using XEngine.Runtime;
using XEngine.Runtime.AssetBundles;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.TwoD.AtlasChecks;

using Sprite = global::XEngine.Runtime.Resources.Sprite;
using static AtlasProbe;

internal sealed class AtlasExportChecks : DesktopBuildPipeline
{
    private static readonly string[] Samples = ["Full", "Partial", "Trim", "Twin"];
    private static string Cache(Guid id) => Path.Combine(Project.Current!.CachePath, $"{id}.asset");
    private static Guid Input(EditorAssetBackend db, string name) => db.PathToGuid($"AtlasInputs/{name}.png");
    internal void ValidateBuild() => CollectAssets(new BuildSettings { AssetMode = AssetExportMode.DependenciesOnly }, null);

    internal void Prepare(EditorAssetBackend db, Guid heroPage)
    {
        var empty = CollectAssets(new BuildSettings { AssetMode = AssetExportMode.DependenciesOnly }, null);
        Check(!empty.AllAssets.Contains(heroPage), "an unused automatic page entered an empty build");
        var used = new List<Guid>();
        foreach (var name in new[] { "Full", "Partial", "Trim", "Twin", "Unused" })
        {
            Guid id = Input(db, name);
            var import = new SpriteImportSettings { Mode = SpriteMode.Single };
            if (name == "Twin")
            {
                import.Mode = SpriteMode.Multiple;
                import.Slices = [new() { Name = "Offset", Rect = new SpriteRect(0, 0, 128, 128),
                    Alignment = SpriteAlignment.Custom, CustomPivot = new(.25f, .75f) }];
            }
            if (name == "Partial")
            {
                import.Mode = SpriteMode.Multiple;
                import.Slices = [new() { Name = "Left", Rect = new SpriteRect(0, 0, 96, 128) }];
            }
            TextureSpriteMeta.Save(id, import);
            if (name == "Unused") continue;
            used.Add(id);
            var actor = new GameObject("Fixture" + name);
            actor.AddComponent<SpriteRenderer>().Sprite = new AssetRef<Sprite>(db.GetSubAssets(id)[0].Guid);
            Scene.Current!.Add(actor);
        }
        db.CreateAsset(new SpriteAtlas { Packables = used.ToArray(), Trim = true, Extrude = 1 }, "Inputs.spriteatlas");
        db.CreateAsset(new SpriteAtlas { Packables = [Input(db, "Unused")] }, "Unused.spriteatlas");
        db.RefreshSpriteAtlases(true);
    }

    internal void Run(EditorAssetBackend db, Guid page, Sprite sprite)
    {
        Guid Page(string path) => ((SpriteAtlas)db.Get(db.PathToGuid(path + ".spriteatlas"))!).Page.Texture;
        var unused = Page("Unused");
        var preview = Page("Conflict");
        var inputs = Page("Inputs");
        Check(unused != default && preview != default && inputs != default, "missing test atlas");
        var atlas = (SpriteAtlas)db.Get(db.PathToGuid("Inputs.spriteatlas"))!;
        SpriteAtlasRegion Region(string name) => Array.Find(atlas.Page.Regions, r => r.SourceTexture == Input(db, name));
        var fullRegion = Region("Full");
        var twin = Region("Twin");
        Check(fullRegion.SpriteId != twin.SpriteId && fullRegion.Pivot != twin.Pivot &&
            fullRegion.Rect.Equals(twin.Rect) && fullRegion.Rect.Width == 128, "identical pixels must share space but not identity");
        var explicitAtlas = AssetCollector.Collect([], true, [db.PathToGuid("Inputs.spriteatlas")]);
        Check(explicitAtlas.AllAssets.Contains(inputs) && !explicitAtlas.AllAssets.Contains(Input(db, "Full")),
            "an atlas-only root pulled in its editor source images");
        var all = CollectAssets(new BuildSettings { AssetMode = AssetExportMode.AllAssets }, null);
        Check(all.AllAssets.Contains(unused) && !all.AllAssets.Contains(preview), "AllAssets/preview-only mismatch");
        const string path = "Scenes/Atlas.scene";
        Guid scene = db.PathToGuid(path);
        var build = new BuildSettings { AssetMode = AssetExportMode.DependenciesOnly,
            Scenes = [new SceneBuildEntry { SceneGuid = scene, Path = path }] };
        var selection = CollectAssets(build, null);
        var ids = selection.AllAssets;
        Check(scene != default && ids.Contains(scene) && ids.Contains(page) && ids.Contains(inputs) &&
            ids.Contains(sprite.AssetID) && ids.Contains(sprite.Texture.AssetID), "missing scene, source or atlas dependency");
        Check(!ids.Contains(unused) && !ids.Contains(Input(db, "Unused")) && !ids.Contains(preview), "unused page or input exported");
        var originalData = new Dictionary<Guid, byte[]>();
        foreach (var name in Samples)
        {
            var id = Input(db, name);
            Check(ids.Contains(id), $"missing {name}");
            originalData.Add(id, File.ReadAllBytes(Cache(id)));
        }

        bool async = AssetLoadingConfig.AsyncEnabled;
        try
        {
            AssetLoadingConfig.AsyncEnabled = false;
            foreach (var mode in new[] { AssetPackagingMode.LooseFiles, AssetPackagingMode.XEnginePak })
            {
                string content = Path.Combine(Project.Current!.RootPath, mode.ToString());
                string settings = Path.Combine(content, "Settings");
                long Export(string dir, Dictionary<Guid, byte[]>? overrides)
                {
                    if (mode == AssetPackagingMode.LooseFiles) CopyLooseAssets(ids, dir, null, overrides);
                    else PackAssets(ids, dir, 64, null, overrides);
                    long bytes = 0;
                    foreach (var file in Directory.GetFiles(dir)) bytes += new FileInfo(file).Length;
                    return bytes;
                }
                // Explicit overrides force the old full-payload path for a like-for-like baseline.
                long before = Export(content + "-baseline", originalData);
                long after = Export(content, null);
                Debug.Log($"[Sprite Atlas] {mode} {before} -> {after} bytes");
                Check(after < before - 80000, $"{mode} did not shrink");
                if (mode == AssetPackagingMode.LooseFiles)
                {
                    foreach (var name in Samples)
                    {
                        Guid id = Input(db, name);
                        var packed = EchoObject.ReadFromBinary(new FileInfo(Path.Combine(content, $"{id}.asset")));
                        int residual = packed["Data"].ByteArrayValue.Length;
                        // TextureImporter can dilate RGB under transparent margins. Keep those bytes too.
                        Check(packed.TryGet("$atlasCopiesV1", out _) && (name switch
                        {
                            "Full" or "Twin" => residual == 0,
                            "Partial" => residual > 0 && residual < 20000,
                            _ => residual < 16000,
                        }), $"unexpected pixel payload for {name} ({residual} B)");
                        Check(File.ReadAllBytes(Cache(id)).AsSpan().SequenceEqual(originalData[id]), "cache changed");
                    }
                }
                GenerateManifest(Path.Combine(content, "asset_manifest.bin"), ids, selection.ResourcesMap, scene, build.Scenes);
                ExportSettings(settings, null);
                using var player = new PlayerAssetBackend(mode, content);
                try
                {
                    AssetDatabase.Current = player;
                    PlayerSettingsLoader.ApplyAssetConfig(settings);
                    AssetLoadingConfig.AsyncEnabled = false;
                    var original = (Sprite)player.Get(sprite.AssetID)!;
                    var redirect = typeof(SpriteAtlas).GetMethod("ResolvePrefetch", BindingFlags.NonPublic | BindingFlags.Static)!
                        .CreateDelegate<Func<Guid, Guid, Guid>>();
                    Check(redirect(original.AssetID, original.Texture.AssetID) == page &&
                        redirect(Guid.Empty, original.Texture.AssetID) == original.Texture.AssetID, "incorrect prefetch");
                    var view = SpriteAtlas.GetRenderSprite(original);
                    Check(view != null && view.Texture.AssetID == page && view.Texture.Res != null, "player page");
                    var full = Input(db, "Full");
                    var single = (Sprite)player.Get(db.GetSubAssets(full)[0].Guid)!;
                    var rendered = SpriteAtlas.GetRenderSprite(single)!;
                    Check(rendered.Texture.AssetID == inputs && rendered.Texture.Res != null, "full sprite redirect");
                    var resident = typeof(AssetBackendBase).GetMethod("IsResident", BindingFlags.NonPublic | BindingFlags.Instance)!;
                    Check(!(bool)resident.Invoke(player, [full])!, "rendering a packed sprite loaded the original");
                    foreach (var id in originalData.Keys)
                        CheckPixels(id, (Texture2D)player.Get(id)!);
                }
                finally
                {
                    AssetDatabase.Current = db;
                    db.RefreshSpriteAtlases(true);
                }
            }
            BundleCheck(db, build, inputs, originalData);
        }
        finally { AssetLoadingConfig.AsyncEnabled = async; }
    }

    private static void CheckPixels(Guid id, Texture2D image)
    {
        var cache = EchoObject.ReadFromBinary(new FileInfo(Cache(id)));
        var expected = cache["Data"].ByteArrayValue;
        Check(image.AssetID == id && image.Width == cache["Width"].UIntValue && image.Height == cache["Height"].UIntValue, "source identity");
        var pixels = new byte[expected.Length];
        image.GetData<byte>(pixels);
        Check(expected.AsSpan().SequenceEqual(pixels), $"source pixels did not round-trip for {id}");
    }

    private void BundleCheck(EditorAssetBackend db, BuildSettings build, Guid page, Dictionary<Guid, byte[]> originals)
    {
        var settings = EditorRegistries.GetSettings<AssetBundleCollectorSetting>();
        var saved = settings.Packages;
        try
        {
            settings.Packages = [new() { PackageName = "atlas", Groups = [new() {
                GroupName = "shared", PackRule = CollectorPackRule.PackByGroup,
                Collectors = [
                    new() { CollectPath = "Scenes/Atlas.scene", AddressRule = CollectorAddressRule.ByGuid },
                    new() { CollectPath = "Inputs.spriteatlas", FilterRule = CollectorFilterRule.IncludeSubAssets,
                        AddressRule = CollectorAddressRule.ByGuid }
                ] }] }];
            var selected = CollectAssets(build, null, assetBundleOnly: true);
            Check(selected.AllAssets.Contains(page) && selected.AllAssets.Contains(Input(db, "Full")), "missing bundle dependency");
            long Pack(string name, Dictionary<Guid, byte[]>? overrides)
            {
                string dir = Path.Combine(Project.Current!.RootPath, name);
                PackAssetBundles(BuildTarget.MacOS, dir, null, overrides);
                var files = Directory.GetFiles(dir, "*.bundle", SearchOption.AllDirectories);
                Check(files.Length == 1, $"expected one bundle, found {files.Length}");
                using var bundle = AssetBundle.LoadFromFile(files[0]);
                foreach (var id in originals.Keys) CheckPixels(id, bundle.LoadAsset<Texture2D>(id)!);
                return new FileInfo(files[0]).Length;
            }
            long before = Pack("baseline-bundles", originals);
            long after = Pack("shared-bundles", null);
            Debug.Log($"[Sprite Atlas] AssetBundle {before} -> {after} bytes");
            Check(after < before - 80000, "bundle did not shrink");

            var group = settings.Packages[0].Groups[0];
            group.PackRule = CollectorPackRule.PackTogether;
            CollectAssets(build, null, assetBundleOnly: true);
            string split = Path.Combine(Project.Current!.RootPath, "split-bundles");
            PackAssetBundles(BuildTarget.MacOS, split, null);
            int found = 0;
            foreach (var file in Directory.GetFiles(split, "*.bundle", SearchOption.AllDirectories))
            {
                using var separate = AssetBundle.LoadFromFile(file);
                if (!separate.Contains(Input(db, "Full"))) continue;
                Check(!separate.Contains(page), "expected a separate page bundle");
                foreach (var id in originals.Keys) CheckPixels(id, separate.LoadAsset<Texture2D>(id)!);
                found++;
            }
            Check(found == 1, "missing independent source bundle");
        }
        finally { settings.Packages = saved; }
    }
}
