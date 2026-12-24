// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;

using XEngine.Runtime.Resources;

namespace XEngine.Runtime.AssetImporting;

[Flags]
public enum ModelMeshOptimizationOptions
{
    None = 0,
    PolygonOrder = 1,
    VertexOrder = 2,
    Everything = -1,
}

/// <summary>Normal-stream policy. Legacy retains the original generation flags.</summary>
public enum ModelNormalImportMode
{
    Legacy = -1,
    Import = 0,
    Calculate = 1,
    None = 2,
}

/// <summary>Optional FBX morph normal policy. Legacy/null retain authored delta
/// streams unchanged; explicit modes follow the source importer before dedup.</summary>
public enum ModelBlendShapeNormalImportMode
{
    Legacy = -1,
    Import = 0,
    Calculate = 1,
    None = 2,
}

/// <summary>Face contribution when generating model normals. The distinct
/// legacy hard-edge algorithm (0) is not represented by these weighting formulas.</summary>
public enum ModelNormalCalculationMode
{
    Unweighted = 1,
    AreaWeighted = 2,
    AngleWeighted = 3,
    AreaAndAngleWeighted = 4,
}

/// <summary>Supported tangent-stream policies. Null retains the original generation flag.
/// The legacy calculation algorithms (1 and 4) are separate unsupported policies.</summary>
public enum ModelTangentImportMode
{
    Import = 0,
    None = 2,
    CalculateMikk = 3,
}

/// <summary>Explicit source of FBX/OBJ normal smoothing.
/// None retains separate source polygons;
/// it is independent of NormalImportMode.None, which omits the normal stream.</summary>
public enum ModelNormalSmoothingSource
{
    PreferSmoothingGroups = 0,
    FromSmoothingGroups = 1,
    FromAngle = 2,
    None = 3,
}

/// <summary>Index-buffer width for imported model meshes. Null preserves the
/// direct Runtime importer's source-width behavior; editor imports use Auto.</summary>
public enum ModelImportIndexFormat
{
    Auto = 0,
    UInt16 = 1,
    UInt32 = 2,
}

public struct ModelImporterSettings
{
    /// <summary>Optional source morph-target import. Null retains the existing
    /// enabled behavior, including default(ModelImporterSettings). False omits
    /// targets and weight animation in FBX/glTF/GLB/VRM while retaining TRS and skin.</summary>
    public bool? ImportBlendShapes;

    /// <summary>Optional FBX BlendShape Deform Percent import. Null retains the
    /// enabled default; false initializes renderer weights to zero instead of the
    /// authored channel property. Animation curves and mesh frames are unchanged.</summary>
    public bool? ImportBlendShapeDeformPercent;

    /// <summary>Explicit FBX axis conversion: false keeps a source-root correction,
    /// true bakes axes into data. Null preserves existing imports.</summary>
    public bool? BakeAxisConversion;

    /// <summary>Optional FBX shape-normal policy. Base None omits shape normals;
    /// base Calculate makes shape Import calculate. Null/Legacy preserve existing
    /// output, including default(ModelImporterSettings).</summary>
    public ModelBlendShapeNormalImportMode? BlendShapeNormalImportMode;

    /// <summary>For explicit calculated FBX shape normals, subtract the imported
    /// base normals instead of the calculated source base. Null/false use the
    /// calculated origin. Ignored for the Legacy/null shape policy.</summary>
    public bool? CalculateBlendShapeNormalsDeltaFromImportedNormals;

    /// <summary>Optional FBX/OBJ smoothing. Both settings absent retain the existing importer.
    /// A missing source with an explicit angle uses Prefer Groups.</summary>
    public ModelNormalSmoothingSource? NormalSmoothingSource;
    /// <summary>Optional finite angle in [0,180]. Explicit smoothing defaults to 60 degrees.</summary>
    public float? NormalSmoothingAngle;
    /// <summary>Optional source/omission/Mikk tangent policy. Calculated normals cannot
    /// retain imported tangents; an Import preference effectively calculates Mikk.</summary>
    public ModelTangentImportMode? TangentImportMode;

    /// <summary>Optional weighting for generated normals. Null preserves the previous
    /// calculation exactly. Does not change imported normals or smoothing adjacency.</summary>
    public ModelNormalCalculationMode? NormalCalculationMode;

    /// <summary>Explicit normal policy, or null/Legacy to use the original generation flags.
    /// Null also preserves compatibility for default(ModelImporterSettings).</summary>
    public ModelNormalImportMode? NormalImportMode = ModelNormalImportMode.Legacy;

    /// <summary>Generate normals if the mesh doesn't have them.</summary>
    public bool GenerateNormals = true;

    /// <summary>Use shared-vertex smooth normals instead of flat/faceted. Faces contribute equally.</summary>
    public bool GenerateSmoothNormals = true;

    /// <summary>Force recalculate normals even if the mesh already has them.</summary>
    public bool RecalculateNormals = false;

    /// <summary>Generate tangent vectors for normal mapping.</summary>
    public bool CalculateTangentSpace = true;

    /// <summary>Join vertices with identical complete source attributes. Disable to retain
    /// the source vertex expansion. Near-equal normals or UV seams remain distinct.</summary>
    public bool WeldVertices = true;

    /// <summary>Optional model mesh optimization flags, compatible with imported model metadata.
    /// Null preserves the direct Runtime importer's existing behavior. New Editor meta opts in explicitly; legacy meta remains unchanged.</summary>
    public ModelMeshOptimizationOptions? MeshOptimization;

    /// <summary>Optional output index-buffer width. Null preserves the direct Runtime importer's
    /// source-width behavior. Editor model imports default to Auto.</summary>
    public ModelImportIndexFormat? IndexFormat;

    /// <summary>Compression applied when imported Mesh data is serialized. Off preserves the
    /// legacy raw-float representation; higher tiers select stronger lossless cache compression.</summary>
    public MeshCompressionLevel MeshCompression;

    /// <summary>Add a non-convex MeshCollider to each imported static MeshRenderer. Skinned
    /// renderers are left unchanged, matching the conventional addCollider import behavior.</summary>
    public bool GenerateColliders;

    /// <summary>Persist convex point-cloud collision data on imported Mesh assets. Null keeps
    /// direct Runtime imports unchanged; Editor model imports read imported model metadata.</summary>
    public bool? PreBakeConvexCollisionMesh;

    /// <summary>Persist filtered triangle-soup collision data on imported Mesh assets. Null keeps
    /// direct Runtime imports unchanged; Editor model imports read imported model metadata.</summary>
    public bool? PreBakeTriangleCollisionMesh;

    /// <summary>Import source cameras when the format parser exposes camera nodes. Editor model
    /// imports opt in by default; direct Runtime imports retain their camera-free default.</summary>
    public bool ImportCameras;

    /// <summary>Import source punctual lights when the format parser exposes light nodes. Editor
    /// model imports opt in by default; direct Runtime imports retain their light-free default.</summary>
    public bool ImportLights;

    /// <summary>Sort imported GameObject siblings by name while retaining the source node array
    /// and its indices. Editor model imports opt in by default.</summary>
    public bool SortHierarchyByName;

    /// <summary>Keep an explicit model-import root even when the source has one top-level node.
    /// Editor imports default off so a single source root can become the prefab root.</summary>
    public bool PreserveHierarchy;

    /// <summary>Import FBX visibility animation onto static/skinned renderer Enabled properties.
    /// Direct Runtime imports default off; Editor model imports default on.</summary>
    public bool ImportVisibility;

    /// <summary>Flip V texture coordinate (some formats use top-left origin).</summary>
    public bool FlipUVs = true;

    /// <summary>Uniform scale applied to all vertex positions.</summary>
    public float UnitScale = 1.0f;

    /// <summary>Convert declared source units to meters. True preserves legacy FBX cm-to-m imports.</summary>
    public bool ConvertFileUnits = true;

    /// <summary>Maximum skin influences per vertex: 1, 2 or 4. Other values use the legacy four-influence default.</summary>
    public int SkinBoneCount = 4;

    /// <summary>Remove unused skin-palette entries while retaining the complete Transform hierarchy. Off when absent.</summary>
    public bool StripBones = false;

    /// <summary>Generate a lightmap UV set (UV2) for every mesh via XEngine.Unwrapper. Off by default
    /// (it's slow and some models ship their own UV2); the built-in default models force it on.</summary>
    public bool GenerateLightmapUVs = false;

    /// <summary>Strategy for turning a model's texture references into AssetRefs. Null (the default)
    /// uses <see cref="DefaultModelTextureResolver"/>, which decodes/GPU-uploads immediately - correct
    /// for a direct runtime load with no separate asset-tracking step. The editor importer supplies
    /// its own resolver that only ever produces GUID-backed AssetRefs, with no decode of its own.</summary>
    public IModelTextureResolver? TextureResolver;

    /// <summary>
    /// Rig animation type from the model importer's meta.
    /// 0 = Generic, 1 = Humanoid, 2 = Legacy. Default Generic.
    /// Generic/Humanoid attach <see cref="Animator"/>; Legacy attaches <see cref="AnimationComponent"/>.
    /// </summary>
    public int AnimationType = 0;

    public ModelImporterSettings() { }
}

/// <summary>
/// Result of a model import live objects ready for the asset database to process.
/// </summary>
public class ModelImportResult
{
    /// <summary>Metres per source unit, when known and valid; independent of ConvertFileUnits and UnitScale.</summary>
    public float? SourceUnitToMeters;
    /// <summary>Origin of the source unit; distinguishes file declarations from importer assumptions.</summary>
    public XEngine.Clay.SourceUnitOrigin SourceUnitOrigin;
    public GameObject? RootGO;
    /// <summary>Source root name that became the Prefab root when the implicit importer root was
    /// removed. The Editor uses this to remap legacy root-relative avatar paths.</summary>
    public string? FlattenedSourceRootPathPrefix;
    public List<Mesh> Meshes = [];
    public List<Material> Materials = [];
    public List<AnimationClip> Animations = [];
}

/// <summary>
/// Loads .gltf / .glb / .obj into a fully-baked <see cref="ModelImportResult"/>. Backed by the
/// XEngine.Clay library (the previous in-tree GltfImporter / ObjImporter were retired in favor of
/// this single unified path).
/// </summary>
public class ModelImporter
{
    public ModelImportResult Import(FileInfo assetPath, ModelImporterSettings? settings = null)
    {
        var s = settings ?? new ModelImporterSettings();
        ValidateSettings(s);
        return PostProcess(ClayBackedImporter.Import(assetPath, s), s);
    }

    public ModelImportResult Import(Stream stream, string virtualPath, ModelImporterSettings? settings = null)
    {
        var s = settings ?? new ModelImporterSettings();
        ValidateSettings(s);
        return PostProcess(ClayBackedImporter.Import(stream, virtualPath, s), s);
    }

    private static void ValidateSettings(ModelImporterSettings settings)
    {
        if (settings.MeshCompression is not (MeshCompressionLevel.Off or MeshCompressionLevel.Low
            or MeshCompressionLevel.Medium or MeshCompressionLevel.High))
            throw new ArgumentOutOfRangeException(nameof(settings), settings.MeshCompression,
                "Mesh Compression must be Off, Low, Medium, or High.");
        if (settings.IndexFormat is { } format
            && format is not (ModelImportIndexFormat.Auto or ModelImportIndexFormat.UInt16 or ModelImportIndexFormat.UInt32))
            throw new ArgumentOutOfRangeException(nameof(settings), format, "Index Format must be Auto, UInt16, or UInt32.");
    }

    private static ModelImportResult PostProcess(ModelImportResult result, ModelImporterSettings settings)
    {
#if !XENGINE_PLAYER_RUNTIME
        // Lightmap UV2 generation lives in the runtime import path so the built-in default models
        // (parsed via this importer at runtime) get it too, not just editor-imported models.
        if (settings.GenerateLightmapUVs)
            for (int i = 0; i < result.Meshes.Count; i++)
                LightmapUVGenerator.Generate(result.Meshes[i]);
#endif
        if (settings.MeshOptimization is { } options && options != ModelMeshOptimizationOptions.None)
            for (int i = 0; i < result.Meshes.Count; i++)
                ModelMeshOrderOptimizer.Optimize(result.Meshes[i], options);
        if (settings.MeshCompression != MeshCompressionLevel.Off)
            for (int i = 0; i < result.Meshes.Count; i++)
                result.Meshes[i].SetModelMeshCompression(settings.MeshCompression);
        return result;
    }
}

/// <summary>
/// Strategy for turning a model's texture references into <see cref="AssetRef{T}"/>s during import.
/// Invoked once per distinct texture the model references (the caller caches and reuses the result
/// across every material slot that references the same texture).
/// <para/>
/// The default (used when nothing else is supplied) decodes and GPU-uploads immediately - correct
/// for a direct runtime load with no separate asset-tracking step to hand off to. The editor supplies
/// its own implementation that never decodes another asset's pixel data itself: an externally
/// referenced texture is resolved purely by path, against the asset database's existing GUID for
/// that file, and an embedded texture is registered as a proper sub-asset for the asset database to
/// own and cache - so importing a model never grows or duplicates the pixel data of anything else.
/// </summary>
public interface IModelTextureResolver
{
    /// <summary>
    /// Resolve a texture referenced by a sibling file on disk. <paramref name="sourcePath"/> is
    /// always an already-resolved, existing, absolute path.
    /// </summary>
    /// <returns>An <see cref="AssetRef{T}"/> for the texture, or <see langword="default"/> if it
    /// can't/shouldn't be resolved - the caller falls back to the material slot's built-in default
    /// texture (Grid/Normal/Surface/Emission).</returns>
    AssetRef<Texture2D> ResolveExternal(string sourcePath);

    /// <summary>
    /// Resolve a texture embedded directly in the model file (GLB bufferView, FBX Video::Clip
    /// content, data: URI - no file of its own).
    /// </summary>
    /// <returns>An <see cref="AssetRef{T}"/> for the texture, or <see langword="default"/> if it
    /// can't/shouldn't be resolved.</returns>
    AssetRef<Texture2D> ResolveEmbedded(string? name, byte[] encodedBytes, string? mimeType);
}

/// <summary>
/// The <see cref="IModelTextureResolver"/> used when a model import doesn't supply its own -
/// i.e. every genuine direct runtime load, with no separate asset-tracking system to hand
/// resolution off to. Decodes and GPU-uploads immediately, matching how model-referenced textures
/// were always loaded before this resolver existed.
/// </summary>
public sealed class DefaultModelTextureResolver : IModelTextureResolver
{
    public static readonly DefaultModelTextureResolver Instance = new();

    public AssetRef<Texture2D> ResolveExternal(string sourcePath)
    {
        try
        {
            var tex = Texture2D.LoadFromFile(sourcePath, generateMipmaps: true);
            if (string.IsNullOrEmpty(tex.Name))
                tex.Name = Path.GetFileNameWithoutExtension(sourcePath);
            return new AssetRef<Texture2D>(tex);
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[Clay] Failed to load external texture '{sourcePath}': {ex.Message}");
            return default;
        }
    }

    public AssetRef<Texture2D> ResolveEmbedded(string? name, byte[] encodedBytes, string? mimeType)
    {
        try
        {
            using var ms = new MemoryStream(encodedBytes);
            var tex = Texture2D.LoadFromStream(ms, generateMipmaps: true);
            tex.Name = string.IsNullOrEmpty(name) ? "EmbeddedTexture" : name;
            return new AssetRef<Texture2D>(tex);
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[Clay] Failed to load embedded texture '{name ?? "(unnamed)"}': {ex.Message}");
            return default;
        }
    }
}
