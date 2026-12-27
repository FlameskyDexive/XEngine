// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using Vortice.Direct3D11;
using Vortice.DXGI;

using XEngine.Runtime.RHI;
using XEngine.Runtime.RHI.Shaders;

namespace XEngine.Runtime.Backends.D3D11;

internal readonly record struct D3D11SamplerKey(
    TextureMin Min,
    TextureMag Mag,
    TextureWrap WrapS,
    TextureWrap WrapT,
    TextureWrap WrapR,
    float MipBias,
    uint AnisoLevel,
    uint MaxMipLevels);

internal readonly record struct D3D11RasterizerKey(
    CullMode Cull,
    FillMode Fill,
    bool FrontCounterClockwise,
    bool Multisample);

internal readonly record struct D3D11DepthStencilKey(
    bool DepthEnable,
    bool DepthWrite,
    ComparisonFunction DepthFunc,
    bool StencilEnable,
    byte StencilReadMask,
    byte StencilWriteMask,
    StencilOperation StencilFail,
    StencilOperation StencilDepthFail,
    StencilOperation StencilPass,
    ComparisonFunction StencilFunc);

internal readonly record struct D3D11BlendKey(
    bool BlendEnable,
    Blend SrcBlend,
    Blend DstBlend,
    BlendOperation BlendOp,
    Blend SrcBlendAlpha,
    Blend DstBlendAlpha,
    BlendOperation BlendOpAlpha,
    ColorWriteEnable WriteMask);

internal readonly record struct D3D11InputLayoutKey(
    int ShaderVariantId,
    int VertexLayoutId,
    int InstanceLayoutId);

internal readonly record struct D3D11TransientUniformBinding(
    ID3D11Buffer Buffer,
    uint FirstConstant,
    uint NumConstants,
    bool UsesOffset);

internal sealed class D3D11BufferResource : IDisposable
{
    public ID3D11Buffer? Buffer;
    public BufferType Type;
    public uint Size;
    public bool Dynamic;
    public uint StructureByteStride;
    public byte[]? CpuShadow;

    // StructuredBuffer SRV / UAV views (D3D11 requires BufferStructured + StructureByteStride).
    public ID3D11ShaderResourceView? StructuredSrv;
    public ID3D11UnorderedAccessView? StructuredUav;

    // D3D11 forbids combining BufferStructured with DrawIndirectArguments, BindFlags.IndexBuffer,
    // or BindFlags.VertexBuffer. Structured / Indirect buffers keep their primary storage as a
    // StructuredBuffer (for compute UAV/SRV access) and mirror into GPU shadow buffers via
    // CopyResource right before DrawIndexedInstancedIndirect / DispatchIndirect / IA binding.
    public ID3D11Buffer? IndirectShadowBuffer;
    public ID3D11Buffer? IndexShadowBuffer;
    public ID3D11Buffer? VertexShadowBuffer;
    public bool IndirectShadowDirty;
    public bool IndexShadowDirty;
    public bool VertexShadowDirty;

    public void MarkShadowsDirty()
    {
        IndirectShadowDirty = true;
        IndexShadowDirty = true;
        VertexShadowDirty = true;
    }

    public void DisposeViews()
    {
        StructuredSrv?.Dispose();
        StructuredSrv = null;
        StructuredUav?.Dispose();
        StructuredUav = null;
    }

    public void DisposeShadows()
    {
        IndirectShadowBuffer?.Dispose();
        IndirectShadowBuffer = null;
        IndexShadowBuffer?.Dispose();
        IndexShadowBuffer = null;
        VertexShadowBuffer?.Dispose();
        VertexShadowBuffer = null;
        IndirectShadowDirty = false;
        IndexShadowDirty = false;
        VertexShadowDirty = false;
    }

    public void Dispose()
    {
        DisposeViews();
        DisposeShadows();
        Buffer?.Dispose();
        Buffer = null;
    }
}

internal sealed class D3D11TextureResource : IDisposable
{
    public ID3D11Resource? Resource;
    public ID3D11ShaderResourceView? Srv;
    public ID3D11UnorderedAccessView? Uav;
    public bool EnableRandomWrite;
    public TextureImageFormat EngineFormat;
    public Format Format;
    public Format ResourceFormat;
    public TextureType Type;
    public uint Width;
    public uint Height;
    public uint Depth = 1;
    public uint MipLevels = 1;
    public uint AvailableMipLevels = 1;
    public uint SampleCount = 1;
    public bool SupportsGenerateMips;

    public byte CubeInitializedFaces;
    public byte[] CubeInitializedFacesByMip = Array.Empty<byte>();

    public TextureMin MinFilter = TextureMin.Linear;
    public TextureMag MagFilter = TextureMag.Linear;
    public TextureWrap WrapS = TextureWrap.Repeat;
    public TextureWrap WrapT = TextureWrap.Repeat;
    public TextureWrap WrapR = TextureWrap.Repeat;
    public float MipBias;
    public uint AnisoLevel = 1;

    public bool IsDepth => D3D11Formats.IsDepth(EngineFormat);
    public bool IsMultisampled => SampleCount > 1;

    public D3D11SamplerKey GetSamplerKey() => new(
        MinFilter,
        MagFilter,
        WrapS,
        WrapT,
        WrapR,
        MipBias,
        (uint)Rendering.QualitySettings.ResolveEffectiveAnisotropy(
            (int)AnisoLevel,
            MinFilter,
            MagFilter,
            (int)D3D11Formats.MaxSamplerAnisotropy,
            16),
        AvailableMipLevels);

    public void DisposeStorage()
    {
        Uav?.Dispose();
        Uav = null;
        Srv?.Dispose();
        Srv = null;
        Resource?.Dispose();
        Resource = null;
        EnableRandomWrite = false;
        CubeInitializedFaces = 0;
        CubeInitializedFacesByMip = Array.Empty<byte>();
        SupportsGenerateMips = false;
    }

    public void Dispose() => DisposeStorage();
}

internal sealed class D3D11FramebufferResource : IDisposable
{
    public uint Width;
    public uint Height;
    public uint SampleCount = 1;
    public ID3D11RenderTargetView[] Rtvs = Array.Empty<ID3D11RenderTargetView>();
    public Format[] ColorFormats = Array.Empty<Format>();
    public uint[] ColorHandles = Array.Empty<uint>();
    public uint[] ColorSubresources = Array.Empty<uint>();
    public bool[] SubresourceOnlyByAttachment = Array.Empty<bool>();
    public ID3D11DepthStencilView? Dsv;
    public Format DepthFormat = Format.Unknown;
    public uint DepthHandle;

    public uint ColorHandle => ColorHandles.Length > 0 ? ColorHandles[0] : 0;
    public Format ColorFormat => ColorFormats.Length > 0 ? ColorFormats[0] : Format.Unknown;
    public uint ColorSubresource => ColorSubresources.Length > 0 ? ColorSubresources[0] : 0;
    public bool SubresourceOnly => SubresourceOnlyByAttachment.Length > 0 && SubresourceOnlyByAttachment[0];

    public void Dispose()
    {
        for (int i = 0; i < Rtvs.Length; i++)
            Rtvs[i]?.Dispose();
        Rtvs = Array.Empty<ID3D11RenderTargetView>();
        Dsv?.Dispose();
        Dsv = null;
    }
}

internal sealed class D3D11VertexArrayResource
{
    public uint VertexBuffer;
    public uint[] VertexBuffers = Array.Empty<uint>();
    public uint IndexBuffer;
    public uint InstanceBuffer;
    public VertexFormat Format = null!;
    public VertexFormat? InstanceFormat;
}

internal readonly struct D3D11SamplerBindingTarget
{
    public readonly uint Slot;
    public readonly ShaderStageMask Stages;
    public readonly string? TextureName;

    public D3D11SamplerBindingTarget(uint slot, ShaderStageMask stages, string? textureName)
    {
        Slot = slot;
        Stages = stages;
        TextureName = textureName;
    }
}

internal sealed class D3D11ShaderResource : IDisposable
{
    public int VariantId;
    public ID3D11VertexShader? VertexShader;
    public ID3D11PixelShader? PixelShader;
    public ID3D11ComputeShader? ComputeShader;
    public byte[] VertexBytecode = Array.Empty<byte>();
    public ShaderBindingLayout BindingLayout = new();
    public D3D11SamplerBindingTarget[] SamplerTargets = Array.Empty<D3D11SamplerBindingTarget>();

    public void Dispose()
    {
        VertexShader?.Dispose();
        VertexShader = null;
        PixelShader?.Dispose();
        PixelShader = null;
        ComputeShader?.Dispose();
        ComputeShader = null;
    }
}

internal sealed class D3D11PresentationSurfaceState : IDisposable
{
    public IWindowSurface? WindowSurface;
    public IDXGISwapChain1? Swapchain;
    public ID3D11Texture2D? BackBuffer;
    public ID3D11RenderTargetView? BackBufferRtv;
    public ID3D11Texture2D? BackBufferSrgbCopy;
    public ID3D11ShaderResourceView? BackBufferSrgbSrv;
    public uint Width;
    public uint Height;
    public int PendingResizeWidth = -1;
    public int PendingResizeHeight = -1;

    public void DisposeViews()
    {
        BackBufferSrgbSrv?.Dispose();
        BackBufferSrgbSrv = null;
        BackBufferSrgbCopy?.Dispose();
        BackBufferSrgbCopy = null;
        BackBufferRtv?.Dispose();
        BackBufferRtv = null;
        BackBuffer?.Dispose();
        BackBuffer = null;
    }

    public void Dispose()
    {
        DisposeViews();
        Swapchain?.Dispose();
        Swapchain = null;
        WindowSurface = null;
    }
}
