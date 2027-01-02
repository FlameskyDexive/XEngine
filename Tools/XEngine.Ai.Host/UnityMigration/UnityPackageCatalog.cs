using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using XEngine.Ai.Protocol;

namespace XEngine.Ai.Host.UnityMigration;

/// <summary>
/// Authoritative mapping catalog from Unity ecosystem packages and third-party middleware to
/// XEngine official packages and built-in capabilities. Used by <c>unity_scan</c> and
/// <c>unity_map_packages</c>.
/// </summary>
internal static class UnityPackageCatalog
{
    private sealed record PackageRule(
        string UnityPackagePrefix,
        string Status,
        string? TargetXEnginePackage,
        string Strategy);

    // Order matters: more specific prefixes before broader ones.
    private static readonly PackageRule[] ManifestRules =
    [
        new("com.unity.ugui", "mapped", "com.xengine.xgui",
            "Convert UGUI Canvas/RectTransform/Image/Text/Button/Layout trees to XGUI (or author new UI in com.xengine.xui)."),
        new("com.unity.textmeshpro", "mapped", "com.xengine.xgui",
            "Map TMP_Text/TMP_InputField to XGUI SDF Text/InputField; migrate font assets to XEngine SDF fonts."),
        new("com.unity.cinemachine", "mapped", "com.xengine.camerarig",
            "Convert Cinemachine Brain/VirtualCamera/Transposer/Composer/FreeLook/Collider to CameraRig equivalents."),
        new("com.unity.inputsystem", "mapped", "com.xengine.inputsystem",
            "Import .inputactions JSON natively into InputActionAsset and map PlayerInput/action polling."),
        new("com.unity.render-pipelines.universal", "builtin", null,
            "Convert URP Asset, RendererData, and VolumeProfile parameters to XEngine Standard Render Pipeline (.pipeline/.renderer/.volumeprofile)."),
        new("com.unity.render-pipelines.high-definition", "manual", null,
            "HDRP features map selectively to XEngine Standard Render Pipeline + Deferred/PostProcessing/VolumeProfile; review custom shaders."),
        new("com.unity.postprocessing", "mapped", "com.xengine.postprocessing",
            "Convert PostProcessLayer/PostProcessVolume/Profile to com.xengine.postprocessing and native .volumeprofile."),
        new("com.unity.probuilder", "mapped", "com.xengine.geometrybuilder",
            "Rebuild procedural primitives via GeometryBuilderMesh or export baked static meshes."),
        new("com.unity.ai.navigation", "mapped", "com.xengine.ai.navigation",
            "Map NavMeshSurface/Agent/Obstacle/Link and re-bake .navmesh with the navigate skill."),
        new("com.unity.timeline", "mapped", "com.xengine.timeline",
            "Install com.xengine.timeline (PlayableGraph) and convert .playable tracks/clips."),
        new("com.unity.visualeffectgraph", "mapped", "com.xengine.vfx",
            "Install com.xengine.vfx (Effect Graph) and recreate or convert GPU VFX graphs."),
        new("com.unity.terrain-tools", "mapped", "com.xengine.terrain",
            "Install com.xengine.terrain and migrate heightmaps, TerrainLayers, and foliage."),
        new("com.unity.feature.2d", "mapped", "com.xengine.feature.2d",
            "Install com.xengine.feature.2d meta-package covering Sprite, Tilemap, 2D Navigation, Animation, PixelPerfect, PSD, Aseprite, and SpriteShape."),
        new("com.unity.2d.sprite", "mapped", "com.xengine.2d.sprite",
            "Install com.xengine.2d.sprite and align TextureImporter sprite slices and PixelsPerUnit."),
        new("com.unity.2d.tilemap.extras", "mapped", "com.xengine.2d.tilemap.extras",
            "The compatibility package installs Tilemap, which includes RuleTile, AnimatedTile, GameObjectTile and GridBrush."),
        new("com.unity.2d.tilemap", "mapped", "com.xengine.2d.tilemap",
            "Grid is built in. Install com.xengine.2d.tilemap for Tilemap, TilemapRenderer and TilemapCollider2D."),
        new("com.unity.2d.animation", "mapped", "com.xengine.2d.animation",
            "Install com.xengine.2d.animation for SpriteSkin/Bone2D/SpriteLibrary."),
        new("com.unity.2d.pixel-perfect", "mapped", "com.xengine.2d.pixel-perfect",
            "Install com.xengine.2d.pixel-perfect for PixelPerfectCamera."),
        new("com.unity.2d.psdimporter", "mapped", "com.xengine.2d.psdimporter",
            "Install com.xengine.2d.psdimporter for layered PSD/PSB import."),
        new("com.unity.2d.aseprite", "mapped", "com.xengine.2d.aseprite",
            "Install com.xengine.2d.aseprite for native Aseprite import."),
        new("com.unity.2d.spriteshape", "mapped", "com.xengine.2d.spriteshape",
            "Install com.xengine.2d.spriteshape for 2D spline shapes."),
        new("com.unity.addressables", "adapter", null,
            "Map Addressables groups/labels to XEngine AssetBundles collectors (ProjectSettings/AssetBundles.yaml) with EnableAddressable."),
        new("com.unity.splines", "manual", null,
            "No direct spline package; replace spline queries with lightweight runtime helper or baked paths."),
        new("com.unity.ide.", "skip", null,
            "IDE integration package — not needed in XEngine."),
        new("com.unity.test-framework", "skip", null,
            "Replace with standard xUnit test project targeting .NET."),
        new("com.unity.collab-proxy", "skip", null,
            "Version-control plugin — not needed in XEngine."),
        new("com.unity.modules.", "builtin", null,
            "Built-in engine module — covered by XEngine.Runtime core."),
    ];

    /// <summary>Analyzes Packages/manifest.json and Assets/ middleware markers to produce package recommendations.</summary>
    public static List<UnityPackageMappingEntry> Analyze(
        string unityProjectRoot,
        string? targetProjectRoot,
        string sourceMode,
        out List<string> detectedMiddleware,
        out List<string> warnings)
    {
        detectedMiddleware = new List<string>();
        warnings = new List<string>();
        var entries = new List<UnityPackageMappingEntry>();
        var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Read Unity Packages/manifest.json.
        string manifestPath = Path.Combine(unityProjectRoot, "Packages", "manifest.json");
        if (File.Exists(manifestPath))
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
                if (doc.RootElement.TryGetProperty("dependencies", out JsonElement deps) && deps.ValueKind == JsonValueKind.Object)
                {
                    foreach (JsonProperty prop in deps.EnumerateObject().OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
                    {
                        string id = prop.Name;
                        string ver = prop.Value.GetString() ?? "";
                        UnityPackageMappingEntry mapped = MapManifestDependency(id, ver, targetProjectRoot, sourceMode);
                        entries.Add(mapped);
                        if (!string.IsNullOrEmpty(mapped.TargetXEnginePackage))
                            seenTargets.Add(mapped.TargetXEnginePackage!);
                    }
                }
            }
            catch (Exception ex)
            {
                warnings.Add($"Failed to parse Unity Packages/manifest.json: {ex.Message}");
            }
        }
        else
        {
            warnings.Add("Unity Packages/manifest.json not found; falling back to Assets/ heuristic detection.");
        }

        // 2. Heuristic detection inside Assets/ for third-party middleware & asset-embedded packages.
        string assetsDir = Path.Combine(unityProjectRoot, "Assets");
        if (Directory.Exists(assetsDir))
        {
            DetectAssetsMiddleware(assetsDir, targetProjectRoot, sourceMode, entries, seenTargets, detectedMiddleware);
        }

        return entries;
    }

    private static UnityPackageMappingEntry MapManifestDependency(
        string id, string version, string? targetProjectRoot, string sourceMode)
    {
        foreach (PackageRule rule in ManifestRules)
        {
            if (id.StartsWith(rule.UnityPackagePrefix, StringComparison.OrdinalIgnoreCase))
            {
                string? spec = rule.TargetXEnginePackage is not null
                    ? ResolveRecommendedSpecifier(rule.TargetXEnginePackage, targetProjectRoot, sourceMode)
                    : null;
                return new UnityPackageMappingEntry(id, version, "manifest.json", rule.Status,
                    rule.TargetXEnginePackage, spec, rule.Strategy);
            }
        }

        // Non-Unity third-party UPM packages (e.g. Cysharp UniTask, Spine UPM, etc.).
        if (id.Contains("unitask", StringComparison.OrdinalIgnoreCase))
            return new UnityPackageMappingEntry(id, version, "manifest.json", "builtin", null, null,
                "Replace UniTask with XEngine built-in XTask (XEngine.Async) zero-allocation async/coroutines.");
        if (id.Contains("spine", StringComparison.OrdinalIgnoreCase))
        {
            string pkg = version.StartsWith("3.8", StringComparison.Ordinal) ? "com.xengine.spine38" : "com.xengine.spine";
            return new UnityPackageMappingEntry(id, version, "manifest.json", "mapped", pkg,
                ResolveRecommendedSpecifier(pkg, targetProjectRoot, sourceMode),
                $"Install {pkg} and import Spine assets in deterministic order (pages -> .atlas -> .skel/.json).");
        }
        if (id.Contains("fairygui", StringComparison.OrdinalIgnoreCase))
        {
            return new UnityPackageMappingEntry(id, version, "manifest.json", "mapped", "com.xengine.fairygui",
                ResolveRecommendedSpecifier("com.xengine.fairygui", targetProjectRoot, sourceMode),
                "Install com.xengine.fairygui for compatible FairyGUI runtime API.");
        }

        return new UnityPackageMappingEntry(id, version, "manifest.json", "unmapped", null, null,
            "Review third-party package usage; port C# source or replace with an XEngine package/helper.");
    }

    private static void DetectAssetsMiddleware(
        string assetsDir,
        string? targetProjectRoot,
        string sourceMode,
        List<UnityPackageMappingEntry> entries,
        HashSet<string> seenTargets,
        List<string> middleware)
    {
        bool hasSpine38 = false, hasSpine4 = false;
        bool hasFairyGui = false, hasNgui = false, hasMagicaCloth = false, hasDotween = false;
        bool hasUniTask = false, hasWwise = false, hasFmod = false, hasInputActions = false;

        foreach (string file in Directory.EnumerateFiles(assetsDir, "*", SearchOption.AllDirectories))
        {
            string ext = Path.GetExtension(file).ToLowerInvariant();
            string rel = Path.GetRelativePath(assetsDir, file).Replace('\\', '/');

            if (ext == ".inputactions") hasInputActions = true;
            if (ext == ".bnk" || rel.Contains("/Wwise/", StringComparison.OrdinalIgnoreCase)) hasWwise = true;
            if (ext == ".bank" || rel.Contains("/FMOD/", StringComparison.OrdinalIgnoreCase)) hasFmod = true;
            if (rel.Contains("FairyGUI", StringComparison.OrdinalIgnoreCase)) hasFairyGui = true;
            if (rel.Contains("/NGUI/", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(file).Equals("UISprite.cs", StringComparison.OrdinalIgnoreCase)) hasNgui = true;
            if (rel.Contains("MagicaCloth", StringComparison.OrdinalIgnoreCase) || rel.Contains("DynamicBone", StringComparison.OrdinalIgnoreCase)) hasMagicaCloth = true;
            if (rel.Contains("DOTween", StringComparison.OrdinalIgnoreCase) || rel.Contains("Demigiant", StringComparison.OrdinalIgnoreCase)) hasDotween = true;
            if (rel.Contains("UniTask", StringComparison.OrdinalIgnoreCase)) hasUniTask = true;

            if (ext is ".skel" or ".json" && file.EndsWith(".skel.bytes", StringComparison.OrdinalIgnoreCase)
                || (ext == ".json" && File.Exists(Path.ChangeExtension(file, ".atlas")) || File.Exists(file + ".atlas.txt") || File.Exists(Path.ChangeExtension(file, ".atlas.txt"))))
            {
                string? spineVer = SniffSpineVersion(file);
                if (spineVer is not null && spineVer.StartsWith("3.", StringComparison.Ordinal)) hasSpine38 = true;
                else hasSpine4 = true;
            }
        }

        void AddDetected(string id, string status, string? targetPkg, string strategy, string label)
        {
            middleware.Add(label);
            if (targetPkg is not null && !seenTargets.Add(targetPkg)) return;
            string? spec = targetPkg is not null ? ResolveRecommendedSpecifier(targetPkg, targetProjectRoot, sourceMode) : null;
            entries.Add(new UnityPackageMappingEntry(id, "", "assets-scan", status, targetPkg, spec, strategy));
        }

        if (hasInputActions)
            AddDetected("input-actions", "mapped", "com.xengine.inputsystem",
                "Import .inputactions assets directly with com.xengine.inputsystem.", "InputActions");
        if (hasSpine38)
            AddDetected("spine-3.8", "mapped", "com.xengine.spine38",
                "Spine 3.8 skeletons detected; install com.xengine.spine38 (mutually exclusive with com.xengine.spine 4.x).", "Spine 3.8");
        else if (hasSpine4)
            AddDetected("spine-4.x", "mapped", "com.xengine.spine",
                "Spine 4.x skeletons detected; install com.xengine.spine.", "Spine 4.x");
        if (hasFairyGui)
            AddDetected("fairygui", "mapped", "com.xengine.fairygui",
                "FairyGUI detected; install com.xengine.fairygui.", "FairyGUI");
        if (hasMagicaCloth)
            AddDetected("cloth-physics", "mapped", "com.xengine.bonecloth",
                "Bone-chain cloth plugin detected; install com.xengine.bonecloth and convert cloth chains/colliders.", "BoneCloth/MagicaCloth");
        if (hasNgui)
            AddDetected("ngui", "adapter", "com.xengine.xgui",
                "Legacy NGUI detected; install com.xengine.xgui and convert NGUI atlases/widgets via migrate-unity-ui skill.", "NGUI");
        if (hasDotween)
            AddDetected("dotween", "adapter", null,
                "DOTween detected; replace UI tweens with XGUI UITween and gameplay tweens with XTask easing helpers.", "DOTween");
        if (hasUniTask)
            AddDetected("unitask", "builtin", null,
                "UniTask detected; replace with built-in XEngine.Async.XTask.", "UniTask");
        if (hasWwise)
            AddDetected("wwise", "manual", null,
                "Wwise soundbanks detected; convert banks to OGG/WAV and map audio events to AudioSource.", "Wwise");
        if (hasFmod)
            AddDetected("fmod", "manual", null,
                "FMOD banks detected; export audio stems to OGG/WAV and map events to AudioSource.", "FMOD");
    }

    public static string? ResolveRecommendedSpecifier(string xenginePackageName, string? targetProjectRoot, string sourceMode)
    {
        if (string.Equals(sourceMode, "embed", StringComparison.OrdinalIgnoreCase))
            return $"embed:{xenginePackageName}";

        // Look for local Packages/<name> in engine layout if running from source or shipped Packages/.
        var layout = targetProjectRoot is not null
            ? XEngine.Ai.Harness.EngineLocator.LocateFromProject(targetProjectRoot, null)
            : XEngine.Ai.Harness.EngineLocator.Locate(AppContext.BaseDirectory);
        if (layout is not null)
        {
            string localPkg = Path.Combine(layout.EngineRoot, "Packages", xenginePackageName, "package.json");
            if (File.Exists(localPkg))
            {
                if (string.Equals(sourceMode, "local", StringComparison.OrdinalIgnoreCase) && targetProjectRoot is not null)
                {
                    string rel = Path.GetRelativePath(
                        Path.Combine(targetProjectRoot, "Packages"),
                        Path.GetDirectoryName(localPkg)!).Replace('\\', '/');
                    return "file:" + rel;
                }
                try
                {
                    using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(localPkg));
                    if (doc.RootElement.TryGetProperty("version", out JsonElement v) && v.ValueKind == JsonValueKind.String)
                        return v.GetString();
                }
                catch { /* fall through */ }
            }
        }
        return $"embed:{xenginePackageName}";
    }

    private static string? SniffSpineVersion(string filePath)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            byte[] buf = new byte[Math.Min(1024, fs.Length)];
            int read = fs.Read(buf, 0, buf.Length);
            string head = System.Text.Encoding.UTF8.GetString(buf, 0, read);
            Match m = Regex.Match(head, "\"spine\"\\s*:\\s*\"([0-9]+\\.[0-9]+[^\"]*)\"");
            if (m.Success) return m.Groups[1].Value;
            Match bin = Regex.Match(head, @"\b(3\.8\.\d+|4\.[0-9]+\.\d+)\b");
            return bin.Success ? bin.Groups[1].Value : null;
        }
        catch
        {
            return null;
        }
    }
}
