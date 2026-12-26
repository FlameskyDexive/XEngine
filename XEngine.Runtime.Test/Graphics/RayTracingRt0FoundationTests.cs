// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;

using XEngine.Runtime.Backends.D3D11;
using XEngine.Runtime.Backends.D3D12;
using XEngine.Runtime.Backends.Vulkan;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.RHI;
using XEngine.Runtime.RHI.Shaders;
using Xunit;
using Xunit.Abstractions;

namespace XEngine.Runtime.Test.Rhi;

[Collection(ShaderCompilerEnvironmentCollection.Name)]
public sealed class RayTracingRt0FoundationTests
{
    private readonly ITestOutputHelper _output;

    public RayTracingRt0FoundationTests(ITestOutputHelper output) => _output = output;

    private const string StorageWriteComputeHlsl = """
        RWTexture2D<float4> _OutTex : register(u0);

        [numthreads(8, 8, 1)]
        void main(uint3 tid : SV_DispatchThreadID)
        {
            if (tid.x >= 8u || tid.y >= 8u)
                return;
            float r = float(tid.x) / 7.0;
            float g = float(tid.y) / 7.0;
            float b = float((tid.x ^ tid.y) & 7u) / 7.0;
            _OutTex[tid.xy] = float4(r, g, b, 1.0);
        }
        """;

    private const string MixedResourcesComputeHlsl = """
        cbuffer MixParams : register(b0)
        {
            float4 _Scale;
        };

        Texture2D<float4> _SrcTex : register(t0);
        StructuredBuffer<float4> _TintBuf : register(t1);
        RWTexture2D<float4> _DstTex : register(u0);

        [numthreads(8, 8, 1)]
        void main(uint3 tid : SV_DispatchThreadID)
        {
            if (tid.x >= 8u || tid.y >= 8u)
                return;
            float4 src = _SrcTex.Load(int3(tid.xy, 0));
            float4 tint = _TintBuf[0];
            _DstTex[tid.xy] = saturate(src * tint * _Scale);
        }
        """;

    private const string InlineRayQueryComputeHlsl = """
        RaytracingAccelerationStructure _SceneAS : register(t0);
        RWTexture2D<float4> _OutTex : register(u0);

        [numthreads(8, 8, 1)]
        void main(uint3 tid : SV_DispatchThreadID)
        {
            if (tid.x >= 8u || tid.y >= 8u)
                return;

            RayDesc ray;
            ray.Origin = float3(float(tid.x) * 0.1, float(tid.y) * 0.1, -1.0);
            ray.Direction = float3(0.0, 0.0, 1.0);
            ray.TMin = 0.001;
            ray.TMax = 100.0;

            RayQuery<RAY_FLAG_FORCE_OPAQUE> q;
            q.TraceRayInline(_SceneAS, RAY_FLAG_NONE, 0xFF, ray);
            q.Proceed();

            if (q.CommittedStatus() == COMMITTED_TRIANGLE_HIT)
            {
                float2 bary = q.CommittedTriangleBarycentrics();
                _OutTex[tid.xy] = float4(bary.x, bary.y, 1.0 - bary.x - bary.y, 1.0);
            }
            else
            {
                _OutTex[tid.xy] = float4(0.0, 0.0, 0.0, 1.0);
            }
        }
        """;

    [Fact]
    public void GraphicsTexture_EnableRandomWrite_RejectsMultisample()
    {
        Assert.Throws<ArgumentException>(() =>
            new GraphicsTexture(TextureType.Texture2D, TextureImageFormat.Color4b, sampleCount: 4, enableRandomWrite: true));
    }

    [Fact]
    public void RenderGraphTransientTextureDesc_DistinguishesEnableRandomWrite()
    {
        var nonUav = new RenderGraphTransientTextureDesc(64, 64, TextureImageFormat.Color4b, enableRandomWrite: false);
        var uav = new RenderGraphTransientTextureDesc(64, 64, TextureImageFormat.Color4b, enableRandomWrite: true);
        Assert.NotEqual(nonUav, uav);
        Assert.True(uav.EnableRandomWrite);
        Assert.False(nonUav.EnableRandomWrite);
    }

    [Theory]
    [InlineData(GraphicsBackend.Direct3D12)]
    [InlineData(GraphicsBackend.Vulkan)]
    [InlineData(GraphicsBackend.Direct3D11)]
    [InlineData(GraphicsBackend.WebGPU)]
    public void Slang_CompilesStorageTextureComputeShader_WithReflection(GraphicsBackend backend)
    {
        if (!OperatingSystem.IsWindows() && backend is GraphicsBackend.Direct3D12 or GraphicsBackend.Direct3D11)
            return;

        var compiler = new RuntimeSlangShaderCompiler();
        ShaderCompileResult result = compiler.Compile(new ShaderCompileRequest
        {
            TargetBackend = backend,
            Language = ShaderLanguage.Hlsl,
            VertexSource = string.Empty,
            FragmentSource = string.Empty,
            ComputeSource = StorageWriteComputeHlsl,
            ShaderName = "Test/RT0StorageWrite",
            PassName = "Compute",
        });

        Assert.True(result.Success, result.ErrorMessage);
        Assert.NotNull(result.ComputeBytecode);
        Assert.NotEmpty(result.ComputeBytecode!);
        Assert.NotNull(result.BindingLayout);
        ShaderBindingSlot? slot = result.BindingLayout!.FindByName("_OutTex");
        Assert.NotNull(slot);
        Assert.Equal(ShaderBindingKind.StorageTexture, slot!.Value.Kind);
        Assert.Equal(ShaderResourceShape.Texture2D, slot.Value.ResourceShape);
    }

    [Theory]
    [InlineData(GraphicsBackend.Direct3D12)]
    [InlineData(GraphicsBackend.Vulkan)]
    public void Slang_CompilesInlineRayQueryComputeShader_ToSm65AndSpirv15(GraphicsBackend backend)
    {
        if (!OperatingSystem.IsWindows() && backend == GraphicsBackend.Direct3D12)
            return;

        var compiler = new RuntimeSlangShaderCompiler();
        ShaderCompileResult result = compiler.Compile(new ShaderCompileRequest
        {
            TargetBackend = backend,
            Language = ShaderLanguage.Hlsl,
            VertexSource = string.Empty,
            FragmentSource = string.Empty,
            ComputeSource = InlineRayQueryComputeHlsl,
            RequiresRayQuery = true,
            ShaderName = "Test/RT0RayQuery",
            PassName = "Trace",
        });

        Assert.True(result.Success, result.ErrorMessage);
        Assert.NotNull(result.ComputeBytecode);
        Assert.NotEmpty(result.ComputeBytecode!);
        Assert.NotNull(result.BindingLayout);

        ShaderBindingSlot? asSlot = result.BindingLayout!.FindByName("_SceneAS");
        Assert.NotNull(asSlot);
        Assert.Equal(ShaderBindingKind.AccelerationStructure, asSlot!.Value.Kind);
        Assert.Equal(ShaderResourceShape.AccelerationStructure, asSlot.Value.ResourceShape);

        ShaderBindingSlot? outSlot = result.BindingLayout.FindByName("_OutTex");
        Assert.NotNull(outSlot);
        Assert.Equal(ShaderBindingKind.StorageTexture, outSlot!.Value.Kind);

        ShaderDescriptorLayoutPlan plan = ShaderDescriptorLayoutPlan.Create(result.BindingLayout);
        Assert.Equal(2, plan.Bindings.Length);
        if (backend == GraphicsBackend.Vulkan)
        {
            Assert.True(asSlot.Value.HasPhysicalLocation);
            Assert.True(outSlot.Value.HasPhysicalLocation);
            Assert.Equal(64, asSlot.Value.PhysicalBinding);
            Assert.Equal(192, outSlot.Value.PhysicalBinding);
        }
        _output.WriteLine($"[{backend}] RayQuery bytecode={result.ComputeBytecode!.Length} B, AS physical={asSlot.Value.PhysicalBinding}, OutTex physical={outSlot.Value.PhysicalBinding}");
    }

    [Theory]
    [InlineData(GraphicsBackend.Direct3D12)]
    [InlineData(GraphicsBackend.Vulkan)]
    [InlineData(GraphicsBackend.Direct3D11)]
    public void MixedResources_CBuffer_StructuredBuffer_SampledTexture_StorageTexture_WorkTogether(GraphicsBackend backend)
    {
        if (!OperatingSystem.IsWindows() && backend is GraphicsBackend.Direct3D12 or GraphicsBackend.Direct3D11)
            return;

        var compiler = new RuntimeSlangShaderCompiler();
        ShaderCompileResult compiled = compiler.Compile(new ShaderCompileRequest
        {
            TargetBackend = backend,
            Language = ShaderLanguage.Hlsl,
            VertexSource = string.Empty,
            FragmentSource = string.Empty,
            ComputeSource = MixedResourcesComputeHlsl,
            ShaderName = "Test/RT0MixedCompute",
            PassName = "Mix",
        });
        Assert.True(compiled.Success, compiled.ErrorMessage);
        ShaderBytecodeFormat format = backend switch
        {
            GraphicsBackend.Direct3D12 => ShaderBytecodeFormat.Dxil,
            GraphicsBackend.Vulkan => ShaderBytecodeFormat.SpirV,
            GraphicsBackend.Direct3D11 => ShaderBytecodeFormat.Dxbc,
            _ => throw new ArgumentOutOfRangeException(nameof(backend)),
        };
        var variant = new ShaderVariant(
            new CompiledShaderBytecode(
                ShaderLanguage.Hlsl,
                format,
                [],
                [],
                compiled.BindingLayout,
                computeBytecode: compiled.ComputeBytecode,
                computeThreadsX: compiled.ComputeThreadsX,
                computeThreadsY: compiled.ComputeThreadsY,
                computeThreadsZ: compiled.ComputeThreadsZ));

        byte[] srcPixels = new byte[8 * 8 * 4];
        for (int i = 0; i < 64; i++)
        {
            srcPixels[i * 4 + 0] = 200;
            srcPixels[i * 4 + 1] = 160;
            srcPixels[i * 4 + 2] = 100;
            srcPixels[i * 4 + 3] = 255;
        }
        XEngine.Vector.Float4[] scaleData = [new XEngine.Vector.Float4(0.5f, 1.0f, 1.0f, 1.0f)];
        XEngine.Vector.Float4[] tintData = [new XEngine.Vector.Float4(1.0f, 0.5f, 0.5f, 1.0f)];

        if (backend == GraphicsBackend.Direct3D12)
        {
            using D3D12GraphicsDevice? device = TryCreateD3D12Device();
            if (device == null) return;
            byte[] pixels = RunMixedComputeOnDevice(device, variant, srcPixels, scaleData, tintData,
                (d, t) => d.ReadTexture2D(d.Textures[t.Handle].Resource!, 8, 8, 4, d.Textures[t.Handle].State));
            AssertMixedPixels("D3D12", pixels);
        }
        else if (backend == GraphicsBackend.Vulkan)
        {
            using VulkanGraphicsDevice? device = TryCreateVulkanDevice();
            if (device == null) return;
            byte[] pixels = RunMixedComputeOnDevice(device, variant, srcPixels, scaleData, tintData,
                (d, t) => d.ReadTexture2D(d.Images[t.Handle], 4));
            AssertMixedPixels("Vulkan", pixels);
        }
        else if (backend == GraphicsBackend.Direct3D11)
        {
            using D3D11GraphicsDevice? device = TryCreateD3D11Device();
            if (device == null) return;
            byte[] pixels = RunMixedComputeOnDevice(device, variant, srcPixels, scaleData, tintData,
                (d, t) => d.ReadTextureSubresource(d.Textures[t.Handle], 0, 0));
            AssertMixedPixels("D3D11", pixels);
        }
    }

    private static byte[] RunMixedComputeOnDevice<TDevice>(
        TDevice device,
        ShaderVariant variant,
        byte[] srcPixels,
        XEngine.Vector.Float4[] scaleData,
        XEngine.Vector.Float4[] tintData,
        Func<TDevice, GraphicsTexture, byte[]> readback) where TDevice : IGraphicsDevice
    {
        using var srcTex = new GraphicsTexture(TextureType.Texture2D, TextureImageFormat.Color4b, 1, enableRandomWrite: false);
        using var dstTex = new GraphicsTexture(TextureType.Texture2D, TextureImageFormat.Color4b, 1, enableRandomWrite: true);
        using var cbuf = new GraphicsBuffer(BufferType.UniformBuffer, System.Runtime.InteropServices.MemoryMarshal.AsBytes(scaleData.AsSpan()), dynamic: false);
        using var sbuf = new GraphicsBuffer(BufferType.StructuredBuffer, System.Runtime.InteropServices.MemoryMarshal.AsBytes(tintData.AsSpan()), dynamic: false, elementStride: 16);

        using var cmd = Graphics.GetCommandBuffer("rt0-mixed-compute");
        cmd.EncodeCreateTexture(srcTex);
        cmd.EncodeAllocateTexture2D(srcTex, 0, 8, 8, 0, srcPixels);
        cmd.EncodeCreateTexture(dstTex);
        cmd.EncodeAllocateTexture2D(dstTex, 0, 8, 8, 0, ReadOnlySpan<byte>.Empty);
        cmd.EncodeCreateBuffer(cbuf, dynamic: false, System.Runtime.InteropServices.MemoryMarshal.AsBytes(scaleData.AsSpan()));
        cmd.EncodeCreateBuffer(sbuf, dynamic: false, System.Runtime.InteropServices.MemoryMarshal.AsBytes(tintData.AsSpan()));
        cmd.SetComputeShader(variant);
        cmd.SetBuffer("MixParams", cbuf);
        cmd.SetTexture("_SrcTex", srcTex);
        cmd.SetBuffer("_TintBuf", sbuf);
        cmd.SetStorageTexture("_DstTex", dstTex);
        cmd.DispatchCompute(1, 1, 1);
        cmd.ResourceBarrier(GpuBarrierKind.ComputeWriteToSample, dstTex);
        device.Execute(cmd, wait: true);
        return readback(device, dstTex);
    }

    private static void AssertMixedPixels(string backend, byte[] pixels)
    {
        Assert.Equal(8 * 8 * 4, pixels.Length);
        // Expected: (200 * 0.5, 160 * 0.5, 100 * 0.5, 255) = (100, 80, 50, 255)
        for (int i = 0; i < 64; i++)
        {
            Assert.True(Math.Abs(pixels[i * 4 + 0] - 100) <= 1, $"{backend}[{i}] R={pixels[i * 4 + 0]}");
            Assert.True(Math.Abs(pixels[i * 4 + 1] - 80) <= 1, $"{backend}[{i}] G={pixels[i * 4 + 1]}");
            Assert.True(Math.Abs(pixels[i * 4 + 2] - 50) <= 1, $"{backend}[{i}] B={pixels[i * 4 + 2]}");
            Assert.Equal(255, pixels[i * 4 + 3]);
        }
    }

    [Fact]
    public void D3D12_DeviceProbesRayTracingCapabilities_AndExecutesStorageTextureWrite()
    {
        if (!OperatingSystem.IsWindows())
            return;

        D3D12GraphicsDevice? device = TryCreateD3D12Device();
        if (device == null)
        {
            _output.WriteLine("D3D12 unavailable on this host; skipping GPU test.");
            return;
        }

        using (device)
        {
            Assert.True(device.Capabilities.SupportsStorageTextures);
            Assert.True(device.Capabilities.SupportsComputeRayTracing);
            Assert.True(device.Capabilities.RayTracing.Tier >= RayTracingHardwareTier.ComputeFallback);
            _output.WriteLine($"[D3D12] Backend={device.Capabilities.BackendName}, RT Tier={device.Capabilities.RayTracing.Tier}, InlineRT={device.Capabilities.SupportsInlineRayTracing}, RTPipeline={device.Capabilities.SupportsRayTracingPipeline}");

            var compiler = new RuntimeSlangShaderCompiler();
            ShaderCompileResult compiled = compiler.Compile(new ShaderCompileRequest
            {
                TargetBackend = GraphicsBackend.Direct3D12,
                Language = ShaderLanguage.Hlsl,
                VertexSource = string.Empty,
                FragmentSource = string.Empty,
                ComputeSource = StorageWriteComputeHlsl,
                ShaderName = "Test/RT0StorageWrite",
                PassName = "Compute",
            });
            Assert.True(compiled.Success, compiled.ErrorMessage);
            var variant = new ShaderVariant(
                new CompiledShaderBytecode(
                    ShaderLanguage.Hlsl,
                    ShaderBytecodeFormat.Dxil,
                    [],
                    [],
                    compiled.BindingLayout,
                    computeBytecode: compiled.ComputeBytecode,
                    computeThreadsX: compiled.ComputeThreadsX,
                    computeThreadsY: compiled.ComputeThreadsY,
                    computeThreadsZ: compiled.ComputeThreadsZ));

            using var tex = new GraphicsTexture(TextureType.Texture2D, TextureImageFormat.Color4b, 1, enableRandomWrite: true);
            using var cmd = Graphics.GetCommandBuffer("rt0-d3d12-uav-write");
            cmd.EncodeCreateTexture(tex);
            cmd.EncodeAllocateTexture2D(tex, 0, 8, 8, 0, ReadOnlySpan<byte>.Empty);
            cmd.SetComputeShader(variant);
            cmd.SetStorageTexture("_OutTex", tex);
            cmd.DispatchCompute(1, 1, 1);
            cmd.ResourceBarrier(GpuBarrierKind.ComputeWriteToSample, tex);
            device.Execute(cmd, wait: true);

            D3D12TextureResource resource = device.Textures[tex.Handle];
            Assert.True(resource.HasUavDescriptor);
            Assert.True(resource.EnableRandomWrite);
            byte[] pixels = device.ReadTexture2D(resource.Resource!, 8, 8, 4, resource.State);
            VerifyStorageWritePixels("D3D12", pixels);
        }
    }

    [Fact]
    public void Vulkan_DeviceProbesRayTracingCapabilities_AndExecutesStorageTextureWrite()
    {
        VulkanGraphicsDevice? device = TryCreateVulkanDevice();
        if (device == null)
        {
            _output.WriteLine("Vulkan unavailable on this host; skipping GPU test.");
            return;
        }

        using (device)
        {
            Assert.True(device.Capabilities.SupportsStorageTextures);
            Assert.True(device.Capabilities.SupportsComputeRayTracing);
            Assert.True(device.Capabilities.RayTracing.Tier >= RayTracingHardwareTier.ComputeFallback);
            _output.WriteLine($"[Vulkan] Backend={device.Capabilities.BackendName}, RT Tier={device.Capabilities.RayTracing.Tier}, InlineRT={device.Capabilities.SupportsInlineRayTracing}, RTPipeline={device.Capabilities.SupportsRayTracingPipeline}, ScratchAlign={device.Capabilities.RayTracing.MinAccelerationStructureScratchOffsetAlignment}");

            var compiler = new RuntimeSlangShaderCompiler();
            ShaderCompileResult compiled = compiler.Compile(new ShaderCompileRequest
            {
                TargetBackend = GraphicsBackend.Vulkan,
                Language = ShaderLanguage.Hlsl,
                VertexSource = string.Empty,
                FragmentSource = string.Empty,
                ComputeSource = StorageWriteComputeHlsl,
                ShaderName = "Test/RT0StorageWrite",
                PassName = "Compute",
            });
            Assert.True(compiled.Success, compiled.ErrorMessage);
            var variant = new ShaderVariant(
                new CompiledShaderBytecode(
                    ShaderLanguage.Hlsl,
                    ShaderBytecodeFormat.SpirV,
                    [],
                    [],
                    compiled.BindingLayout,
                    computeBytecode: compiled.ComputeBytecode,
                    computeThreadsX: compiled.ComputeThreadsX,
                    computeThreadsY: compiled.ComputeThreadsY,
                    computeThreadsZ: compiled.ComputeThreadsZ));

            using var tex = new GraphicsTexture(TextureType.Texture2D, TextureImageFormat.Color4b, 1, enableRandomWrite: true);
            using var cmd = Graphics.GetCommandBuffer("rt0-vulkan-uav-write");
            cmd.EncodeCreateTexture(tex);
            cmd.EncodeAllocateTexture2D(tex, 0, 8, 8, 0, ReadOnlySpan<byte>.Empty);
            cmd.SetComputeShader(variant);
            cmd.SetStorageTexture("_OutTex", tex);
            cmd.DispatchCompute(1, 1, 1);
            cmd.ResourceBarrier(GpuBarrierKind.ComputeWriteToSample, tex);
            device.Execute(cmd, wait: true);

            VkImageResource resource = device.Images[tex.Handle];
            Assert.True(resource.EnableRandomWrite);
            byte[] pixels = device.ReadTexture2D(resource, 4);
            VerifyStorageWritePixels("Vulkan", pixels);
        }
    }

    [Fact]
    public void D3D11_DeviceExecutesStorageTextureWrite()
    {
        if (!OperatingSystem.IsWindows())
            return;

        D3D11GraphicsDevice? device = TryCreateD3D11Device();
        if (device == null)
        {
            _output.WriteLine("D3D11 unavailable on this host; skipping GPU test.");
            return;
        }

        using (device)
        {
            Assert.True(device.Capabilities.SupportsStorageTextures);
            Assert.Equal(RayTracingHardwareTier.ComputeFallback, device.Capabilities.RayTracing.Tier);

            var compiler = new RuntimeSlangShaderCompiler();
            ShaderCompileResult compiled = compiler.Compile(new ShaderCompileRequest
            {
                TargetBackend = GraphicsBackend.Direct3D11,
                Language = ShaderLanguage.Hlsl,
                VertexSource = string.Empty,
                FragmentSource = string.Empty,
                ComputeSource = StorageWriteComputeHlsl,
                ShaderName = "Test/RT0StorageWrite",
                PassName = "Compute",
            });
            Assert.True(compiled.Success, compiled.ErrorMessage);
            var variant = new ShaderVariant(
                new CompiledShaderBytecode(
                    ShaderLanguage.Hlsl,
                    ShaderBytecodeFormat.Dxbc,
                    [],
                    [],
                    compiled.BindingLayout,
                    computeBytecode: compiled.ComputeBytecode,
                    computeThreadsX: compiled.ComputeThreadsX,
                    computeThreadsY: compiled.ComputeThreadsY,
                    computeThreadsZ: compiled.ComputeThreadsZ));

            using var tex = new GraphicsTexture(TextureType.Texture2D, TextureImageFormat.Color4b, 1, enableRandomWrite: true);
            using var cmd = Graphics.GetCommandBuffer("rt0-d3d11-uav-write");
            cmd.EncodeCreateTexture(tex);
            cmd.EncodeAllocateTexture2D(tex, 0, 8, 8, 0, ReadOnlySpan<byte>.Empty);
            cmd.SetComputeShader(variant);
            cmd.SetStorageTexture("_OutTex", tex);
            cmd.DispatchCompute(1, 1, 1);
            cmd.ResourceBarrier(GpuBarrierKind.ComputeWriteToSample, tex);
            device.Execute(cmd, wait: true);

            D3D11TextureResource resource = device.Textures[tex.Handle];
            Assert.True(resource.EnableRandomWrite);
            Assert.NotNull(resource.Uav);
            byte[] pixels = device.ReadTextureSubresource(resource, 0, 0);
            VerifyStorageWritePixels("D3D11", pixels);
        }
    }

    private static void VerifyStorageWritePixels(string backend, byte[] pixels)
    {
        Assert.Equal(8 * 8 * 4, pixels.Length);
        for (int y = 0; y < 8; y++)
        {
            for (int x = 0; x < 8; x++)
            {
                int off = (y * 8 + x) * 4;
                byte expR = (byte)Math.Round(x * 255.0 / 7.0);
                byte expG = (byte)Math.Round(y * 255.0 / 7.0);
                byte expB = (byte)Math.Round(((x ^ y) & 7) * 255.0 / 7.0);
                Assert.True(Math.Abs(pixels[off + 0] - expR) <= 1, $"{backend} ({x},{y}) R={pixels[off]} expected {expR}");
                Assert.True(Math.Abs(pixels[off + 1] - expG) <= 1, $"{backend} ({x},{y}) G={pixels[off + 1]} expected {expG}");
                Assert.True(Math.Abs(pixels[off + 2] - expB) <= 1, $"{backend} ({x},{y}) B={pixels[off + 2]} expected {expB}");
                Assert.Equal(255, pixels[off + 3]);
            }
        }
    }

    private static D3D12GraphicsDevice? TryCreateD3D12Device()
    {
        try
        {
            var device = new D3D12GraphicsDevice(new GraphicsDeviceOptions());
            device.Initialize(null);
            return device;
        }
        catch
        {
            return null;
        }
    }

    private static VulkanGraphicsDevice? TryCreateVulkanDevice()
    {
        try
        {
            var device = new VulkanGraphicsDevice(new GraphicsDeviceOptions());
            device.Initialize(null);
            return device;
        }
        catch
        {
            return null;
        }
    }

    private static D3D11GraphicsDevice? TryCreateD3D11Device()
    {
        try
        {
            var device = new D3D11GraphicsDevice(new GraphicsDeviceOptions());
            device.Initialize(null);
            return device;
        }
        catch
        {
            return null;
        }
    }
}
