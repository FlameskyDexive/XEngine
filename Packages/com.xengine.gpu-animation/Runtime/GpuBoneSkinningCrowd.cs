using System;
using System.Collections.Generic;

using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.GpuAnimation;

/// <summary>One GPU-bone-skinned crowd unit with optional clip crossfade and hit-flash.</summary>
public struct GpuBoneSkinningInstance
{
    public Float3 Position;
    public Quaternion Rotation;
    public Float3 Scale;
    /// <summary>Primary clip index into <see cref="BakedGpuBoneSkinning.Clips"/>.</summary>
    public int Clip;
    /// <summary>Normalized phase offset in [0,1).</summary>
    public float Phase;
    /// <summary>Playback speed multiplier (0 freezes frame at <see cref="Phase"/> for HitStop).</summary>
    public float Speed;
    /// <summary>Previous clip index when crossfading (&lt;0 disables crossfade).</summary>
    public int PrevClip;
    /// <summary>Crossfade blend weight of <see cref="PrevClip"/> in [0,1) (0 = 100% current clip).</summary>
    public float BlendWeight;
    /// <summary>RGB albedo tint; Alpha &gt; 1.0 encodes additive hit-flash intensity (<c>alpha - 1.0</c>).</summary>
    public Float4 Tint;

    public static GpuBoneSkinningInstance Place(Float3 position, float phase = 0f, float speed = 1f, int clip = 0, float headingDegrees = 0f)
        => new()
        {
            Position = position,
            Rotation = Quaternion.FromEuler(0f, headingDegrees, 0f),
            Scale = new Float3(1f, 1f, 1f),
            Clip = clip,
            Phase = phase,
            Speed = speed,
            PrevClip = -1,
            BlendWeight = 0f,
            Tint = new Float4(1f, 1f, 1f, 1f),
        };
}

/// <summary>
/// GPU-instanced bone-matrix crowd renderer. Draws hundreds of skeletal enemies in 1 instanced
/// draw batch per material/variant, with real PBR lighting, shadows, HeightFog, per-instance clip
/// crossfade, HitStop freeze (<c>Speed = 0</c>), hit-flash, and CPU weapon socket sampling.
/// </summary>
[AddComponentMenu("Rendering/GPU Bone Skinning Crowd")]
[ComponentIcon("\uf0c0")]
public class GpuBoneSkinningCrowd : MonoBehaviour
{
    public AssetRef<BakedGpuBoneSkinning> BakedAsset = default;
    public AssetRef<Mesh> CrowdMesh = default;
    public AssetRef<Material> MaterialAsset = default;
    [NonSerialized] public Material? MaterialOverride;

    public List<GpuBoneSkinningInstance> Instances = new();

    [NonSerialized] private Material? _material;
    [NonSerialized] private PropertyState? _properties;
    [NonSerialized] private Texture2D? _clipTable;
    [NonSerialized] private Texture2D? _whiteTexture;
    [NonSerialized] private int _clipTableCount = -1;
    [NonSerialized] private Float4x4[] _transforms = Array.Empty<Float4x4>();
    [NonSerialized] private Float4[] _colors = Array.Empty<Float4>();
    [NonSerialized] private Float4[] _custom = Array.Empty<Float4>();
    [NonSerialized] private AABB _bounds;
    [NonSerialized] private bool _dirty = true;
    [NonSerialized] private BakedGpuBoneSkinning? _texturesBound;

    public void MarkInstancesDirty() => _dirty = true;

    public bool TrySampleInstanceBoneWorldMatrix(int instanceIndex, int boneIndex, float currentTime, out Float4x4 worldMatrix)
    {
        worldMatrix = Float4x4.Identity;
        BakedGpuBoneSkinning? asset = BakedAsset.Res;
        if (asset == null || instanceIndex < 0 || instanceIndex >= Instances.Count)
            return false;

        GpuBoneSkinningInstance inst = Instances[instanceIndex];
        if (inst.Clip < 0 || inst.Clip >= asset.Clips.Count)
            return false;

        GpuAnimationClipInfo clip = asset.Clips[inst.Clip];
        float len = MathF.Max(clip.AnimLength, 0.0001f);
        float speed = MathF.Max(inst.Speed, 0f);
        float normTime = (speed > 0f ? (currentTime / len * speed) : 0f) + inst.Phase;
        Float4x4 boneLocal = asset.SampleBoneMatrix(inst.Clip, normTime, boneIndex);
        Float4x4 instWorld = Float4x4.CreateTRS(inst.Position, inst.Rotation, inst.Scale);
        worldMatrix = instWorld * boneLocal;
        return true;
    }

    public override void OnRenderCollect(Camera camera, List<IRenderable> renderables, List<IRenderableLight> lights)
    {
        BakedGpuBoneSkinning? asset = BakedAsset.Res;
        Mesh? mesh = CrowdMesh.Res;
        if (asset == null || mesh == null || Instances.Count == 0) return;

        EnsureResources(asset);
        if (_dirty) RebuildInstances(asset);

        Material? drawMaterial = MaterialOverride ?? MaterialAsset.Res ?? _material;
        if (drawMaterial == null) return;

        InstancedMeshRenderable.CreateBatched(
            renderables, mesh, drawMaterial, _transforms,
            _bounds.Center,
            _colors, _custom,
            properties: _properties,
            bounds: _bounds);
    }

    private void EnsureResources(BakedGpuBoneSkinning asset)
    {
        _properties ??= new PropertyState();

        Material? target = MaterialOverride ?? MaterialAsset.Res;
        if (_material == null && target == null)
            _material = new Material(GpuAnimationShaderLibrary.LoadBoneSkinningLitShader());
        target ??= _material;

        if (_texturesBound != asset)
        {
            Texture2D? boneTex = asset.GetBoneMatrixTexture();
            if (boneTex != null) _properties.SetTexture("_BoneTex", boneTex);
            _texturesBound = asset;
        }

        if (_clipTable == null || _clipTableCount != asset.Clips.Count)
        {
            _clipTable?.Dispose();
            var data = new Float4[Math.Max(1, asset.Clips.Count)];
            for (int i = 0; i < asset.Clips.Count; i++)
                data[i] = new Float4(asset.Clips[i].FrameStart, asset.Clips[i].FrameCount, asset.Clips[i].AnimLength, 0f);
            _clipTable = new Texture2D(1, (uint)data.Length, false, TextureImageFormat.Float4);
            _clipTable.SetTextureFilters(TextureMin.Nearest, TextureMag.Nearest);
            Graphics.SetWrapS(_clipTable.Handle, TextureWrap.ClampToEdge);
            Graphics.SetWrapT(_clipTable.Handle, TextureWrap.ClampToEdge);
            unsafe { fixed (Float4* ptr = data) _clipTable.SetDataPtr(ptr, 0, 0, 1, (uint)data.Length); }
            _clipTableCount = asset.Clips.Count;
        }
        _properties.SetTexture("_ClipTex", _clipTable);

        bool hasAuthoredMainTex = target != null
            && target._properties._textures.TryGetValue("_MainTex", out AssetRef<Texture2D> mainTexRef)
            && mainTexRef.Res != null;
        if (!hasAuthoredMainTex)
        {
            if (_whiteTexture == null)
            {
                _whiteTexture = new Texture2D(1, 1, false, TextureImageFormat.Color4b);
                _whiteTexture.SetTextureFilters(TextureMin.Nearest, TextureMag.Nearest);
                Graphics.SetWrapS(_whiteTexture.Handle, TextureWrap.ClampToEdge);
                Graphics.SetWrapT(_whiteTexture.Handle, TextureWrap.ClampToEdge);
                var white = new byte[] { 255, 255, 255, 255 };
                unsafe { fixed (byte* ptr = white) _whiteTexture.SetDataPtr(ptr, 0, 0, 1, 1); }
            }
            _properties.SetTexture("_MainTex", _whiteTexture);
        }
        else
        {
            _properties._textures.Remove("_MainTex");
        }
    }

    private void RebuildInstances(BakedGpuBoneSkinning asset)
    {
        (_transforms, _colors, _custom, _bounds) = BuildInstancePayloads(asset, Instances);
        _dirty = false;
    }

    public static float EncodeCrossfade(int prevClip, float blendWeight)
    {
        if (prevClip < 0 || blendWeight <= 0.001f)
            return 0f;
        return (prevClip + 1) + Math.Clamp(blendWeight, 0.001f, 0.999f);
    }

    internal static (Float4x4[] Transforms, Float4[] Colors, Float4[] Custom, AABB Bounds) BuildInstancePayloads(
        BakedGpuBoneSkinning asset, List<GpuBoneSkinningInstance> instances)
    {
        int count = instances.Count;
        var transforms = new Float4x4[count];
        var colors = new Float4[count];
        var custom = new Float4[count];

        asset.GetUnionBounds(out Float3 min, out Float3 max);
        AABB localBounds = new(min, max);

        Float3 worldMin = new(float.MaxValue);
        Float3 worldMax = new(float.MinValue);
        for (int i = 0; i < count; i++)
        {
            GpuBoneSkinningInstance inst = instances[i];
            Float4x4 trs = Float4x4.CreateTRS(inst.Position, inst.Rotation, inst.Scale);
            transforms[i] = trs;
            colors[i] = inst.Tint;
            custom[i] = new Float4(inst.Clip, inst.Phase, inst.Speed, EncodeCrossfade(inst.PrevClip, inst.BlendWeight));

            AABB instanceBounds = localBounds.TransformBy(trs);
            worldMin = new Float3(
                Maths.Min(worldMin.X, instanceBounds.Min.X),
                Maths.Min(worldMin.Y, instanceBounds.Min.Y),
                Maths.Min(worldMin.Z, instanceBounds.Min.Z));
            worldMax = new Float3(
                Maths.Max(worldMax.X, instanceBounds.Max.X),
                Maths.Max(worldMax.Y, instanceBounds.Max.Y),
                Maths.Max(worldMax.Z, instanceBounds.Max.Z));
        }
        return (transforms, colors, custom, new AABB(worldMin, worldMax));
    }

    public void ReleaseGpuResources()
    {
        _texturesBound = null;
        _material?.Dispose();
        _material = null;
        _properties = null;
        _clipTable?.Dispose();
        _clipTable = null;
        _clipTableCount = -1;
        _whiteTexture?.Dispose();
        _whiteTexture = null;
        _dirty = true;
    }

    public override void OnDisable() => ReleaseGpuResources();
}
