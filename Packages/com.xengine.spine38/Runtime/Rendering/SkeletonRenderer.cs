using System;
using System.Collections.Generic;

using Spine;

using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Spine38;

/// <summary>Draws a posed Spine 3.8 skeleton as one or more <see cref="MeshRenderable"/>s.</summary>
[AddComponentMenu("Spine 3.8/Skeleton Renderer")]
public class SkeletonRenderer : MonoBehaviour
{
    public AssetRef<SkeletonDataAsset> SkeletonDataAsset;
    public Color Color = Color.White;
    public AssetRef<Material> Material;
    public int SortingLayer;
    public int SortingOrder;

    /// <summary>Named sorting layer convenience accessor backed by <see cref="SortingLayer"/>.</summary>
    public string SortingLayerName
    {
        get => Runtime.Rendering.SortingLayer.IDToName(SortingLayer);
        set => SortingLayer = Runtime.Rendering.SortingLayer.NameToID(value);
    }

    /// <summary>Controls how this skeleton interacts with active <see cref="SpriteMask"/> stencil regions.</summary>
    public SpriteMaskInteraction MaskInteraction = SpriteMaskInteraction.None;

    /// <summary>Per-blend-mode material configuration (Additive / Multiply / Screen).</summary>
    public BlendModeMaterials BlendModeMaterials = new();

    /// <summary>Premultiply vertex colors by alpha (default true for PMA Spine atlases; false for straight alpha).</summary>
    public bool PmaVertexColors = true;

    /// <summary>Writes slot dark tint colors into UV2 (RG) and UV3 (B) for <c>Spine/SkeletonTintBlack</c>.</summary>
    public bool TintBlack;

    /// <summary>Writes front-facing normals into the mesh for 3D-lit <c>Spine/SkeletonDiffuse</c>.</summary>
    public bool AddNormals;

    /// <summary>Local Z offset between consecutive slots to avoid Z-fighting in perspective cameras.</summary>
    public float ZSpacing;

    /// <summary>Flips the skeleton horizontally via <see cref="Skeleton.ScaleX"/>.</summary>
    public bool FlipX;

    /// <summary>Flips the skeleton vertically via <see cref="Skeleton.ScaleY"/>.</summary>
    public bool FlipY;

    public RenderingLayerMask RenderingLayers = RenderingLayerMask.Everything;

    [NonSerialized] protected Skeleton? _skeleton;
    [NonSerialized] private readonly SpineMeshGenerator _generator = new();
    [NonSerialized] private readonly List<Mesh> _meshes = [];
    [NonSerialized] private readonly List<PropertyState> _props = [];
    [NonSerialized] private readonly List<Material?> _batchMaterials = [];
    [NonSerialized] private PropertyState? _propertyBlock;
    [NonSerialized] private Dictionary<Slot, Material>? _customSlotMaterials;
    [NonSerialized] private Dictionary<Material, Material>? _customMaterialOverride;
    [NonSerialized] private Dictionary<int, Material>? _submeshMaterialOverrides;
    [NonSerialized] private SkeletonDataAsset? _loadedAsset;
    [NonSerialized] private Guid _materialPreloadAttempt;
    [NonSerialized] private bool _meshBuiltThisFrame;
    [NonSerialized] private Float3 _hdrColorScale = Float3.One;

    /// <summary>Per-slot material overrides (forces batch split for the overridden slot).</summary>
    public Dictionary<Slot, Material> CustomSlotMaterials => _customSlotMaterials ??= [];

    /// <summary>Replaces any resolved material key with an override material value.</summary>
    public Dictionary<Material, Material> CustomMaterialOverride => _customMaterialOverride ??= [];

    /// <summary>Invoked immediately after <see cref="RebuildMesh"/> updates the GPU batches.</summary>
    public event Action<SkeletonRenderer>? OnMeshAndMaterialsUpdated;

    public Skeleton? Skeleton
    {
        get
        {
            EnsureSkeleton();
            return _skeleton;
        }
    }

    public int MeshBatchCount => _generator.BatchCount;

    public Mesh? GetBatchMesh(int index)
        => index >= 0 && index < _meshes.Count ? _meshes[index] : null;

    public Material? GetBatchMaterial(int index)
        => index >= 0 && index < _batchMaterials.Count ? _batchMaterials[index] : null;

    public Texture2D? GetBatchTexture(int index)
        => index >= 0 && index < _generator.BatchCount ? _generator.GetBatch(index).Texture : null;

    /// <summary>Assigns a per-renderer <see cref="MaterialPropertyBlock"/> snapshot (e.g. hit flash / color override).</summary>
    public void SetPropertyBlock(MaterialPropertyBlock? properties)
    {
        _propertyBlock = properties == null || properties.IsEmpty
            ? null
            : new PropertyState(properties.State);
    }

    /// <summary>Copies the current per-renderer property block into <paramref name="properties"/>.</summary>
    public void GetPropertyBlock(MaterialPropertyBlock properties)
    {
        ArgumentNullException.ThrowIfNull(properties);
        properties.Clear();
        if (_propertyBlock != null && !_propertyBlock.IsEmpty)
            properties.State.ApplyOverride(_propertyBlock);
    }

    public bool HasPropertyBlock() => _propertyBlock != null && !_propertyBlock.IsEmpty;

    internal void SetSubmeshMaterialOverride(int submeshIndex, Material? material)
    {
        if (material == null)
        {
            _submeshMaterialOverrides?.Remove(submeshIndex);
            return;
        }
        _submeshMaterialOverrides ??= [];
        _submeshMaterialOverrides[submeshIndex] = material;
    }

    public virtual void InvalidateSkeleton()
    {
        _skeleton = null;
        _loadedAsset = null;
        _meshBuiltThisFrame = false;
    }

    public void SetSkeleton(Skeleton skeleton)
    {
        _skeleton = skeleton;
        _loadedAsset = null;
        _meshBuiltThisFrame = false;
    }

    public override void LateUpdate()
    {
        RebuildMesh();
    }

    /// <summary>
    /// Rebuilds CPU batches from the current posed <see cref="Skeleton"/> and uploads them in-place to
    /// GPU buffers. Called once per frame in <see cref="LateUpdate"/> (multi-camera renders reuse the
    /// built meshes without redundant CPU rebuilds).
    /// </summary>
    public void RebuildMesh()
    {
        EnsureSkeleton();
        if (_skeleton == null)
            return;

        ApplyFlipToSkeleton(_skeleton);
        _skeleton.UpdateWorldTransform();

        var settings = new SpineMeshGeneratorSettings
        {
            PmaVertexColors = PmaVertexColors,
            TintBlack = TintBlack,
            AddNormals = AddNormals,
            ZSpacing = ZSpacing,
        };
        _hdrColorScale = ComputeHdrColorScale(Color, _skeleton.R, _skeleton.G, _skeleton.B);
        Color effectiveTint = new Color(
            Color.R / _hdrColorScale.X,
            Color.G / _hdrColorScale.Y,
            Color.B / _hdrColorScale.Z,
            Color.A);
        _generator.Build(_skeleton, effectiveTint, in settings, _customSlotMaterials);

        int batchCount = _generator.BatchCount;
        EnsureMeshSlots(batchCount);
        _batchMaterials.Clear();

        for (int i = 0; i < batchCount; i++)
        {
            SpineMeshBatch batch = _generator.GetBatch(i);
            Material? mat = ResolveBatchMaterial(i, in batch);
            _batchMaterials.Add(mat);

            Mesh mesh = _meshes[i];
            mesh.AssignStreams(
                batch.Vertices,
                batch.UVs,
                batch.UV2s,
                batch.UV3s,
                batch.Normals,
                batch.Colors,
                batch.Indices);
            mesh.RecalculateBounds();
            if (Graphics.Device != null)
                mesh.Upload();
        }

        _meshBuiltThisFrame = true;
        OnMeshAndMaterialsUpdated?.Invoke(this);
    }

    public override void OnRenderCollect(Camera camera, List<IRenderable> renderables, List<IRenderableLight> lights)
    {
        if (!_meshBuiltThisFrame || !Application.IsPlaying)
            RebuildMesh();
        _meshBuiltThisFrame = false;

        int batchCount = _generator.BatchCount;
        if (batchCount == 0)
            return;

        RenderableSortKey sortKey = SpriteSorting.ResolveSortKey(this, SortingLayer, SortingOrder);
        Float4x4 world = Transform.LocalToWorldMatrix;

        for (int i = 0; i < batchCount; i++)
        {
            SpineMeshBatch batch = _generator.GetBatch(i);
            Material? mat = i < _batchMaterials.Count ? _batchMaterials[i] : ResolveBatchMaterial(i, in batch);
            if (mat == null)
                continue;

            Mesh mesh = _meshes[i];
            mesh.Upload();

            PropertyState props = _props[i];
            props.Clear();
            Texture2D? tex = batch.Texture ?? Texture2D.LoadDefault(DefaultTexture.White);
            props.SetTexture("_MainTex", tex);
            if (_hdrColorScale.X > 1f || _hdrColorScale.Y > 1f || _hdrColorScale.Z > 1f)
            {
                Color baseColor = mat._properties.GetColor("_MainColor");
                props.SetColor("_MainColor", new Color(
                    baseColor.R * _hdrColorScale.X,
                    baseColor.G * _hdrColorScale.Y,
                    baseColor.B * _hdrColorScale.Z,
                    baseColor.A));
            }
            if (_propertyBlock != null && !_propertyBlock.IsEmpty)
                props.ApplyOverride(_propertyBlock);

            var renderable = new MeshRenderable(
                mesh,
                mat,
                world,
                GameObject.LayerIndex,
                props,
                renderingLayerMask: RenderingLayers.Mask,
                sortKey: sortKey,
                maskInteraction: MaskInteraction);
            renderable.SetOwner(GameObject);
            renderables.Add(renderable);
        }
    }

    public override void DrawGizmosSelected()
    {
        if (_skeleton == null || Transform == null)
            return;

        Float4x4 world = Transform.LocalToWorldMatrix;
        Debug.PushMatrix(world);
        if (_generator.HasBounds)
        {
            Float3 center = (_generator.BoundsMin + _generator.BoundsMax) * 0.5f;
            Float3 halfExtents = (_generator.BoundsMax - _generator.BoundsMin) * 0.5f;
            halfExtents.Z = MathF.Max(halfExtents.Z, 0.01f);
            Debug.DrawWireCube(center, halfExtents, new Color(0.95f, 0.7f, 0.15f, 0.8f));
        }

        ExposedList<Bone> bones = _skeleton.Bones;
        for (int i = 0; i < bones.Count; i++)
        {
            Bone bone = bones.Items[i];
            if (!bone.Active || bone.Parent == null)
                continue;
            Debug.DrawLine(
                new Float3(bone.Parent.WorldX, bone.Parent.WorldY, 0f),
                new Float3(bone.WorldX, bone.WorldY, 0f),
                new Color(0.25f, 0.9f, 1f, 0.9f));
        }
        Debug.PopMatrix();
    }

    public override void OnDispose()
    {
        for (int i = 0; i < _meshes.Count; i++)
            _meshes[i].Dispose();
        _meshes.Clear();
        _props.Clear();
        _batchMaterials.Clear();
        _skeleton = null;
        _meshBuiltThisFrame = false;
        _hdrColorScale = Float3.One;
    }

    /// <summary>
    /// Extracts the per-channel HDR multiplier (> 1.0) from <paramref name="tint"/> and skeleton RGB
    /// so values above 1.0 are carried via shader <c>_MainColor</c> instead of clamping in byte vertex colors.
    /// </summary>
    internal static Float3 ComputeHdrColorScale(Color tint, float skelR, float skelG, float skelB)
    {
        float r = MathF.Max(tint.R, 0f) * MathF.Max(skelR, 0f);
        float g = MathF.Max(tint.G, 0f) * MathF.Max(skelG, 0f);
        float b = MathF.Max(tint.B, 0f) * MathF.Max(skelB, 0f);
        return new Float3(
            r > 1f ? r : 1f,
            g > 1f ? g : 1f,
            b > 1f ? b : 1f);
    }

    protected void EnsureSkeleton()
    {
        PreloadExplicitMaterial();
        SkeletonDataAsset? asset = SkeletonDataAsset.ResWeak
            ?? AssetDatabase.Get(SkeletonDataAsset.AssetID) as SkeletonDataAsset;
        if (asset == null)
            return;

        if (_skeleton != null && ReferenceEquals(_loadedAsset, asset))
            return;

        _skeleton = new Skeleton(asset.GetSkeletonData());
        _skeleton.SetToSetupPose();
        ApplyFlipToSkeleton(_skeleton);
        _skeleton.UpdateWorldTransform();
        _loadedAsset = asset;
        _meshBuiltThisFrame = false;
    }

    protected void ApplyFlipToSkeleton(Skeleton skeleton)
    {
        float absX = MathF.Abs(skeleton.ScaleX);
        float absY = MathF.Abs(skeleton.ScaleY);
        if (absX < 1e-6f) absX = 1f;
        if (absY < 1e-6f) absY = 1f;
        skeleton.ScaleX = FlipX ? -absX : absX;
        skeleton.ScaleY = FlipY ? -absY : absY;
    }

    private void PreloadExplicitMaterial()
    {
        if (Application.IsPlaying && AssetLoadingConfig.AsyncEnabled)
        {
            Material.Res?.PrepareRenderAssets();
            return;
        }
        Guid id = Material.AssetID;
        if (id == Guid.Empty)
        {
            _materialPreloadAttempt = Guid.Empty;
            return;
        }
        Material? loaded = Material.ResWeak;
        if (loaded == null && id != _materialPreloadAttempt)
        {
            _materialPreloadAttempt = id;
            loaded = AssetDatabase.Get(id) as Material;
            if (loaded != null)
                Material = new AssetRef<Material>(loaded);
        }
        if (loaded != null && loaded.ShaderRef.AssetID != Guid.Empty && loaded.ShaderRef.ResWeak == null)
        {
            AssetRef<Shader> shaderRef = loaded.ShaderRef;
            shaderRef.EnsureLoaded();
            _ = loaded.Shader;
        }
    }

    private void EnsureMeshSlots(int count)
    {
        while (_meshes.Count < count)
        {
            _meshes.Add(new Mesh());
            _props.Add(new PropertyState());
        }
    }

    private Material? ResolveBatchMaterial(int submeshIndex, in SpineMeshBatch batch)
    {
        Material? resolved;
        if (_submeshMaterialOverrides != null && _submeshMaterialOverrides.TryGetValue(submeshIndex, out Material? subMat))
            resolved = subMat;
        else if (batch.CustomMaterial != null)
            resolved = batch.CustomMaterial;
        else
            resolved = ResolveMaterial(batch.BlendMode);

        if (resolved != null && _customMaterialOverride != null
            && _customMaterialOverride.TryGetValue(resolved, out Material? replaced))
        {
            resolved = replaced;
        }

        return resolved;
    }

    private Material? ResolveMaterial(BlendMode blend)
    {
        Material? explicitMaterial = Material.Res;
        if (explicitMaterial != null)
        {
            if (blend != BlendMode.Normal && BlendModeMaterials != null)
            {
                Material? blendMat = BlendModeMaterials.ResolveForBlendMode(blend);
                if (blendMat != null)
                    return blendMat;
            }
            return explicitMaterial;
        }
        if (Material.AssetID != Guid.Empty)
            return null;

        if (blend != BlendMode.Normal && BlendModeMaterials != null)
        {
            Material? blendMat = BlendModeMaterials.ResolveForBlendMode(blend);
            if (blendMat != null)
                return blendMat;
        }

        if (TintBlack)
            return SpineShaderLibrary.ResolveTintBlackMaterial();
        if (AddNormals)
            return SpineShaderLibrary.ResolveDiffuseMaterial();
        if (!PmaVertexColors)
            return SpineShaderLibrary.ResolveStraightAlphaMaterial();

        return StandardRenderPipeline.ActiveRendererKind == RendererKind.Renderer2D
            ? SpineShaderLibrary.ResolveLitMaterial()
            : SpineShaderLibrary.ResolveSkeletonMaterial();
    }
}
