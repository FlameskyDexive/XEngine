// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.
using System;

namespace XEngine.Runtime;

public enum TextureWrap { Repeat, ClampToBorder, ClampToEdge, MirroredRepeat }
public enum TextureType { Texture2D, Texture3D, TextureCubeMap, Texture2DArray, }
public enum TextureParameter { WrapS, WrapT, WrapR, MinFilter, MagFilter }
public enum TextureMin { Nearest, Linear, NearestMipmapNearest, LinearMipmapNearest, NearestMipmapLinear, LinearMipmapLinear }
public enum TextureMag { Nearest, Linear }
public enum TextureImageFormat
{
    Color4b,
    Byte,

    Short,
    Short2,
    Short3,
    Short4,

    Float,
    Float2,
    Float3,
    Float4,
    Depth16f,
    Depth24f,
    Depth32f,

    Int,
    Int2,
    Int3,
    Int4,

    UnsignedShort,
    UnsignedShort2,
    UnsignedShort3,
    UnsignedShort4,

    UnsignedInt,
    UnsignedInt2,
    UnsignedInt3,
    UnsignedInt4,

    Depth24Stencil8,

    // Android Vulkan block-compressed texture formats. These formats are uploaded as
    // whole mip payloads through the compressed texture path; they are not texel-addressable.
    Etc2Rgb8,
    Etc2Rgba8,
    Astc4x4,
    Etc2Rgb8Srgb,
    Etc2Rgba8Srgb,
    Astc4x4Srgb,

    /// <summary>RGBA8 storage with hardware sRGB decoding of RGB before filtering; alpha stays linear.</summary>
    Color4bSrgb,

    // Additional ASTC block sizes for WebGL2 / MiniGame / Mobile bandwidth & VRAM budgets.
    Astc6x6,
    Astc6x6Srgb,
    Astc8x8,
    Astc8x8Srgb,

    /// <summary>One byte per texel, sampled as a filterable red channel in the range [0,1].</summary>
    R8Unorm,
}

/// <summary>
/// Primitive topology for draw calls.
/// <para>
/// <see cref="LineLoop"/>, <see cref="TriangleFan"/>, and <see cref="Quads"/> are
/// OpenGL-legacy topologies. Vulkan and Direct3D12 do not support them natively;
/// backends may emulate them (index expansion) or reject draws that use them.
/// Prefer <see cref="Lines"/>, <see cref="LineStrip"/>, <see cref="Triangles"/>,
/// or <see cref="TriangleStrip"/> for portable content.
/// </para>
/// </summary>
public enum Topology
{
    Points,
    Lines,
    /// <summary>OpenGL-legacy; may be emulated or rejected on Vulkan/D3D12.</summary>
    LineLoop,
    LineStrip,
    Triangles,
    TriangleStrip,
    /// <summary>OpenGL-legacy; may be emulated or rejected on Vulkan/D3D12.</summary>
    TriangleFan,
    /// <summary>OpenGL-legacy; may be emulated or rejected on Vulkan/D3D12.</summary>
    Quads,
}

/// <summary>Helpers for portable (cross-backend) topology selection.</summary>
public static class TopologyUtilities
{
    /// <summary>
    /// Returns true when <paramref name="topology"/> is supported without emulation
    /// on Vulkan and Direct3D12 (as well as OpenGL).
    /// </summary>
    public static bool IsPortable(Topology topology) =>
        topology is Topology.Points
            or Topology.Lines
            or Topology.LineStrip
            or Topology.Triangles
            or Topology.TriangleStrip;
}

public enum FBOTarget { Read, Draw, Framebuffer, }

[Flags]
public enum ClearFlags
{
    Color = 1 << 1,
    Depth = 1 << 2,
    Stencil = 1 << 3,
}

public enum BlitFilter { Nearest, Linear }

public enum BufferType { VertexBuffer, ElementsBuffer, UniformBuffer, StructuredBuffer, IndirectBuffer, Count }

/// <summary>Bitmask describing how a GPU texture may be accessed by shader stages and framebuffers.</summary>
[Flags]
public enum TextureUsageFlags : byte
{
    Sampled = 1 << 0,
    RenderTarget = 1 << 1,
    Storage = 1 << 2,
}

/// <summary>GPU memory visibility transition recorded by <see cref="CommandOpcode.ResourceBarrier"/>.</summary>
public enum GpuBarrierKind : byte
{
    None = 0,
    ComputeToCompute,
    ComputeToVertex,
    ComputeToIndirect,
    ComputeToPixel,
    /// <summary>Storage texture (UAV) write in compute followed by shader sampling in graphics or compute.</summary>
    ComputeWriteToSample,
    /// <summary>Render-target color/depth write followed by compute shader sampling.</summary>
    RenderTargetToComputeRead,
    /// <summary>Acceleration structure build/update followed by ray tracing queries or pipeline trace.</summary>
    AccelStructBuildToTrace,
    /// <summary>Compute shader geometry write (e.g. GPU skinning) followed by acceleration structure build/refit.</summary>
    ComputeToAccelStructBuild,
    /// <summary>Reuse an index or vertex-shader storage buffer as a compute output.</summary>
    VertexToCompute,
}

public struct RasterizerState
{
    [Flags]
    public enum ColorChannels : byte { None = 0, Red = 1, Green = 2, Blue = 4, Alpha = 8, RGB = Red | Green | Blue, All = RGB | Alpha }

    // Store disabled channels so default(RasterizerState) and older serialized passes
    // continue to write RGBA. A zero-initialized new field must not disable every pixel.
    [XEngine.Echo.SerializeField] private ColorChannels _disabledColorChannels;
    public ColorChannels ColorMask
    {
        readonly get => ColorChannels.All & ~_disabledColorChannels;
        set => _disabledColorChannels = ColorChannels.All & ~value;
    }

    public enum DepthMode { Never, Less, Equal, Lequal, Greater, Notequal, Gequal, Always }
    /// <summary>Triangle fill: solid raster (default) or wireframe (editor debug views). GL maps to
    /// glPolygonMode, D3D12/Vulkan to the pipeline fill/polygon mode; backends without the
    /// capability (WebGL2/WebGPU) ignore it and stay solid.</summary>
    public enum FillModeKind { Solid, Wireframe }
    public enum Blending { Zero, One, SrcColor, OneMinusSrcColor, DstColor, OneMinusDstColor, SrcAlpha, OneMinusSrcAlpha, DstAlpha, OneMinusDstAlpha, ConstantColor, OneMinusConstantColor, ConstantAlpha, OneMinusConstantAlpha, SrcAlphaSaturate, Src1Color, OneMinusSrc1Color, Src1Alpha, OneMinusSrc1Alpha }
    public enum BlendMode { Add, Subtract, ReverseSubtract, Min, Max }
    public enum PolyFace { None, Front, Back, FrontAndBack }
    public enum WindingOrder { CW, CCW }
    public enum StencilFunction { Never, Less, Equal, Lequal, Greater, Notequal, Gequal, Always }
    public enum StencilOp { Keep, Zero, Replace, Incr, IncrWrap, Decr, DecrWrap, Invert }

    public bool DepthTest = true;
    public bool DepthWrite = true;
    public DepthMode Depth = DepthMode.Lequal;

    public bool DoBlend = false;
    public Blending BlendSrc = Blending.SrcAlpha;
    public Blending BlendDst = Blending.OneMinusSrcAlpha;
    public BlendMode Blend = BlendMode.Add;

    // Separate alpha channel blend state. Unset flags (including default(RasterizerState)
    // and legacy serialized passes) fall back to AlphaBlendFactor(BlendSrc / BlendDst) and Blend.
    [XEngine.Echo.SerializeField] private bool _hasSeparateBlendSrcAlpha;
    [XEngine.Echo.SerializeField] private bool _hasSeparateBlendDstAlpha;
    [XEngine.Echo.SerializeField] private bool _hasSeparateBlendAlphaMode;
    [XEngine.Echo.SerializeField] private Blending _blendSrcAlpha;
    [XEngine.Echo.SerializeField] private Blending _blendDstAlpha;
    [XEngine.Echo.SerializeField] private BlendMode _blendAlpha;

    public readonly bool HasSeparateAlphaBlend => _hasSeparateBlendSrcAlpha || _hasSeparateBlendDstAlpha;
    public readonly bool HasSeparateAlphaBlendMode => _hasSeparateBlendAlphaMode;

    public Blending BlendSrcAlpha
    {
        readonly get => _hasSeparateBlendSrcAlpha ? _blendSrcAlpha : AlphaBlendFactor(BlendSrc);
        set { _blendSrcAlpha = AlphaBlendFactor(value); _hasSeparateBlendSrcAlpha = true; }
    }

    public Blending BlendDstAlpha
    {
        readonly get => _hasSeparateBlendDstAlpha ? _blendDstAlpha : AlphaBlendFactor(BlendDst);
        set { _blendDstAlpha = AlphaBlendFactor(value); _hasSeparateBlendDstAlpha = true; }
    }

    public BlendMode BlendAlpha
    {
        readonly get => _hasSeparateBlendAlphaMode ? _blendAlpha : Blend;
        set { _blendAlpha = value; _hasSeparateBlendAlphaMode = true; }
    }

    public void ClearSeparateAlphaBlend()
    {
        _hasSeparateBlendSrcAlpha = false;
        _hasSeparateBlendDstAlpha = false;
        _hasSeparateBlendAlphaMode = false;
        _blendSrcAlpha = default;
        _blendDstAlpha = default;
        _blendAlpha = default;
    }

    public PolyFace CullFace = PolyFace.Back;

    public WindingOrder Winding = WindingOrder.CW;

    public FillModeKind FillMode = FillModeKind.Solid;

    public bool StencilEnabled = false;
    public StencilFunction StencilFunc = StencilFunction.Always;
    public int StencilRef = 0;
    public int StencilReadMask = 255;
    public int StencilWriteMask = 255;
    public StencilOp StencilPassOp = StencilOp.Keep;
    public StencilOp StencilFailOp = StencilOp.Keep;
    public StencilOp StencilZFailOp = StencilOp.Keep;

    /// <summary>The factor the alpha channel blends with: a state names one pair of factors for both
    /// channels, and one that depends on colour (Multiply blending's DstColor) becomes its alpha
    /// counterpart. D3D12 refuses a colour-dependent factor for the alpha channel, and a colour is not
    /// an alpha anyway.</summary>
    public static Blending AlphaBlendFactor(Blending factor) => factor switch
    {
        Blending.SrcColor => Blending.SrcAlpha,
        Blending.OneMinusSrcColor => Blending.OneMinusSrcAlpha,
        Blending.DstColor => Blending.DstAlpha,
        Blending.OneMinusDstColor => Blending.OneMinusDstAlpha,
        Blending.SrcAlphaSaturate => Blending.One,
        Blending.Src1Color => Blending.Src1Alpha,
        Blending.OneMinusSrc1Color => Blending.OneMinusSrc1Alpha,
        _ => factor,
    };

    public RasterizerState()
    {
        // Default constructor
    }
}
