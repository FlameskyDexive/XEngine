using System;
using System.Collections.Generic;

using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.GpuAnimation;

/// <summary>
/// Baked bone-matrix texture asset for GPU-skinned crowds (aligned with jws2's
/// <c>S_Standard_GPUSkinningInclude.cginc</c>). Stores 3 RGBA float/half texels per bone per frame
/// (the top 3 rows of each <c>boneLocalToRoot * bindPose</c> affine skinning matrix) plus optional
/// character-space bone transforms (<see cref="SocketMatrices"/>) for CPU weapon/VFX socket queries
/// via <see cref="SampleBoneMatrix"/>.
/// </summary>
public sealed class BakedGpuBoneSkinning : EngineObject, ISerializable
{
    public BakedGpuBoneSkinning() : base("BakedGpuBoneSkinning") { }

    public BakedGpuBoneSkinning(string? name) : base(name ?? "BakedGpuBoneSkinning") { }

    /// <summary>Texture columns: next power of two >= <see cref="BoneCount"/> * 3.</summary>
    public int TextureWidth { get { EnsureNotDisposed(); return _textureWidth; } set { EnsureNotDisposed(); _textureWidth = value; MarkTextureDirty(); } }

    /// <summary>Texture rows: total sampled frames across all clips.</summary>
    public int TextureHeight { get { EnsureNotDisposed(); return _textureHeight; } set { EnsureNotDisposed(); _textureHeight = value; MarkTextureDirty(); } }

    public int BoneCount { get { EnsureNotDisposed(); return _boneCount; } set { EnsureNotDisposed(); _boneCount = value; MarkTextureDirty(); } }

    public GpuAnimationPrecision Precision { get { EnsureNotDisposed(); return _precision; } set { EnsureNotDisposed(); _precision = value; MarkTextureDirty(); } }

    /// <summary>Bone names indexed identically to <c>SkinnedMeshRenderer.Bones</c> for socket lookup.</summary>
    public string[] BoneNames { get { EnsureNotDisposed(); return _boneNames; } set { EnsureNotDisposed(); _boneNames = value ?? Array.Empty<string>(); } }

    /// <summary>
    /// Row-major RGBA float texels: <c>(row * TextureWidth + boneIndex * 3 + rowOfMatrix) * 4</c>.
    /// Each bone occupies 3 texels: row0 = (c0.x, c1.x, c2.x, c3.x), row1 = (c0.y, ...), row2 = (c0.z, ...).
    /// </summary>
    public float[] BoneMatrices { get { EnsureNotDisposed(); return _boneMatrices; } set { EnsureNotDisposed(); _boneMatrices = value ?? Array.Empty<float>(); MarkTextureDirty(); } }

    /// <summary>
    /// Compact character-root-space bone matrices (without bind-pose inverse) for weapon/VFX sockets:
    /// <c>((row * BoneCount + boneIndex) * 12)</c> storing rows 0, 1, 2 (4 floats each).
    /// </summary>
    public float[] SocketMatrices { get { EnsureNotDisposed(); return _socketMatrices; } set { EnsureNotDisposed(); _socketMatrices = value ?? Array.Empty<float>(); } }

    public List<GpuAnimationClipInfo> Clips { get { EnsureNotDisposed(); return _clips; } set { EnsureNotDisposed(); _clips = value ?? new List<GpuAnimationClipInfo>(); } }

    public float[] FrameBoundsMin { get { EnsureNotDisposed(); return _frameBoundsMin; } set { EnsureNotDisposed(); _frameBoundsMin = value ?? Array.Empty<float>(); _unionMin = null; } }

    public float[] FrameBoundsMax { get { EnsureNotDisposed(); return _frameBoundsMax; } set { EnsureNotDisposed(); _frameBoundsMax = value ?? Array.Empty<float>(); _unionMax = null; } }

    public int BoneTexelFloatOffset(int rowIndex, int boneIndex, int matrixRow)
        => (rowIndex * _textureWidth + boneIndex * 3 + matrixRow) * 4;

    public int FindBoneIndex(string boneName)
    {
        EnsureNotDisposed();
        if (string.IsNullOrEmpty(boneName))
            return -1;
        for (int i = 0; i < _boneNames.Length; i++)
        {
            if (string.Equals(_boneNames[i], boneName, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    public int FindClipIndex(string clipName)
    {
        EnsureNotDisposed();
        if (string.IsNullOrEmpty(clipName))
            return -1;
        for (int i = 0; i < _clips.Count; i++)
        {
            if (string.Equals(_clips[i].Name, clipName, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    /// <summary>
    /// Evaluates the interpolated character-root-space bone matrix for <paramref name="boneIndex"/>
    /// at <paramref name="normalizedTime"/> in [0,1) of <paramref name="clipIndex"/> (weapon/VFX sockets).
    /// </summary>
    public Float4x4 SampleBoneMatrix(int clipIndex, float normalizedTime, int boneIndex)
    {
        EnsureNotDisposed();
        if (clipIndex < 0 || clipIndex >= _clips.Count || boneIndex < 0 || boneIndex >= _boneCount)
            return Float4x4.Identity;

        GpuAnimationClipInfo clip = _clips[clipIndex];
        int count = Math.Max(clip.FrameCount, 1);
        float wrapped = normalizedTime - MathF.Floor(normalizedTime);
        float f = wrapped * count;
        int i0 = Math.Clamp((int)f, 0, count - 1);
        float blend = f - i0;
        int i1 = i0 + 1;
        if (i1 >= count) i1 = 0;

        int row0 = clip.FrameStart + i0;
        int row1 = clip.FrameStart + i1;

        if (_socketMatrices.Length >= _textureHeight * _boneCount * 12)
        {
            int o0 = (row0 * _boneCount + boneIndex) * 12;
            int o1 = (row1 * _boneCount + boneIndex) * 12;
            return LerpAffineRows(_socketMatrices, o0, o1, blend);
        }

        int b0 = BoneTexelFloatOffset(row0, boneIndex, 0);
        int b1 = BoneTexelFloatOffset(row1, boneIndex, 0);
        if (b0 + 11 < _boneMatrices.Length && b1 + 11 < _boneMatrices.Length)
            return LerpAffineRows(_boneMatrices, b0, b1, blend);

        return Float4x4.Identity;
    }

    public void GetUnionBounds(out Float3 min, out Float3 max)
    {
        EnsureNotDisposed();
        if (_unionMin == null || _unionMax == null)
        {
            float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
            float maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;
            int rows = Math.Min(_frameBoundsMin.Length / 3, _frameBoundsMax.Length / 3);
            for (int r = 0; r < rows; r++)
            {
                minX = Math.Min(minX, _frameBoundsMin[r * 3]);
                minY = Math.Min(minY, _frameBoundsMin[r * 3 + 1]);
                minZ = Math.Min(minZ, _frameBoundsMin[r * 3 + 2]);
                maxX = Math.Max(maxX, _frameBoundsMax[r * 3]);
                maxY = Math.Max(maxY, _frameBoundsMax[r * 3 + 1]);
                maxZ = Math.Max(maxZ, _frameBoundsMax[r * 3 + 2]);
            }
            if (rows == 0) { minX = minY = minZ = 0f; maxX = maxY = maxZ = 0f; }
            _unionMin = new Float3(minX, minY, minZ);
            _unionMax = new Float3(maxX, maxY, maxZ);
        }
        min = _unionMin.Value;
        max = _unionMax.Value;
    }

    public Texture2D? GetBoneMatrixTexture()
    {
        EnsureNotDisposed();
        if (_textureDirty || _boneTexture == null)
        {
            _boneTexture?.Dispose();
            _boneTexture = CreateTexture(_boneMatrices);
            _textureDirty = false;
        }
        return _boneTexture;
    }

    private Texture2D CreateTexture(float[] texels)
    {
        if (_precision == GpuAnimationPrecision.Half16)
        {
            var halves = new Half4[texels.Length / 4];
            for (int i = 0; i < halves.Length; i++)
                halves[i] = new Half4(new Float4(texels[i * 4], texels[i * 4 + 1], texels[i * 4 + 2], texels[i * 4 + 3]));
            var halfTexture = new Texture2D((uint)Math.Max(1, _textureWidth), (uint)Math.Max(1, _textureHeight), false, TextureImageFormat.Short4);
            halfTexture.SetTextureFilters(TextureMin.Nearest, TextureMag.Nearest);
            Graphics.SetWrapS(halfTexture.Handle, TextureWrap.ClampToEdge);
            Graphics.SetWrapT(halfTexture.Handle, TextureWrap.ClampToEdge);
            unsafe { fixed (Half4* ptr = halves) halfTexture.SetDataPtr(ptr, 0, 0, (uint)_textureWidth, (uint)_textureHeight); }
            return halfTexture;
        }

        var texture = new Texture2D((uint)Math.Max(1, _textureWidth), (uint)Math.Max(1, _textureHeight), false, TextureImageFormat.Float4);
        texture.SetTextureFilters(TextureMin.Nearest, TextureMag.Nearest);
        Graphics.SetWrapS(texture.Handle, TextureWrap.ClampToEdge);
        Graphics.SetWrapT(texture.Handle, TextureWrap.ClampToEdge);
        unsafe { fixed (float* ptr = texels) texture.SetDataPtr(ptr, 0, 0, (uint)_textureWidth, (uint)_textureHeight); }
        return texture;
    }

    private static Float4x4 LerpAffineRows(float[] data, int o0, int o1, float t)
    {
        float r00 = Maths.Lerp(data[o0 + 0], data[o1 + 0], t);
        float r01 = Maths.Lerp(data[o0 + 1], data[o1 + 1], t);
        float r02 = Maths.Lerp(data[o0 + 2], data[o1 + 2], t);
        float r03 = Maths.Lerp(data[o0 + 3], data[o1 + 3], t);
        float r10 = Maths.Lerp(data[o0 + 4], data[o1 + 4], t);
        float r11 = Maths.Lerp(data[o0 + 5], data[o1 + 5], t);
        float r12 = Maths.Lerp(data[o0 + 6], data[o1 + 6], t);
        float r13 = Maths.Lerp(data[o0 + 7], data[o1 + 7], t);
        float r20 = Maths.Lerp(data[o0 + 8], data[o1 + 8], t);
        float r21 = Maths.Lerp(data[o0 + 9], data[o1 + 9], t);
        float r22 = Maths.Lerp(data[o0 + 10], data[o1 + 10], t);
        float r23 = Maths.Lerp(data[o0 + 11], data[o1 + 11], t);

        return new Float4x4(
            new Float4(r00, r10, r20, 0f),
            new Float4(r01, r11, r21, 0f),
            new Float4(r02, r12, r22, 0f),
            new Float4(r03, r13, r23, 1f));
    }

    private void MarkTextureDirty() => _textureDirty = true;

    public override void OnDispose()
    {
        _boneTexture?.Dispose();
        _boneTexture = null;
    }

    private int _textureWidth;
    private int _textureHeight;
    private int _boneCount;
    private GpuAnimationPrecision _precision;
    private string[] _boneNames = Array.Empty<string>();
    private float[] _boneMatrices = Array.Empty<float>();
    private float[] _socketMatrices = Array.Empty<float>();
    private List<GpuAnimationClipInfo> _clips = new();
    private float[] _frameBoundsMin = Array.Empty<float>();
    private float[] _frameBoundsMax = Array.Empty<float>();
    private Float3? _unionMin;
    private Float3? _unionMax;

    [NonSerialized] private Texture2D? _boneTexture;
    [NonSerialized] private bool _textureDirty = true;

    public void Serialize(ref EchoObject value, SerializationContext ctx)
    {
        value.Add("Name", new EchoObject(Name));
        value.Add("TextureWidth", new EchoObject(_textureWidth));
        value.Add("TextureHeight", new EchoObject(_textureHeight));
        value.Add("BoneCount", new EchoObject(_boneCount));
        value.Add("Precision", new EchoObject((int)_precision));

        var names = EchoObject.NewList();
        for (int i = 0; i < _boneNames.Length; i++)
            names.ListAdd(new EchoObject(_boneNames[i] ?? string.Empty));
        value.Add("BoneNames", names);

        SerializeFloatArray(value, "BoneMatrices", _boneMatrices);
        SerializeFloatArray(value, "SocketMatrices", _socketMatrices);
        SerializeFloatArray(value, "FrameBoundsMin", _frameBoundsMin);
        SerializeFloatArray(value, "FrameBoundsMax", _frameBoundsMax);

        var clipList = EchoObject.NewList();
        for (int i = 0; i < _clips.Count; i++)
        {
            var c = EchoObject.NewCompound();
            c.Add("Name", new EchoObject(_clips[i].Name));
            c.Add("FrameStart", new EchoObject(_clips[i].FrameStart));
            c.Add("FrameCount", new EchoObject(_clips[i].FrameCount));
            c.Add("AnimLength", new EchoObject(_clips[i].AnimLength));
            c.Add("Fps", new EchoObject(_clips[i].Fps));
            clipList.ListAdd(c);
        }
        value.Add("Clips", clipList);
    }

    public void Deserialize(EchoObject value, SerializationContext ctx)
    {
        Name = value.Get("Name")?.StringValue ?? "BakedGpuBoneSkinning";
        _textureWidth = value.Get("TextureWidth")?.IntValue ?? 0;
        _textureHeight = value.Get("TextureHeight")?.IntValue ?? 0;
        _boneCount = value.Get("BoneCount")?.IntValue ?? 0;
        _precision = (GpuAnimationPrecision)(value.Get("Precision")?.IntValue ?? 0);

        var namesNode = value.Get("BoneNames");
        if (namesNode != null && namesNode.List.Count > 0)
        {
            _boneNames = new string[namesNode.List.Count];
            for (int i = 0; i < namesNode.List.Count; i++)
                _boneNames[i] = namesNode.List[i].StringValue ?? string.Empty;
        }
        else
        {
            _boneNames = Array.Empty<string>();
        }

        _boneMatrices = DeserializeFloatArray(value, "BoneMatrices") ?? Array.Empty<float>();
        _socketMatrices = DeserializeFloatArray(value, "SocketMatrices") ?? Array.Empty<float>();
        _frameBoundsMin = DeserializeFloatArray(value, "FrameBoundsMin") ?? Array.Empty<float>();
        _frameBoundsMax = DeserializeFloatArray(value, "FrameBoundsMax") ?? Array.Empty<float>();

        _clips = new List<GpuAnimationClipInfo>();
        var clipList = value.Get("Clips");
        if (clipList != null)
        {
            for (int i = 0; i < clipList.List.Count; i++)
            {
                var c = clipList.List[i];
                _clips.Add(new GpuAnimationClipInfo
                {
                    Name = c.Get("Name")?.StringValue ?? "",
                    FrameStart = c.Get("FrameStart")?.IntValue ?? 0,
                    FrameCount = c.Get("FrameCount")?.IntValue ?? 0,
                    AnimLength = c.Get("AnimLength")?.FloatValue ?? 1f,
                    Fps = c.Get("Fps")?.FloatValue ?? 30f,
                });
            }
        }
        _unionMin = null;
        _unionMax = null;
        MarkTextureDirty();
    }

    private static void SerializeFloatArray(EchoObject value, string key, float[]? data)
    {
        if (data == null || data.Length == 0) return;
        byte[] bytes = new byte[data.Length * sizeof(float)];
        Buffer.BlockCopy(data, 0, bytes, 0, bytes.Length);
        value.Add(key, new EchoObject(Convert.ToBase64String(bytes)));
    }

    private static float[]? DeserializeFloatArray(EchoObject value, string key)
    {
        string? b64 = value.Get(key)?.StringValue;
        if (b64 == null) return null;
        byte[] bytes = Convert.FromBase64String(b64);
        float[] arr = new float[bytes.Length / sizeof(float)];
        Buffer.BlockCopy(bytes, 0, arr, 0, bytes.Length);
        return arr;
    }
}
