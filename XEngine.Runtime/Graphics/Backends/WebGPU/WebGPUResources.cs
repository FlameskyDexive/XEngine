// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Runtime.Backends.WebGPU.Native;

namespace XEngine.Runtime.Backends.WebGPU;

internal sealed class WebGPUBufferResource
{
    public nint Buffer;
    public ulong Size;
    public BufferType Type;
    public bool Dynamic;
    internal WebGPUBindGroupCache? Bindings;

    public void Release()
    {
        if (Buffer == 0)
            return;
        Bindings?.Invalidate(Buffer);
        Bindings = null;
        WebGPUNative.wgpuBufferRelease(Buffer);
        Buffer = 0;
    }
}

internal sealed class WebGPUTextureResource
{
    internal WebGPUBindGroupCache? Bindings;
    private nint _texture;
    public nint Texture
    {
        get => _texture;
        set
        {
            if (_texture == value) return;
            // Upload or mip-generation may replace the native storage without
            // changing the engine handle. A view cannot follow the new storage.
            if (SampledView != 0)
            {
                Bindings?.Invalidate(SampledView);
                WebGPUNative.wgpuTextureViewRelease(SampledView);
                SampledView = 0;
            }
            _texture = value;
        }
    }
    public nint SampledView;
    public WGPUTextureViewDimension SampledDimension;
    public WGPUTextureFormat Format;
    public TextureImageFormat EngineFormat;
    public TextureType Type;
    public uint Width;
    public uint Height;
    public uint Depth = 1;
    public uint MipLevels = 1;
    public TextureWrap WrapS = TextureWrap.Repeat;
    public TextureWrap WrapT = TextureWrap.Repeat;
    public TextureWrap WrapR = TextureWrap.Repeat;
    public TextureMin MinFilter = TextureMin.Linear;
    public TextureMag MagFilter = TextureMag.Linear;
    public bool CompareEnabled;
    public nint Sampler;
    public bool SamplerDirty = true;
    public int AnisoLevel;
    public Rendering.QualitySettings.AnisotropicFilteringMode SamplerAnisoMode;

    // WebGPU requires all three sampler filters to be linear for an anisotropic sampler.
    public ushort EffectiveAnisotropy(Rendering.QualitySettings.AnisotropicFilteringMode mode)
        => MinFilter == TextureMin.LinearMipmapLinear && MagFilter == TextureMag.Linear
            ? (ushort)Rendering.QualitySettings.ResolveEffectiveAnisotropy(mode, AnisoLevel, MinFilter, MagFilter, 1, 16)
            : (ushort)1;

    public void ReleaseTexture()
    {
        if (Texture == 0)
            return;
        WebGPUNative.wgpuTextureRelease(Texture);
        Texture = 0;
    }

    public void ReleaseSampler()
    {
        if (Sampler == 0)
            return;
        Bindings?.Invalidate(Sampler);
        WebGPUNative.wgpuSamplerRelease(Sampler);
        Sampler = 0;
        SamplerDirty = true;
    }

    public void Release()
    {
        ReleaseSampler();
        ReleaseTexture();
        Bindings = null;
    }
}

internal sealed class WebGPUVertexArrayResource
{
    public uint VertexBuffer;
    public uint[] VertexBuffers = [];
    public uint IndexBuffer;
    public uint InstanceBuffer;
    public VertexFormat Format = null!;
    public VertexFormat? InstanceFormat;
}

internal sealed class WebGPUFramebufferResource
{
    public uint[] ColorHandles = [];
    public int[] ColorMips = [];
    public nint[] ColorViews = [];
    public WGPUTextureFormat[] ColorFormats = [];
    public uint DepthHandle;
    public int DepthMip;
    public nint DepthView;
    public WGPUTextureFormat DepthFormat;
    public uint Width;
    public uint Height;

    public void ReleaseViews()
    {
        for (int i = 0; i < ColorViews.Length; i++)
        {
            if (ColorViews[i] == 0)
                continue;
            WebGPUNative.wgpuTextureViewRelease(ColorViews[i]);
            ColorViews[i] = 0;
        }

        if (DepthView != 0)
        {
            WebGPUNative.wgpuTextureViewRelease(DepthView);
            DepthView = 0;
        }
    }
}
