// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;

using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Runtime.AssetImporting;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Importers;

/// <summary>
/// Discovers, orders, hashes, and dispatches user-authored <see cref="AssetPostprocessor"/>
/// subclasses across the editor import pipeline. Cleared on <see cref="OnAssemblyUnloadAttribute"/>
/// (via <see cref="EditorRegistries.ClearAll"/>) so collectible user script ALCs are never pinned.
/// </summary>
public static class AssetPostprocessorPipeline
{
    [Flags]
    internal enum Hooks
    {
        None = 0,
        PreAsset = 1 << 0,
        PreTexture = 1 << 1,
        PreModel = 1 << 2,
        PreAudio = 1 << 3,
        PreAnimation = 1 << 4,
        PostTexture = 1 << 5,
        PostCubemap = 1 << 6,
        PostSprites = 1 << 7,
        AssignMaterialModel = 1 << 8,
        PostMaterial = 1 << 9,
        PostAnimation = 1 << 10,
        PostMeshHierarchy = 1 << 11,
        PostModel = 1 << 12,
        PostAudio = 1 << 13,
        PostPrefab = 1 << 14,
        PostAllAssets = 1 << 15,

        AnyTexture = PreAsset | PreTexture | PostTexture | PostCubemap | PostSprites,
        AnyModel = PreAsset | PreModel | PreAnimation | AssignMaterialModel | PostMaterial | PostAnimation | PostMeshHierarchy | PostModel,
        AnyAudio = PreAsset | PreAudio | PostAudio,
        AnyMaterial = PreAsset | PostMaterial,
        AnyPrefab = PreAsset | PostPrefab,
        AnyPerAsset = PreAsset | PreTexture | PreModel | PreAudio | PreAnimation
            | PostTexture | PostCubemap | PostSprites | AssignMaterialModel | PostMaterial
            | PostAnimation | PostMeshHierarchy | PostModel | PostAudio | PostPrefab,
    }

    internal sealed class Descriptor
    {
        public required Type Type { get; init; }
        public required int Order { get; init; }
        public required uint Version { get; init; }
        public required Hooks Hooks { get; init; }
        public MethodInfo? OnPostprocessAllAssetsMethod { get; init; }
        public bool OnPostprocessAllAssetsTakesDomainReload { get; init; }
    }

    private static readonly List<Descriptor> s_discovered = [];
    private static List<Descriptor>? s_testOverride;
    private static int s_allAssetsDispatchDepth;
    private const int MaxAllAssetsRecursionDepth = 8;

    private static List<Descriptor> ActiveDescriptors => s_testOverride ?? s_discovered;

    internal static int RegisteredCount => ActiveDescriptors.Count;

    /// <summary>Clears all cached postprocessor metadata (called by <see cref="EditorRegistries.ClearAll"/>).</summary>
    internal static void Clear()
    {
        s_discovered.Clear();
    }

    /// <summary>Scans a candidate type discovered by <see cref="EditorRegistries"/>.</summary>
    internal static void ScanType(Type type)
    {
        if (type.IsAbstract || type.IsGenericTypeDefinition) return;
        if (!typeof(AssetPostprocessor).IsAssignableFrom(type)) return;
        if (type.GetCustomAttribute<ManualPostprocessorRegistrationAttribute>() != null) return;

        Descriptor? desc = BuildDescriptor(type);
        if (desc != null)
            s_discovered.Add(desc);
    }

    /// <summary>Sorts all discovered descriptors deterministically by (<see cref="AssetPostprocessor.GetPostprocessOrder"/>, FullName).</summary>
    internal static void SortDiscovered()
    {
        s_discovered.Sort(CompareDescriptors);
    }

    /// <summary>
    /// Isolates a test run to an explicit set of <see cref="AssetPostprocessor"/> types (including
    /// types marked with <see cref="ManualPostprocessorRegistrationAttribute"/>). Dispose the
    /// returned token to restore normal AppDomain discovery.
    /// </summary>
    public static IDisposable PushTestScope(params Type[] processorTypes)
    {
        List<Descriptor>? previous = s_testOverride;
        var list = new List<Descriptor>(processorTypes.Length);
        for (int i = 0; i < processorTypes.Length; i++)
        {
            Descriptor? desc = BuildDescriptor(processorTypes[i]);
            if (desc != null)
                list.Add(desc);
        }
        list.Sort(CompareDescriptors);
        s_testOverride = list;
        return new TestScopeToken(previous);
    }

    private sealed class TestScopeToken(List<Descriptor>? previous) : IDisposable
    {
        private bool _disposed;
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            s_testOverride = previous;
        }
    }

    private static int CompareDescriptors(Descriptor a, Descriptor b)
    {
        int c = a.Order.CompareTo(b.Order);
        return c != 0 ? c : string.Compare(a.Type.FullName, b.Type.FullName, StringComparison.Ordinal);
    }

    private static Descriptor? BuildDescriptor(Type type)
    {
        if (type.IsAbstract || !typeof(AssetPostprocessor).IsAssignableFrom(type))
            return null;

        int order = 0;
        uint version = 0;
        try
        {
            if (Activator.CreateInstance(type) is AssetPostprocessor probe)
            {
                order = probe.GetPostprocessOrder();
                version = probe.GetVersion();
            }
        }
        catch (Exception ex)
        {
            Debug.LogError($"[AssetPostprocessor] Failed to instantiate '{type.FullName}': {ex.Message}");
            return null;
        }

        Hooks hooks = Hooks.None;
        if (Overrides(type, nameof(AssetPostprocessor.OnPreprocessAsset))) hooks |= Hooks.PreAsset;
        if (Overrides(type, nameof(AssetPostprocessor.OnPreprocessTexture))) hooks |= Hooks.PreTexture;
        if (Overrides(type, nameof(AssetPostprocessor.OnPreprocessModel))) hooks |= Hooks.PreModel;
        if (Overrides(type, nameof(AssetPostprocessor.OnPreprocessAudio))) hooks |= Hooks.PreAudio;
        if (Overrides(type, nameof(AssetPostprocessor.OnPreprocessAnimation))) hooks |= Hooks.PreAnimation;
        if (Overrides(type, nameof(AssetPostprocessor.OnPostprocessTexture))) hooks |= Hooks.PostTexture;
        if (Overrides(type, nameof(AssetPostprocessor.OnPostprocessCubemap))) hooks |= Hooks.PostCubemap;
        if (Overrides(type, nameof(AssetPostprocessor.OnPostprocessSprites))) hooks |= Hooks.PostSprites;
        if (Overrides(type, nameof(AssetPostprocessor.OnAssignMaterialModel))) hooks |= Hooks.AssignMaterialModel;
        if (Overrides(type, nameof(AssetPostprocessor.OnPostprocessMaterial))) hooks |= Hooks.PostMaterial;
        if (Overrides(type, nameof(AssetPostprocessor.OnPostprocessAnimation))) hooks |= Hooks.PostAnimation;
        if (Overrides(type, nameof(AssetPostprocessor.OnPostprocessMeshHierarchy))) hooks |= Hooks.PostMeshHierarchy;
        if (Overrides(type, nameof(AssetPostprocessor.OnPostprocessModel))) hooks |= Hooks.PostModel;
        if (Overrides(type, nameof(AssetPostprocessor.OnPostprocessAudio))) hooks |= Hooks.PostAudio;
        if (Overrides(type, nameof(AssetPostprocessor.OnPostprocessPrefab))) hooks |= Hooks.PostPrefab;

        MethodInfo? allAssetsMethod = FindOnPostprocessAllAssetsMethod(type, out bool takesReload);
        if (allAssetsMethod != null)
            hooks |= Hooks.PostAllAssets;

        if (hooks == Hooks.None)
            return null;

        return new Descriptor
        {
            Type = type,
            Order = order,
            Version = version,
            Hooks = hooks,
            OnPostprocessAllAssetsMethod = allAssetsMethod,
            OnPostprocessAllAssetsTakesDomainReload = takesReload,
        };
    }

    private static bool Overrides(Type type, string methodName)
    {
        MethodInfo[] methods = type.GetMethods(BindingFlags.Instance | BindingFlags.Public);
        for (int i = 0; i < methods.Length; i++)
        {
            MethodInfo m = methods[i];
            if (m.Name == methodName && m.GetBaseDefinition().DeclaringType == typeof(AssetPostprocessor))
                return m.DeclaringType != typeof(AssetPostprocessor);
        }
        return false;
    }

    private static MethodInfo? FindOnPostprocessAllAssetsMethod(Type type, out bool takesDomainReload)
    {
        takesDomainReload = false;
        const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        MethodInfo[] methods = type.GetMethods(flags);
        MethodInfo? fourParam = null;

        for (int i = 0; i < methods.Length; i++)
        {
            MethodInfo m = methods[i];
            if (m.Name != "OnPostprocessAllAssets") continue;
            ParameterInfo[] p = m.GetParameters();
            if (p.Length == 5
                && p[0].ParameterType == typeof(string[])
                && p[1].ParameterType == typeof(string[])
                && p[2].ParameterType == typeof(string[])
                && p[3].ParameterType == typeof(string[])
                && p[4].ParameterType == typeof(bool))
            {
                takesDomainReload = true;
                return m;
            }
            if (p.Length == 4
                && p[0].ParameterType == typeof(string[])
                && p[1].ParameterType == typeof(string[])
                && p[2].ParameterType == typeof(string[])
                && p[3].ParameterType == typeof(string[]))
            {
                fourParam = m;
            }
        }

        return fourParam;
    }

    private static Hooks RelevantHooksForImporter(Type importerType)
    {
        if (typeof(TextureImporter).IsAssignableFrom(importerType)) return Hooks.AnyTexture;
        if (typeof(EditorModelImporter).IsAssignableFrom(importerType)) return Hooks.AnyModel;
        if (typeof(AudioImporter).IsAssignableFrom(importerType)) return Hooks.AnyAudio;
        if (typeof(MaterialImporter).IsAssignableFrom(importerType)
            || importerType.Name.Contains("MatImporter", StringComparison.OrdinalIgnoreCase)) return Hooks.AnyMaterial;
        if (typeof(PrefabImporter).IsAssignableFrom(importerType)
            || importerType.Name.Contains("PrefabImporter", StringComparison.OrdinalIgnoreCase)) return Hooks.AnyPrefab;
        return Hooks.PreAsset;
    }

    /// <summary>
    /// Returns true if any registered postprocessor defines a per-asset preprocess or postprocess
    /// hook relevant to <paramref name="importerType"/> (forcing main-thread import execution).
    /// Returns false when no matching postprocessors exist, keeping background worker throughput intact.
    /// </summary>
    internal static bool HasAssetHooksForImporter(Type importerType)
    {
        List<Descriptor> descriptors = ActiveDescriptors;
        if (descriptors.Count == 0) return false;
        Hooks mask = RelevantHooksForImporter(importerType);
        for (int i = 0; i < descriptors.Count; i++)
        {
            if ((descriptors[i].Hooks & mask) != 0)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Computes a deterministic hash covering every active postprocessor applicable to
    /// <paramref name="importerType"/> (type name, <see cref="AssetPostprocessor.GetVersion"/>,
    /// <see cref="AssetPostprocessor.GetPostprocessOrder"/>, and active hook flags).
    /// Returns an empty string when no per-asset postprocessors apply, avoiding spurious reimports
    /// on projects with no custom postprocessors.
    /// </summary>
    internal static string ComputePostprocessorHash(Type importerType)
    {
        List<Descriptor> descriptors = ActiveDescriptors;
        if (descriptors.Count == 0) return "";
        Hooks mask = RelevantHooksForImporter(importerType);

        StringBuilder? sb = null;
        for (int i = 0; i < descriptors.Count; i++)
        {
            Descriptor d = descriptors[i];
            Hooks active = d.Hooks & mask;
            if (active == 0) continue;
            sb ??= new StringBuilder();
            sb.Append(d.Type.FullName).Append('|').Append(d.Version).Append('|').Append(d.Order).Append('|').Append((int)active).Append(';');
        }

        if (sb == null) return "";

        byte[] bytes = Encoding.UTF8.GetBytes(sb.ToString());
        ulong hash = 14695981039346656037UL;
        for (int i = 0; i < bytes.Length; i++)
        {
            hash ^= bytes[i];
            hash *= 1099511628211UL;
        }
        return $"{bytes.Length:X8}{hash:X16}";
    }

    private static AssetPostprocessor? Instantiate(Descriptor d, AssetImporter importer, ImportContext ctx)
    {
        try
        {
            if (Activator.CreateInstance(d.Type) is not AssetPostprocessor instance)
                return null;
            instance.AssetPath = importer.AssetPath;
            instance.AssetImporter = importer;
            instance.Context = ctx;
            return instance;
        }
        catch (Exception ex)
        {
            Debug.LogError($"[AssetPostprocessor] Failed to create '{d.Type.FullName}' for '{importer.AssetPath}': {ex.Message}");
            return null;
        }
    }

    /// <summary>Runs matching <c>OnPreprocess*</c> callbacks in order before <see cref="AssetImporter.Import"/>.</summary>
    internal static void RunPreprocess(AssetImporter importer, ImportContext ctx)
    {
        List<Descriptor> descriptors = ActiveDescriptors;
        if (descriptors.Count == 0) return;

        bool isTexture = importer is TextureImporter;
        bool isModel = importer is EditorModelImporter;
        bool isAudio = importer is AudioImporter;

        for (int i = 0; i < descriptors.Count; i++)
        {
            Descriptor d = descriptors[i];
            bool wantsAsset = (d.Hooks & Hooks.PreAsset) != 0;
            bool wantsTex = isTexture && (d.Hooks & Hooks.PreTexture) != 0;
            bool wantsModel = isModel && (d.Hooks & Hooks.PreModel) != 0;
            bool wantsAnim = isModel && (d.Hooks & Hooks.PreAnimation) != 0;
            bool wantsAudio = isAudio && (d.Hooks & Hooks.PreAudio) != 0;

            if (!wantsAsset && !wantsTex && !wantsModel && !wantsAnim && !wantsAudio)
                continue;

            AssetPostprocessor? pp = Instantiate(d, importer, ctx);
            if (pp == null) continue;

            if (wantsAsset) InvokeSafe(d, importer.AssetPath, nameof(AssetPostprocessor.OnPreprocessAsset), pp.OnPreprocessAsset);
            if (wantsTex) InvokeSafe(d, importer.AssetPath, nameof(AssetPostprocessor.OnPreprocessTexture), pp.OnPreprocessTexture);
            if (wantsModel) InvokeSafe(d, importer.AssetPath, nameof(AssetPostprocessor.OnPreprocessModel), pp.OnPreprocessModel);
            if (wantsAnim) InvokeSafe(d, importer.AssetPath, nameof(AssetPostprocessor.OnPreprocessAnimation), pp.OnPreprocessAnimation);
            if (wantsAudio) InvokeSafe(d, importer.AssetPath, nameof(AssetPostprocessor.OnPreprocessAudio), pp.OnPreprocessAudio);
        }

        // Propagate settings initialized or mutated via importer.MetaSettings back to ImportContext.
        if (importer.MetaSettings != null && !ReferenceEquals(ctx.Settings, importer.MetaSettings))
            ctx.Settings = importer.MetaSettings;
    }

    /// <summary>
    /// Runs model-specific postprocess callbacks inside <see cref="EditorModelImporter.Import"/>
    /// BEFORE <c>data.RootGO</c> is serialized into <see cref="PrefabAsset.GameObjectData"/>.
    /// </summary>
    internal static void RunModelImportPostprocess(EditorModelImporter importer, ImportContext ctx, ModelImportResult data)
    {
        List<Descriptor> descriptors = ActiveDescriptors;
        if (descriptors.Count == 0) return;

        bool anyAssign = false, anyMat = false, anyAnim = false, anyMeshHier = false, anyModel = false;
        for (int i = 0; i < descriptors.Count; i++)
        {
            Hooks h = descriptors[i].Hooks;
            if ((h & Hooks.AssignMaterialModel) != 0) anyAssign = true;
            if ((h & Hooks.PostMaterial) != 0) anyMat = true;
            if ((h & Hooks.PostAnimation) != 0) anyAnim = true;
            if ((h & Hooks.PostMeshHierarchy) != 0) anyMeshHier = true;
            if ((h & Hooks.PostModel) != 0) anyModel = true;
        }
        if (!anyAssign && !anyMat && !anyAnim && !anyMeshHier && !anyModel)
            return;

        // 1. OnAssignMaterialModel (per renderer material slot, first non-null return wins)
        if (anyAssign && data.RootGO != null)
        {
            var matByGuid = new Dictionary<Guid, Material>(data.Materials.Count);
            for (int i = 0; i < data.Materials.Count; i++)
                matByGuid[data.Materials[i].AssetID] = data.Materials[i];

            foreach (MeshRenderer renderer in data.RootGO.GetComponentsInChildren<MeshRenderer>(includeSelf: true, includeInactive: true))
                RunAssignMaterialOnSlots(descriptors, importer, ctx, renderer, renderer.Materials, matByGuid);

            foreach (SkinnedMeshRenderer renderer in data.RootGO.GetComponentsInChildren<SkinnedMeshRenderer>(includeSelf: true, includeInactive: true))
                RunAssignMaterialOnSlots(descriptors, importer, ctx, renderer, renderer.Materials, matByGuid);
        }

        // 2. OnPostprocessMaterial (for each embedded model material)
        if (anyMat)
        {
            for (int m = 0; m < data.Materials.Count; m++)
            {
                Material mat = data.Materials[m];
                for (int i = 0; i < descriptors.Count; i++)
                {
                    Descriptor d = descriptors[i];
                    if ((d.Hooks & Hooks.PostMaterial) == 0) continue;
                    AssetPostprocessor? pp = Instantiate(d, importer, ctx);
                    if (pp != null)
                        InvokeSafe(d, importer.AssetPath, nameof(AssetPostprocessor.OnPostprocessMaterial), () => pp.OnPostprocessMaterial(mat));
                }
            }
        }

        // 3. OnPostprocessAnimation
        if (anyAnim && data.RootGO != null)
        {
            for (int a = 0; a < data.Animations.Count; a++)
            {
                AnimationClip clip = data.Animations[a];
                for (int i = 0; i < descriptors.Count; i++)
                {
                    Descriptor d = descriptors[i];
                    if ((d.Hooks & Hooks.PostAnimation) == 0) continue;
                    AssetPostprocessor? pp = Instantiate(d, importer, ctx);
                    if (pp != null)
                        InvokeSafe(d, importer.AssetPath, nameof(AssetPostprocessor.OnPostprocessAnimation), () => pp.OnPostprocessAnimation(data.RootGO, clip));
                }
            }
        }

        // 4. OnPostprocessMeshHierarchy
        if (anyMeshHier && data.RootGO != null)
        {
            for (int i = 0; i < descriptors.Count; i++)
            {
                Descriptor d = descriptors[i];
                if ((d.Hooks & Hooks.PostMeshHierarchy) == 0) continue;
                AssetPostprocessor? pp = Instantiate(d, importer, ctx);
                if (pp != null)
                    InvokeSafe(d, importer.AssetPath, nameof(AssetPostprocessor.OnPostprocessMeshHierarchy), () => pp.OnPostprocessMeshHierarchy(data.RootGO));
            }
        }

        // 5. OnPostprocessModel
        if (anyModel && data.RootGO != null)
        {
            for (int i = 0; i < descriptors.Count; i++)
            {
                Descriptor d = descriptors[i];
                if ((d.Hooks & Hooks.PostModel) == 0) continue;
                AssetPostprocessor? pp = Instantiate(d, importer, ctx);
                if (pp != null)
                    InvokeSafe(d, importer.AssetPath, nameof(AssetPostprocessor.OnPostprocessModel), () => pp.OnPostprocessModel(data.RootGO));
            }
        }
    }

    private static void RunAssignMaterialOnSlots(
        List<Descriptor> descriptors,
        EditorModelImporter importer,
        ImportContext ctx,
        MonoBehaviour renderer,
        List<AssetRef<Material>> slots,
        Dictionary<Guid, Material> matByGuid)
    {
        for (int s = 0; s < slots.Count; s++)
        {
            Guid currentId = slots[s].AssetID;
            Material? sourceMat = currentId != Guid.Empty && matByGuid.TryGetValue(currentId, out Material? found)
                ? found
                : (currentId != Guid.Empty ? AssetDatabase.Get(currentId) as Material : null);
            if (sourceMat == null) continue;

            for (int i = 0; i < descriptors.Count; i++)
            {
                Descriptor d = descriptors[i];
                if ((d.Hooks & Hooks.AssignMaterialModel) == 0) continue;
                AssetPostprocessor? pp = Instantiate(d, importer, ctx);
                if (pp == null) continue;

                Material? replacement = null;
                try
                {
                    replacement = pp.OnAssignMaterialModel(sourceMat, renderer);
                }
                catch (Exception ex)
                {
                    Debug.LogError($"[AssetPostprocessor] {d.Type.FullName}.OnAssignMaterialModel('{importer.AssetPath}') threw: {ex.Message}\n{ex.StackTrace}");
                }

                if (replacement != null && replacement.AssetID != Guid.Empty)
                {
                    slots[s] = new AssetRef<Material>(replacement.AssetID);
                    ctx.AddDependency(replacement.AssetID, "Material");
                    break; // First non-null assignment wins, matching Unity semantics.
                }
            }
        }
    }

    /// <summary>Runs asset-type postprocess callbacks after <see cref="AssetImporter.Import"/> and before cache serialization.</summary>
    internal static void RunPostprocess(AssetImporter importer, ImportContext ctx)
    {
        List<Descriptor> descriptors = ActiveDescriptors;
        if (descriptors.Count == 0 || ctx.MainAsset == null) return;

        if (ctx.MainAsset is Texture2D tex2D)
        {
            Sprite[]? sprites = null;
            for (int i = 0; i < descriptors.Count; i++)
            {
                Descriptor d = descriptors[i];
                if ((d.Hooks & Hooks.PostTexture) != 0)
                {
                    AssetPostprocessor? pp = Instantiate(d, importer, ctx);
                    if (pp != null)
                        InvokeSafe(d, importer.AssetPath, nameof(AssetPostprocessor.OnPostprocessTexture), () => pp.OnPostprocessTexture(tex2D));
                }
                if ((d.Hooks & Hooks.PostSprites) != 0)
                {
                    sprites ??= CollectSprites(ctx);
                    if (sprites.Length > 0)
                    {
                        AssetPostprocessor? pp = Instantiate(d, importer, ctx);
                        if (pp != null)
                            InvokeSafe(d, importer.AssetPath, nameof(AssetPostprocessor.OnPostprocessSprites), () => pp.OnPostprocessSprites(tex2D, sprites));
                    }
                }
            }
        }
        else if (ctx.MainAsset is Cubemap cubemap)
        {
            for (int i = 0; i < descriptors.Count; i++)
            {
                Descriptor d = descriptors[i];
                if ((d.Hooks & Hooks.PostCubemap) == 0) continue;
                AssetPostprocessor? pp = Instantiate(d, importer, ctx);
                if (pp != null)
                    InvokeSafe(d, importer.AssetPath, nameof(AssetPostprocessor.OnPostprocessCubemap), () => pp.OnPostprocessCubemap(cubemap));
            }
        }
        else if (ctx.MainAsset is AudioClip audioClip)
        {
            for (int i = 0; i < descriptors.Count; i++)
            {
                Descriptor d = descriptors[i];
                if ((d.Hooks & Hooks.PostAudio) == 0) continue;
                AssetPostprocessor? pp = Instantiate(d, importer, ctx);
                if (pp != null)
                    InvokeSafe(d, importer.AssetPath, nameof(AssetPostprocessor.OnPostprocessAudio), () => pp.OnPostprocessAudio(audioClip));
            }
        }
        else if (ctx.MainAsset is Material material)
        {
            for (int i = 0; i < descriptors.Count; i++)
            {
                Descriptor d = descriptors[i];
                if ((d.Hooks & Hooks.PostMaterial) == 0) continue;
                AssetPostprocessor? pp = Instantiate(d, importer, ctx);
                if (pp != null)
                    InvokeSafe(d, importer.AssetPath, nameof(AssetPostprocessor.OnPostprocessMaterial), () => pp.OnPostprocessMaterial(material));
            }
        }
        else if (ctx.MainAsset is PrefabAsset prefab && importer is not EditorModelImporter)
        {
            bool anyPrefabHook = false;
            for (int i = 0; i < descriptors.Count; i++)
            {
                if ((descriptors[i].Hooks & Hooks.PostPrefab) != 0)
                {
                    anyPrefabHook = true;
                    break;
                }
            }

            if (anyPrefabHook && prefab.GameObjectData != null)
            {
                GameObject? root = GameObject.DeserializePreservingIdentifiers(prefab.GameObjectData);
                if (root != null)
                {
                    try
                    {
                        for (int i = 0; i < descriptors.Count; i++)
                        {
                            Descriptor d = descriptors[i];
                            if ((d.Hooks & Hooks.PostPrefab) == 0) continue;
                            AssetPostprocessor? pp = Instantiate(d, importer, ctx);
                            if (pp != null)
                                InvokeSafe(d, importer.AssetPath, nameof(AssetPostprocessor.OnPostprocessPrefab), () => pp.OnPostprocessPrefab(root));
                        }

                        var serCtx = ImportHelper.CreateTrackingContext();
                        EchoObject? reserialized = Serializer.Serialize(typeof(object), root, serCtx);
                        if (reserialized != null)
                        {
                            prefab.GameObjectData = reserialized;
                            foreach (var dep in serCtx.Dependencies)
                                ctx.AddDependency(dep.Guid, dep.Role);
                        }
                    }
                    finally
                    {
                        root.Dispose();
                    }
                }
            }
        }
    }

    /// <summary>
    /// Invokes static <c>OnPostprocessAllAssets</c> callbacks across all registered postprocessors
    /// in <see cref="AssetPostprocessor.GetPostprocessOrder"/> order, with recursion depth protection.
    /// </summary>
    internal static void DispatchAllAssets(
        string[] importedAssets,
        string[] deletedAssets,
        string[] movedAssets,
        string[] movedFromAssetPaths,
        bool didDomainReload = false)
    {
        List<Descriptor> descriptors = ActiveDescriptors;
        if (descriptors.Count == 0) return;
        if (!didDomainReload && importedAssets.Length == 0 && deletedAssets.Length == 0 && movedAssets.Length == 0)
            return;

        if (s_allAssetsDispatchDepth >= MaxAllAssetsRecursionDepth)
        {
            Debug.LogWarning($"[AssetPostprocessor] OnPostprocessAllAssets recursion depth exceeded ({MaxAllAssetsRecursionDepth}); breaking cycle.");
            return;
        }

        s_allAssetsDispatchDepth++;
        try
        {
            for (int i = 0; i < descriptors.Count; i++)
            {
                Descriptor d = descriptors[i];
                MethodInfo? method = d.OnPostprocessAllAssetsMethod;
                if (method == null) continue;

                try
                {
                    object[] args = d.OnPostprocessAllAssetsTakesDomainReload
                        ? [importedAssets, deletedAssets, movedAssets, movedFromAssetPaths, didDomainReload]
                        : [importedAssets, deletedAssets, movedAssets, movedFromAssetPaths];
                    method.Invoke(null, args);
                }
                catch (Exception ex)
                {
                    Exception inner = ex is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex;
                    Debug.LogError($"[AssetPostprocessor] {d.Type.FullName}.OnPostprocessAllAssets threw: {inner.Message}\n{inner.StackTrace}");
                }
            }
        }
        finally
        {
            s_allAssetsDispatchDepth--;
        }
    }

    private static Sprite[] CollectSprites(ImportContext ctx)
    {
        var list = new List<Sprite>();
        for (int i = 0; i < ctx.SubAssets.Count; i++)
        {
            if (ctx.SubAssets[i] is Sprite sprite)
                list.Add(sprite);
        }
        return list.ToArray();
    }

    private static void InvokeSafe(Descriptor d, string assetPath, string callbackName, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Debug.LogError($"[AssetPostprocessor] {d.Type.FullName}.{callbackName}('{assetPath}') threw: {ex.Message}\n{ex.StackTrace}");
        }
    }
}
