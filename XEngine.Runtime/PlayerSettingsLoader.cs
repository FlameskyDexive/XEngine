using System;
using System.Collections.Generic;
using System.IO;

using XEngine.Echo;
using XEngine.Runtime.Audio;
using XEngine.Runtime.AssetStreaming;
using XEngine.Runtime.Rendering;

namespace XEngine.Runtime;

/// <summary>
/// Loads and applies project settings from Echo YAML files in the built player.
/// Reads from Content/Settings/ folder and applies graphics, physics, audio, time, and tags/layers.
/// </summary>
public static class PlayerSettingsLoader
{
    private static Action? _applyScenePhysics;
    private static bool _sceneLoadedHooked;

    /// <summary>Apply all project settings and register for scene load events.</summary>
    public static void Apply(string settingsDir)
    {
        if (!Directory.Exists(settingsDir))
        {
            Debug.LogWarning($"[PlayerSettings] Settings directory not found: {settingsDir}");
            return;
        }

        string dir = settingsDir;
        ApplyCore(name => Read(dir, name));
    }

    /// <summary>
    /// Apply all project settings from a packaged asset stream provider (e.g. Web/MiniGame VFS)
    /// and register for scene load events.
    /// </summary>
    public static void Apply(IAssetStreamProvider provider, string settingsDirectory = "Settings")
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsDirectory);

        string prefix = settingsDirectory.TrimEnd('/', '\\');
        ApplyCore(name => Read(provider, prefix, name));
    }

    /// <summary>
    /// Apply the async-asset-loading toggle. Exposed separately so the player can set it
    /// BEFORE the default scene loads (component OnEnable may resolve AssetRefs), not just
    /// during the bulk <see cref="Apply(string)"/> that runs after scene load.
    /// </summary>
    public static void ApplyAssetConfig(string dir) => ApplyAssetConfigCore(name => Read(dir, name));

    /// <summary>Apply the async-asset-loading toggle from a packaged asset stream provider.</summary>
    public static void ApplyAssetConfig(IAssetStreamProvider provider, string settingsDirectory = "Settings")
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsDirectory);

        string prefix = settingsDirectory.TrimEnd('/', '\\');
        ApplyAssetConfigCore(name => Read(provider, prefix, name));
    }

    /// <summary>
    /// Re-apply Quality tier overrides and Graphics settings (ColorSpace, DefaultPipeline,
    /// PipelineGlobalSettings) from a packaged asset stream provider. Useful after remote CDN
    /// bundles containing the render pipeline asset finish downloading.
    /// </summary>
    public static void ApplyGraphics(IAssetStreamProvider provider, string settingsDirectory = "Settings")
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsDirectory);

        string prefix = settingsDirectory.TrimEnd('/', '\\');
        Func<string, EchoObject?> read = name => Read(provider, prefix, name);
        ApplyQuality(read);
        ApplyGraphics(read);
    }

    private static void ApplyCore(Func<string, EchoObject?> read)
    {
        ApplyAssetConfigCore(read);
        ApplyAudio(read);
        ApplyTime(read);
        ApplyTagsAndLayers(read);
        ApplyGeneral(read);
        ApplyQuality(read);
        ApplyGraphics(read);
        ApplyPlayer(read);
        BindPhysics(read);
        ApplyPhysics(read);
    }

    // Request the settings assets while the player reads the initial scene.
    // Each yield returns control to the frame loop, including on single-threaded Web.
    internal static IEnumerator<bool> PrepareStartup(string directory)
    {
        if (!Directory.Exists(directory))
        {
            Debug.LogWarning($"[PlayerSettings] Settings directory not found: {directory}");
            yield break;
        }
        EchoObject? ReadFile(string name) => Read(directory, name);
        var quality = ReadFile("Quality");
        var graphics = ReadFile("Graphics");
        var physics = ReadFile("Physics");
        var ids = new HashSet<Guid>();
        void Request(EchoObject? settings, string key)
        {
            if (settings?.Get(key)?.Get("AssetID")?.StringValue is { } value &&
                Guid.TryParse(value, out var id) && id != Guid.Empty && ids.Add(id))
                AssetLoader.Request(id, awaited: true);
        }
        Request(quality, "PreviewPipeline");
        Request(quality, "FullPipeline");
        Request(graphics, "DefaultPipeline");
        Request(graphics, "PipelineGlobalSettings");
        Request(physics, "DefaultMaterial");
        ApplyAudio(ReadFile);
        ApplyTime(ReadFile);
        ApplyTagsAndLayers(ReadFile);
        ApplyGeneral(ReadFile);
        ApplyPlayer(ReadFile);
        foreach (var id in ids)
        {
            while (AssetLoader.IsPending(id)) yield return true;
            if (AssetDatabase.GetCached(id) is StandardRenderPipelineAsset pipeline &&
                pipeline.Renderer.AssetID is var renderer && renderer != Guid.Empty)
            {
                AssetLoader.Request(renderer, awaited: true);
                while (AssetLoader.IsPending(renderer)) yield return true;
            }
        }
        ApplyQuality(_ => quality, cachedOnly: true);
        yield return true;
        ApplyGraphics(_ => graphics, cachedOnly: true);
        BindPhysics(_ => physics, cachedOnly: true);
    }

    private static void BindPhysics(Func<string, EchoObject?> read, bool cachedOnly = false)
    {
        _applyScenePhysics = () => ApplyPhysics(read, cachedOnly);
        // Re-apply physics whenever a new scene loads (subscribe once; delegate tracks latest source)
        if (!_sceneLoadedHooked)
        {
            _sceneLoadedHooked = true;
            Resources.Scene.OnSceneLoaded += () =>
            {
                _applyScenePhysics?.Invoke();
            };
        }
    }

    private static void ApplyAssetConfigCore(Func<string, EchoObject?> read)
    {
        var settings = read("Assets");
        if (settings == null) return;

        try
        {
            // Default ON if the key is absent.
            bool async = !settings.TryGet("AsyncAssetLoading", out var a) || a!.BoolValue;
            AssetLoadingConfig.AsyncEnabled = async;
#if !XENGINE_WEB
            AssetLoader.ConfigureBackgroundLoading(Application.RuntimePlatform switch
            {
                ApplicationRuntimePlatform.Browser => false,
                ApplicationRuntimePlatform.Android or ApplicationRuntimePlatform.iOS or ApplicationRuntimePlatform.HarmonyOS
                    => !settings.TryGet("MobileBackgroundLoading", out var workers) || workers!.BoolValue,
                _ => true,
            });
#endif
            Debug.Log($"[PlayerSettings] Async asset loading: {async}, background loading: {AssetLoader.UsesBackgroundThread}.");
        }
        catch (Exception ex) { Debug.LogWarning($"[PlayerSettings] Failed to apply asset config: {ex.Message}"); }
    }

    /// <summary>
    /// Applies only the player orientation settings from a packaged asset provider. Mobile
    /// players receive Settings/Player.yaml from an APK/HAP VFS rather than a physical directory,
    /// so this must run before the first surface is attached and before the scene is loaded.
    /// </summary>
    public static void ApplyOrientation(IAssetStreamProvider provider, string settingsDirectory = "Settings")
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsDirectory);

        string path = settingsDirectory.TrimEnd('/', '\\') + "/Player.yaml";
        try
        {
            using Stream? stream = provider.OpenRead(path);
            if (stream == null)
            {
                if (!Application.IsEditor)
                    Screen.SleepTimeout = SleepTimeout.NeverSleep;
                Debug.LogWarning($"[PlayerSettings] Packaged player settings not found: {path}");
                return;
            }

            using var reader = new StreamReader(stream);
            EchoObject? settings = EchoObject.ReadFromYaml(reader.ReadToEnd());
            if (settings != null)
                ApplyPlayer(settings);
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[PlayerSettings] Failed to read packaged player settings: {ex.Message}");
        }
    }

    private static void ApplyPhysics(Func<string, EchoObject?> read, bool cachedOnly = false)
    {
        var settings = read("Physics");
        if (settings == null) return;

        try
        {
            float gx = settings.TryGet("GravityX", out var gxp) ? gxp!.FloatValue : 0;
            float gy = settings.TryGet("GravityY", out var gyp) ? gyp!.FloatValue : -9.81f;
            float gz = settings.TryGet("GravityZ", out var gzp) ? gzp!.FloatValue : 0;
            int solverIter = settings.TryGet("SolverIterations", out var si) ? si!.IntValue : 8;
            int relaxIter = settings.TryGet("RelaxIterations", out var ri) ? ri!.IntValue : 4;
            int subSteps = settings.TryGet("SubSteps", out var ss) ? ss!.IntValue : 2;
            bool sleep = !settings.TryGet("AllowSleep", out var sl) || sl!.BoolValue;
            bool mt = !settings.TryGet("UseMultithreading", out var mtp) || mtp!.BoolValue;
            bool sync = !settings.TryGet("AutoSyncTransforms", out var st) || st!.BoolValue;

            // Advanced settings
            bool determ = settings.TryGet("EnhancedDeterminism", out var dt) && dt!.BoolValue;
            bool persistThreads = settings.TryGet("ThreadModel", out var tmp)
                && tmp!.IntValue == (int)PhysicsThreadModel.Persistent;
            bool auxcp = !settings.TryGet("EnableAuxiliaryContactPoints", out var ax) || ax!.BoolValue;
            bool persistManifold = !settings.TryGet("PersistentContactManifold", out var pm) || pm!.BoolValue;
            float specRelax = settings.TryGet("SpeculativeRelaxationFactor", out var sr) ? sr!.FloatValue : 0.9f;
            float sweepVelocity = settings.TryGet("SweepVelocityThreshold", out var sv) ? sv!.FloatValue : 10f;

            // Materials and queries
            float bounceThreshold = settings.TryGet("BounceThreshold", out var bt) ? bt!.FloatValue : 1f;
            bool queriesHitTriggers = !settings.TryGet("QueriesHitTriggers", out var qht) || qht!.BoolValue;

            // The default material is an AssetRef, so the settings file holds a GUID rather than the
            // material itself. Resolve it through the database like any other asset reference.
            PhysicsMaterial defaultMaterial = null;
            if (settings.TryGet("DefaultMaterial", out var dm) && dm!.TryGet("AssetID", out var dmId)
                && Guid.TryParse(dmId!.StringValue, out Guid dmGuid) && dmGuid != Guid.Empty)
            {
                defaultMaterial = (cachedOnly ? AssetDatabase.GetCached(dmGuid) : AssetDatabase.Get(dmGuid)) as PhysicsMaterial;
                if (defaultMaterial == null)
                    Debug.LogWarning($"[PlayerSettings] Default physics material {dmGuid} is missing.");
            }

            var scene = Resources.Scene.Current;
            if (scene != null)
            {
                scene.Physics.Gravity = new Vector.Float3(gx, gy, gz);
                scene.Physics.SolverIterations = solverIter;
                scene.Physics.RelaxIterations = relaxIter;
                scene.Physics.Substep = subSteps;
                scene.Physics.AllowSleep = sleep;
                scene.Physics.UseMultithreading = mt;
                scene.Physics.AutoSyncTransforms = sync;
                scene.Physics.EnhancedDeterminism = determ;
                scene.Physics.ThreadModel = persistThreads ? PhysicsThreadModel.Persistent : PhysicsThreadModel.Regular;
                scene.Physics.EnableAuxiliaryContactPoints = auxcp;
                scene.Physics.PersistentContactManifold = persistManifold;
                scene.Physics.SpeculativeRelaxationFactor = specRelax;
                scene.Physics.SweepVelocityThreshold = sweepVelocity;
                scene.Physics.BounceThreshold = bounceThreshold;
                scene.Physics.QueriesHitTriggers = queriesHitTriggers;
                scene.Physics.DefaultMaterial = defaultMaterial;
                scene.Physics2D.Gravity = new Vector.Float2(gx, gy);
                scene.Physics2D.AutoSyncTransforms = sync;
                scene.Physics2D.QueriesHitTriggers = queriesHitTriggers;
            }

            // Collision matrix (uint[] serializes as a compound holding an "array" list)
            if (settings.TryGet("CollisionMatrixRows", out var cmProp) && cmProp!.TryGet("array", out var rows)
                && rows!.TagType == EchoType.List)
            {
                int i = 0;
                foreach (var row in rows.List)
                {
                    if (i >= 32) break;
                    uint val = row.UIntValue;
                    for (int j = 0; j < 32; j++)
                        CollisionMatrix.SetLayerCollision(i, j, (val & (1u << j)) != 0);
                    i++;
                }
            }

            Debug.Log("[PlayerSettings] Physics applied.");
        }
        catch (Exception ex) { Debug.LogWarning($"[PlayerSettings] Failed to apply physics: {ex.Message}"); }
    }

    private static void ApplyAudio(Func<string, EchoObject?> read)
    {
        var settings = read("Audio");
        if (settings == null) return;

        try
        {
            float vol = settings.TryGet("GlobalVolume", out var v) ? v!.FloatValue : 1f;
            AudioContext.MasterVolume = vol;
            Debug.Log("[PlayerSettings] Audio applied.");
        }
        catch (Exception ex) { Debug.LogWarning($"[PlayerSettings] Failed to apply audio: {ex.Message}"); }
    }

    /// <summary>
    /// Quality-level render pipeline overrides (per-level customRenderPipeline). Must run
    /// before ApplyGraphics so the assignment chain resolves tier override → graphics default.
    /// </summary>
    private static void ApplyQuality(Func<string, EchoObject?> read, bool cachedOnly = false)
    {
        var settings = read("Quality");
        if (settings == null) return;

        try
        {
            ApplyTierPipelineOverride(settings, "PreviewPipeline", QualitySettings.QualityTier.Preview, cachedOnly);
            ApplyTierPipelineOverride(settings, "FullPipeline", QualitySettings.QualityTier.Full, cachedOnly);
        }
        catch (Exception ex) { Debug.LogWarning($"[PlayerSettings] Failed to apply quality: {ex.Message}"); }
    }

    // A failed background request should use the normal fallback, never retry synchronously
    // on the frame that applies settings.
    private static StandardRenderPipelineAsset? ResolvePipeline(Guid id, bool cachedOnly)
    {
        var pipeline = (cachedOnly ? AssetDatabase.GetCached(id) : AssetDatabase.Get(id)) as StandardRenderPipelineAsset;
        if (pipeline == null) return null;
        if (!cachedOnly) pipeline.Renderer.EnsureLoaded();
        else if (pipeline.Renderer.AssetID != Guid.Empty)
        {
            if (AssetDatabase.GetCached(pipeline.Renderer.AssetID) is not StandardRenderData renderer) return null;
            pipeline.Renderer = renderer;
        }
        return pipeline;
    }

    private static void ApplyTierPipelineOverride(EchoObject settings, string key, QualitySettings.QualityTier tier, bool cachedOnly)
    {
        if (!settings.TryGet(key, out var tierProp)
            || !tierProp!.TryGet("AssetID", out var tierId)
            || !Guid.TryParse(tierId!.StringValue, out Guid tierGuid)
            || tierGuid == Guid.Empty)
            return;

        var overrideAsset = ResolvePipeline(tierGuid, cachedOnly);
        QualitySettings.SetPipelineOverride(tier, overrideAsset);
        if (overrideAsset == null)
            Debug.LogWarning($"[PlayerSettings] Quality pipeline override {tierGuid} for {tier} is missing.");
    }

    private static void ApplyGraphics(Func<string, EchoObject?> read, bool cachedOnly = false)
    {
        var settings = read("Graphics");
        if (settings == null) return;

        try
        {
            bool shadows = !settings.TryGet("ShadowsEnabled", out var sh) || sh!.BoolValue;
            float shadowDistance = settings.TryGet("ShadowDistance", out var sd) ? sd!.FloatValue : 100f;
            int shadowAtlasSize = settings.TryGet("ShadowAtlasSize", out var sa) ? sa!.IntValue : 4096;
            bool imageEffects = !settings.TryGet("ImageEffectsEnabled", out var ie) || ie!.BoolValue;
            int antiAliasing = settings.TryGet("AntiAliasing", out var aa) ? aa!.IntValue : 0;
            int colorSpace = settings.TryGet("ColorSpace", out var cs) ? cs!.IntValue : 0;

            QualitySettings.ShadowsEnabled = shadows;
            QualitySettings.ShadowDistance = shadowDistance;
            QualitySettings.ShadowAtlasSize = shadowAtlasSize;
            QualitySettings.ImageEffectsEnabled = imageEffects;
            QualitySettings.AntiAliasing = Enum.IsDefined((QualitySettings.AntiAliasingMode)antiAliasing)
                ? (QualitySettings.AntiAliasingMode)antiAliasing
                : QualitySettings.AntiAliasingMode.Disabled;
            QualitySettings.ColorSpace = Enum.IsDefined((ColorSpace)colorSpace)
                ? (ColorSpace)colorSpace
                : ColorSpace.Linear;

            if (settings.TryGet("DefaultPipeline", out var pipelineProp)
                && pipelineProp!.TryGet("AssetID", out var pipelineId)
                && Guid.TryParse(pipelineId!.StringValue, out Guid pipelineGuid)
                && pipelineGuid != Guid.Empty)
            {
                var pipeline = ResolvePipeline(pipelineGuid, cachedOnly);
                StandardPipelineAssignment.GraphicsDefault = pipeline;
                if (pipeline == null)
                    Debug.LogWarning($"[PlayerSettings] Default pipeline {pipelineGuid} is missing.");
            }

            // Quality-level customRenderPipeline: a tier override set by Quality.yaml
            // (applied by ApplyQuality) wins over the graphics default once both are loaded.
            StandardPipelineAssignment.Apply();

            if (settings.TryGet("PipelineGlobalSettings", out var globalProp)
                && globalProp!.TryGet("AssetID", out var globalId)
                && Guid.TryParse(globalId!.StringValue, out Guid globalGuid)
                && globalGuid != Guid.Empty)
            {
                StandardRenderPipelineGlobalSettings.Active =
                    (cachedOnly ? AssetDatabase.GetCached(globalGuid) : AssetDatabase.Get(globalGuid)) as StandardRenderPipelineGlobalSettings;
                if (StandardRenderPipelineGlobalSettings.Active == null)
                    Debug.LogWarning($"[PlayerSettings] Pipeline global settings {globalGuid} is missing.");
            }

            Debug.Log("[PlayerSettings] Graphics applied.");
        }
        catch (Exception ex) { Debug.LogWarning($"[PlayerSettings] Failed to apply graphics: {ex.Message}"); }
    }

    private static void ApplyPlayer(Func<string, EchoObject?> read)
    {
        var settings = read("Player");
        if (settings == null) return;

        ApplyPlayer(settings);
    }

    private static void ApplyPlayer(EchoObject settings)
    {

        try
        {
            if (!Application.IsEditor)
                Application.TargetFrameRate = settings.TryGet("TargetFrameRate", out var frameRate)
                    ? Math.Max(0, frameRate!.IntValue) : 0;
            var orientation = ScreenOrientation.AutoRotation;
            if (settings.TryGet("DefaultOrientation", out var orientationProperty))
            {
                int raw = orientationProperty!.IntValue;
                if (Enum.IsDefined(typeof(ScreenOrientation), raw))
                    orientation = (ScreenOrientation)raw;
            }

            // Flags first: the first AutoRotation request must already carry the full policy.
            Screen.AutoRotateToPortrait = !settings.TryGet("AutoRotateToPortrait", out var portrait) || portrait!.BoolValue;
            Screen.AutoRotateToPortraitUpsideDown =
                !settings.TryGet("AutoRotateToPortraitUpsideDown", out var portraitDown) || portraitDown!.BoolValue;
            Screen.AutoRotateToLandscapeLeft =
                !settings.TryGet("AutoRotateToLandscapeLeft", out var landscapeLeft) || landscapeLeft!.BoolValue;
            Screen.AutoRotateToLandscapeRight =
                !settings.TryGet("AutoRotateToLandscapeRight", out var landscapeRight) || landscapeRight!.BoolValue;
            Screen.Orientation = orientation;
            // Default ON for player builds so mobile/desktop games stay awake unless opted out.
            bool keepAwake = !settings.TryGet("KeepScreenOn", out var awake) || awake!.BoolValue;
            Screen.SleepTimeout = keepAwake ? SleepTimeout.NeverSleep : SleepTimeout.SystemSetting;

            Debug.Log($"[PlayerSettings] Screen orientation: {orientation}, keepScreenOn: {keepAwake}, targetFrameRate: {Application.TargetFrameRate}.");
        }
        catch (Exception ex) { Debug.LogWarning($"[PlayerSettings] Failed to apply player settings: {ex.Message}"); }
    }

    private static void ApplyTime(Func<string, EchoObject?> read)
    {
        var settings = read("Time");
        if (settings == null) return;

        try
        {
            float fixedDt = settings.TryGet("FixedTimestep", out var ft) ? ft!.FloatValue : 1f / 60f;
            float timeScale = settings.TryGet("DefaultTimeScale", out var ts) ? ts!.FloatValue : 1f;
            int maxIter = settings.TryGet("MaxFixedIterations", out var mi) ? mi!.IntValue : 3;

            Time.FixedDeltaTime = fixedDt;
            Time.TimeScale = timeScale;
            Time.MaxFixedIterations = maxIter;
            Debug.Log("[PlayerSettings] Time applied.");
        }
        catch (Exception ex) { Debug.LogWarning($"[PlayerSettings] Failed to apply time: {ex.Message}"); }
    }

    private static void ApplyTagsAndLayers(Func<string, EchoObject?> read)
    {
        var settings = read("Tags & Layers");
        if (settings != null)
        {
            try
            {
                // Tags is a List<string> which Echo serializes either as a bare list or a Compound holding "$values" / "array".
                if (settings.TryGet("Tags", out var tagsProp) && UnwrapList(tagsProp) is { } tagsList)
                {
                    TagLayerManager.tags.Clear();
                    foreach (var tag in tagsList.List)
                        TagLayerManager.tags.Add(tag.StringValue);
                }

                // Layers is a string[] (serializes as a compound holding "array" / "$values", or a bare list).
                if (settings.TryGet("Layers", out var layersProp) && UnwrapList(layersProp) is { } layers)
                {
                    int i = 0;
                    foreach (var layer in layers.List)
                    {
                        if (i >= TagLayerManager.layers.Length) break;
                        TagLayerManager.layers[i++] = layer.StringValue;
                    }
                }

                // Optional SortingLayers list (entries of { Id, Name, Order } or plain name strings).
                if (settings.TryGet("SortingLayers", out var sortingProp) && sortingProp != null)
                    ApplySortingLayersList(sortingProp);

                Debug.Log("[PlayerSettings] Tags & Layers applied.");
            }
            catch (Exception ex) { Debug.LogWarning($"[PlayerSettings] Failed to apply tags/layers: {ex.Message}"); }
        }

        var dedicatedSorting = read("SortingLayers");
        if (dedicatedSorting != null)
        {
            try
            {
                if (dedicatedSorting.TryGet("SortingLayers", out var slProp) && slProp != null)
                    ApplySortingLayersList(slProp);
                else if (dedicatedSorting.TagType == EchoType.List)
                    ApplySortingLayersList(dedicatedSorting);
            }
            catch (Exception ex) { Debug.LogWarning($"[PlayerSettings] Failed to apply sorting layers: {ex.Message}"); }
        }
    }

    private static EchoObject? UnwrapList(EchoObject? prop)
    {
        if (prop == null)
            return null;
        if (prop.TagType == EchoType.List)
            return prop;
        if (prop.TryGet("$values", out var vals) && vals!.TagType == EchoType.List)
            return vals;
        if (prop.TryGet("array", out var arr) && arr!.TagType == EchoType.List)
            return arr;
        return null;
    }

    private static void ApplySortingLayersList(EchoObject listProp)
    {
        EchoObject? actualList = UnwrapList(listProp);
        if (actualList == null)
            return;

        var entries = new System.Collections.Generic.List<SortingLayerEntry>();
        int idx = 0;
        foreach (var item in actualList.List)
        {
            if (item.TagType == EchoType.String)
            {
                string name = item.StringValue;
                if (!string.IsNullOrWhiteSpace(name))
                    entries.Add(new SortingLayerEntry(0, name, idx++));
            }
            else if (item.TagType == EchoType.Compound)
            {
                string name = item.TryGet("Name", out var n) ? n!.StringValue : string.Empty;
                int id = item.TryGet("Id", out var idTag) ? idTag!.IntValue : 0;
                int order = item.TryGet("Order", out var ordTag) ? ordTag!.IntValue : idx;
                if (!string.IsNullOrWhiteSpace(name))
                    entries.Add(new SortingLayerEntry(id, name, order));
                idx++;
            }
        }
        if (entries.Count > 0)
            SortingLayer.SetLayers(entries);
    }

    private static void ApplyGeneral(Func<string, EchoObject?> read)
    {
        var settings = read("General");
        if (settings == null) return;

        try
        {
            if (settings.TryGet("CompanyName", out var company) && !string.IsNullOrWhiteSpace(company?.StringValue))
                Application.CompanyName = company.StringValue;
            if (settings.TryGet("ProductName", out var product) && !string.IsNullOrWhiteSpace(product?.StringValue))
                Application.ProductName = product.StringValue;
        }
        catch (Exception ex) { Debug.LogWarning($"[PlayerSettings] Failed to apply general settings: {ex.Message}"); }
    }

    private static EchoObject? Read(string dir, string name)
    {
        string path = Path.Combine(dir, $"{name}.yaml");
        if (!File.Exists(path)) return null;

        try
        {
            return EchoObject.ReadFromYaml(File.ReadAllText(path));
        }
        catch
        {
            return null;
        }
    }

    private static EchoObject? Read(IAssetStreamProvider provider, string settingsPrefix, string name)
    {
        string path = settingsPrefix + "/" + name + ".yaml";
        try
        {
            using Stream? stream = provider.OpenRead(path);
            if (stream == null)
                return null;
            using var reader = new StreamReader(stream);
            return EchoObject.ReadFromYaml(reader.ReadToEnd());
        }
        catch
        {
            return null;
        }
    }
}
