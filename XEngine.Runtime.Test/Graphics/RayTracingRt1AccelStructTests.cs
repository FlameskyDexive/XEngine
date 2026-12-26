// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;

using XEngine.Runtime.Backends.D3D12;
using XEngine.Runtime.Backends.Vulkan;
using XEngine.Runtime.RHI;
using XEngine.Runtime.RHI.Shaders;
using XEngine.Vector;
using Xunit;
using Xunit.Abstractions;

namespace XEngine.Runtime.Test.Rhi;

[Collection(ShaderCompilerEnvironmentCollection.Name)]
public sealed class RayTracingRt1AccelStructTests
{
    private readonly ITestOutputHelper _output;

    public RayTracingRt1AccelStructTests(ITestOutputHelper output) => _output = output;

    private const int ImageSize = 64;

    private const string HardwareRayQueryTriangleHlsl = """
        RaytracingAccelerationStructure _SceneAS : register(t0);
        RWTexture2D<float4> _OutTex : register(u0);

        [numthreads(8, 8, 1)]
        void main(uint3 tid : SV_DispatchThreadID)
        {
            if (tid.x >= 64u || tid.y >= 64u)
                return;

            float2 uv = (float2(tid.xy) + 0.5) / 64.0;
            float2 ndc = uv * 2.0 - 1.0;

            RayDesc ray;
            ray.Origin = float3(ndc.x, ndc.y, -2.0);
            ray.Direction = float3(0.0, 0.0, 1.0);
            ray.TMin = 0.001;
            ray.TMax = 10.0;

            RayQuery<RAY_FLAG_FORCE_OPAQUE> q;
            q.TraceRayInline(_SceneAS, RAY_FLAG_NONE, 0xFF, ray);
            q.Proceed();

            if (q.CommittedStatus() == COMMITTED_TRIANGLE_HIT)
            {
                float2 bary = q.CommittedTriangleBarycentrics();
                float w = saturate(1.0 - bary.x - bary.y);
                _OutTex[tid.xy] = float4(w, bary.x, bary.y, 1.0);
            }
            else
            {
                _OutTex[tid.xy] = float4(0.08, 0.12, 0.24, 1.0);
            }
        }
        """;

    [Fact]
    public void RayTracingInstanceDesc_Has64ByteAbi_AndPacksRowMajor3x4Transform()
    {
        Assert.Equal(64, Marshal.SizeOf<RayTracingInstanceDesc>());

        Float4x4 trs = Float4x4.CreateTRS(
            new Float3(3.5f, -2.0f, 7.25f),
            Quaternion.Identity,
            new Float3(2.0f, 3.0f, 4.0f));
        RayTracingInstanceDesc desc = RayTracingInstanceDesc.Create(
            in trs,
            blasHandle: 42u,
            instanceId: 0x12345u,
            mask: 0xAB,
            sbtOffset: 7u,
            flags: RayTracingInstanceFlags.TriangleCullDisable | RayTracingInstanceFlags.ForceOpaque);

        Assert.Equal(new Float4(2f, 0f, 0f, 3.5f), desc.TransformRow0);
        Assert.Equal(new Float4(0f, 3f, 0f, -2.0f), desc.TransformRow1);
        Assert.Equal(new Float4(0f, 0f, 4f, 7.25f), desc.TransformRow2);
        Assert.Equal(0x12345u, desc.InstanceID);
        Assert.Equal((byte)0xAB, desc.InstanceMask);
        Assert.Equal(7u, desc.ShaderBindingTableOffset);
        Assert.Equal(RayTracingInstanceFlags.TriangleCullDisable | RayTracingInstanceFlags.ForceOpaque, desc.Flags);
        Assert.Equal(42u, desc.BlasHandle);
    }

    [Fact]
    public void RayTracingCommandLayout_SkipsAllFiveOpcodesWithoutDesync()
    {
        using var blas = new GraphicsAccelerationStructure(AccelerationStructureLevel.BottomLevel, AccelerationStructureBuildFlags.PreferFastTrace, submitCreate: false);
        using var tlas = new GraphicsAccelerationStructure(AccelerationStructureLevel.TopLevel, AccelerationStructureBuildFlags.AllowUpdate, submitCreate: false);
        using var cmd = Graphics.GetCommandBuffer();
        cmd.EncodeCreateAccelerationStructure(blas);
        cmd.BuildBottomLevelAS(blas, Array.Empty<RayTracingTriangleGeometryDesc>(), isUpdate: false);
        cmd.EncodeCreateAccelerationStructure(tlas);
        cmd.BuildTopLevelAS(tlas, Array.Empty<RayTracingInstanceDesc>(), isUpdate: true);
        cmd.SetAccelerationStructure("_SceneAS", tlas);
        cmd.EncodeDisposeAccelerationStructure(tlas);
        cmd.EncodeDisposeAccelerationStructure(blas);

        // Execute against NullGraphicsDevice or decode stream manually via ComputeCommandLayout.TrySkip
        ReadOnlySpan<byte> stream = cmd._stream.AsSpan(0, cmd._streamPos);
        int pos = 0;
        int opCount = 0;
        while (pos < stream.Length)
        {
            CommandOpcode op = (CommandOpcode)MemoryMarshal.Read<ushort>(stream.Slice(pos));
            pos += sizeof(ushort);
            Assert.True(ComputeCommandLayout.TrySkip(op, stream, ref pos, cmd._objects), $"Failed to skip opcode {op}");
            opCount++;
        }
        Assert.Equal(7, opCount);
        Assert.Equal(stream.Length, pos);
    }

    [Fact]
    public void HardwareRayQuery_D3D12AndVulkan_BuildBlasTlas_AndMatchPixelForPixel()
    {
        byte[]? d3d12Identity = null;
        byte[]? d3d12Shifted = null;
        byte[]? vulkanIdentity = null;
        byte[]? vulkanShifted = null;

        if (OperatingSystem.IsWindows())
        {
            using D3D12GraphicsDevice? d3d12 = TryCreateD3D12Device();
            if (d3d12 != null && d3d12.Capabilities.SupportsInlineRayTracing)
            {
                (d3d12Identity, d3d12Shifted) = RunHardwareRayQueryTriangleTest(
                    d3d12,
                    GraphicsBackend.Direct3D12,
                    ShaderBytecodeFormat.Dxil,
                    (dev, tex) => dev.ReadTexture2D(dev.Textures[tex.Handle].Resource!, ImageSize, ImageSize, 4, dev.Textures[tex.Handle].State));
                VerifyTriangleRender("D3D12", d3d12Identity, expectedShiftX: 0f);
                VerifyTriangleRender("D3D12(Shifted)", d3d12Shifted, expectedShiftX: 0.35f);
            }
            else
            {
                _output.WriteLine("D3D12 inline ray tracing unavailable on this host.");
            }
        }

        using VulkanGraphicsDevice? vulkan = TryCreateVulkanDevice();
        if (vulkan != null && vulkan.Capabilities.SupportsInlineRayTracing)
        {
            (vulkanIdentity, vulkanShifted) = RunHardwareRayQueryTriangleTest(
                vulkan,
                GraphicsBackend.Vulkan,
                ShaderBytecodeFormat.SpirV,
                (dev, tex) => dev.ReadTexture2D(dev.Images[tex.Handle], 4));
            VerifyTriangleRender("Vulkan", vulkanIdentity, expectedShiftX: 0f);
            VerifyTriangleRender("Vulkan(Shifted)", vulkanShifted, expectedShiftX: 0.35f);
        }
        else
        {
            _output.WriteLine("Vulkan inline ray tracing unavailable on this host.");
        }

        if (d3d12Identity != null && vulkanIdentity != null)
        {
            int maxDiff = 0;
            for (int i = 0; i < d3d12Identity.Length; i++)
                maxDiff = Math.Max(maxDiff, Math.Abs(d3d12Identity[i] - vulkanIdentity[i]));
            _output.WriteLine($"D3D12 DXR 1.1 vs Vulkan VK_KHR_ray_query max channel diff = {maxDiff}/255 across {ImageSize * ImageSize} pixels.");
            Assert.True(maxDiff <= 2, $"D3D12 and Vulkan RayQuery outputs diverged by {maxDiff}/255.");

            SaveEvidenceTripletPng(d3d12Identity, vulkanIdentity, d3d12Shifted!);
        }
    }

    private (byte[] IdentityPixels, byte[] ShiftedPixels) RunHardwareRayQueryTriangleTest<TDevice>(
        TDevice device,
        GraphicsBackend backend,
        ShaderBytecodeFormat format,
        Func<TDevice, GraphicsTexture, byte[]> readback) where TDevice : IGraphicsDevice
    {
        var compiler = new RuntimeSlangShaderCompiler();
        ShaderCompileResult compiled = compiler.Compile(new ShaderCompileRequest
        {
            TargetBackend = backend,
            Language = ShaderLanguage.Hlsl,
            VertexSource = string.Empty,
            FragmentSource = string.Empty,
            ComputeSource = HardwareRayQueryTriangleHlsl,
            RequiresRayQuery = true,
            ShaderName = "Test/RT1HardwareRayQuery",
            PassName = "Trace",
        });
        Assert.True(compiled.Success, compiled.ErrorMessage);

        var variant = new ShaderVariant(new CompiledShaderBytecode(
            ShaderLanguage.Hlsl,
            format,
            [],
            [],
            compiled.BindingLayout,
            computeBytecode: compiled.ComputeBytecode,
            computeThreadsX: compiled.ComputeThreadsX,
            computeThreadsY: compiled.ComputeThreadsY,
            computeThreadsZ: compiled.ComputeThreadsZ));

        // Triangle centered near origin: v0=(-0.6, -0.5, 0), v1=(0.6, -0.5, 0), v2=(0.0, 0.7, 0)
        Float3[] vertices =
        [
            new Float3(-0.6f, -0.5f, 0.0f),
            new Float3( 0.6f, -0.5f, 0.0f),
            new Float3( 0.0f,  0.7f, 0.0f),
        ];
        uint[] indices = [0u, 1u, 2u];

        using var vb = new GraphicsBuffer(BufferType.VertexBuffer, MemoryMarshal.AsBytes(vertices.AsSpan()), dynamic: false);
        using var ib = new GraphicsBuffer(BufferType.ElementsBuffer, MemoryMarshal.AsBytes(indices.AsSpan()), dynamic: false);
        using var outTex = new GraphicsTexture(TextureType.Texture2D, TextureImageFormat.Color4b, 1, enableRandomWrite: true);
        using var blas = new GraphicsAccelerationStructure(AccelerationStructureLevel.BottomLevel, AccelerationStructureBuildFlags.PreferFastTrace, submitCreate: false);
        using var tlas = new GraphicsAccelerationStructure(AccelerationStructureLevel.TopLevel, AccelerationStructureBuildFlags.PreferFastTrace, submitCreate: false);

        var geomDesc = new[]
        {
            new RayTracingTriangleGeometryDesc
            {
                VertexBuffer = vb,
                VertexByteOffset = 0,
                VertexCount = 3,
                VertexStride = (uint)Marshal.SizeOf<Float3>(),
                IndexBuffer = ib,
                IndexByteOffset = 0,
                IndexCount = 3,
                Index32Bit = true,
                Flags = RayTracingGeometryFlags.Opaque,
            },
        };

        // Pass 1: Build BLAS + Identity TLAS + Trace
        using (var cmd = Graphics.GetCommandBuffer("rt1-build-and-trace-identity"))
        {
            cmd.EncodeCreateBuffer(vb, dynamic: false, MemoryMarshal.AsBytes(vertices.AsSpan()));
            cmd.EncodeCreateBuffer(ib, dynamic: false, MemoryMarshal.AsBytes(indices.AsSpan()));
            cmd.EncodeCreateTexture(outTex);
            cmd.EncodeAllocateTexture2D(outTex, 0, ImageSize, ImageSize, 0, ReadOnlySpan<byte>.Empty);
            cmd.EncodeCreateAccelerationStructure(blas);
            cmd.EncodeCreateAccelerationStructure(tlas);
            cmd.BuildBottomLevelAS(blas, geomDesc, isUpdate: false);
            cmd.ResourceBarrier(GpuBarrierKind.AccelStructBuildToTrace, blas);
            device.Execute(cmd, wait: true);
        }

        Assert.NotEqual(0u, blas.Handle);
        Assert.True(blas.ResultSizeBytes >= 256ul, $"{backend} BLAS ResultSizeBytes was {blas.ResultSizeBytes}");

        Float4x4 identity = Float4x4.Identity;
        RayTracingInstanceDesc[] idInstances = [RayTracingInstanceDesc.Create(in identity, blas, instanceId: 1, mask: 0xFF)];
        using (var cmd = Graphics.GetCommandBuffer("rt1-tlas-identity-trace"))
        {
            cmd.BuildTopLevelAS(tlas, idInstances, isUpdate: false);
            cmd.ResourceBarrier(GpuBarrierKind.AccelStructBuildToTrace, tlas);
            cmd.SetComputeShader(variant);
            cmd.SetAccelerationStructure("_SceneAS", tlas);
            cmd.SetStorageTexture("_OutTex", outTex);
            cmd.DispatchCompute(ImageSize / 8, ImageSize / 8, 1);
            cmd.ResourceBarrier(GpuBarrierKind.ComputeWriteToSample, outTex);
            device.Execute(cmd, wait: true);
        }
        Assert.True(tlas.ResultSizeBytes >= 256ul, $"{backend} TLAS ResultSizeBytes was {tlas.ResultSizeBytes}");
        byte[] identityPixels = readback(device, outTex);

        // Pass 2: Move instance via TLAS rebuild (reusing resident BLAS)
        Float4x4 shifted = Float4x4.CreateTranslation(new Float3(0.35f, 0.0f, 0.0f));
        RayTracingInstanceDesc[] shiftedInstances = [RayTracingInstanceDesc.Create(in shifted, blas, instanceId: 1, mask: 0xFF)];
        using (var cmd = Graphics.GetCommandBuffer("rt1-tlas-shifted-trace"))
        {
            cmd.BuildTopLevelAS(tlas, shiftedInstances, isUpdate: false);
            cmd.ResourceBarrier(GpuBarrierKind.AccelStructBuildToTrace, tlas);
            cmd.SetComputeShader(variant);
            cmd.SetAccelerationStructure("_SceneAS", tlas);
            cmd.SetStorageTexture("_OutTex", outTex);
            cmd.DispatchCompute(ImageSize / 8, ImageSize / 8, 1);
            cmd.ResourceBarrier(GpuBarrierKind.ComputeWriteToSample, outTex);
            device.Execute(cmd, wait: true);
        }
        byte[] shiftedPixels = readback(device, outTex);

        using (var cleanup = Graphics.GetCommandBuffer("rt1-cleanup"))
        {
            cleanup.EncodeDisposeAccelerationStructure(tlas);
            cleanup.EncodeDisposeAccelerationStructure(blas);
            device.Execute(cleanup, wait: true);
        }

        _output.WriteLine($"[{backend}] BLAS={blas.ResultSizeBytes} B, TLAS={tlas.ResultSizeBytes} B — both identity & shifted hardware RayQuery traces completed.");
        return (identityPixels, shiftedPixels);
    }

    private void VerifyTriangleRender(string label, byte[] pixels, float expectedShiftX)
    {
        Assert.Equal(ImageSize * ImageSize * 4, pixels.Length);

        // Miss corner (2, 2): ndc = (-0.92, -0.92), far outside triangle
        int cornerOff = (2 * ImageSize + 2) * 4;
        Assert.InRange(pixels[cornerOff + 0], 18, 23); // 0.08 * 255 = 20
        Assert.InRange(pixels[cornerOff + 1], 28, 33); // 0.12 * 255 = 31
        Assert.InRange(pixels[cornerOff + 2], 58, 64); // 0.24 * 255 = 61
        Assert.Equal(255, pixels[cornerOff + 3]);

        // Hit centroid check
        int hitCount = 0;
        double sumX = 0;
        double sumY = 0;
        for (int y = 0; y < ImageSize; y++)
        {
            for (int x = 0; x < ImageSize; x++)
            {
                int off = (y * ImageSize + x) * 4;
                bool isBackground = Math.Abs(pixels[off] - 20) <= 2
                    && Math.Abs(pixels[off + 1] - 31) <= 2
                    && Math.Abs(pixels[off + 2] - 61) <= 2;
                if (!isBackground)
                {
                    hitCount++;
                    sumX += ((x + 0.5) / ImageSize) * 2.0 - 1.0;
                    sumY += ((y + 0.5) / ImageSize) * 2.0 - 1.0;

                    // Barycentric sum r + g + b == 1.0 -> ~255
                    int sumRgb = pixels[off] + pixels[off + 1] + pixels[off + 2];
                    Assert.InRange(sumRgb, 250, 260);
                }
            }
        }

        // Analytical triangle area = 0.5 * 1.2 * 1.2 = 0.72 out of 4.0 NDC area -> 18% of 4096 = ~737 pixels
        Assert.InRange(hitCount, 680, 800);
        double avgX = sumX / hitCount;
        double avgY = sumY / hitCount;
        // Analytical triangle centroid = (0 + shiftX, (-0.5 - 0.5 + 0.7)/3 = -0.1)
        Assert.InRange(avgX, expectedShiftX - 0.04, expectedShiftX + 0.04);
        Assert.InRange(avgY, -0.14, -0.06);
        _output.WriteLine($"[{label}] hits={hitCount}, centroid=({avgX:F3}, {avgY:F3}) expected=({expectedShiftX:F3}, -0.100)");
    }

    private static void SaveEvidenceTripletPng(byte[] left, byte[] mid, byte[] right)
    {
        try
        {
            string? repoRoot = FindRepoRoot();
            if (repoRoot == null) return;
            string dir = Path.Combine(repoRoot, "docs", "superpowers", "evidence", "raytracing");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "rt1-hardware-rayquery-d3d12-vulkan.png");

            const int scale = 4;
            int panelW = ImageSize * scale;
            int outW = panelW * 3 + 8;
            int outH = ImageSize * scale;
            byte[] rgba = new byte[outW * outH * 4];
            byte[][] panels = [left, mid, right];
            for (int p = 0; p < 3; p++)
            {
                int xOffset = p * (panelW + 4);
                byte[] src = panels[p];
                for (int y = 0; y < ImageSize; y++)
                {
                    // Flip Y for top-down PNG readability
                    int srcY = ImageSize - 1 - y;
                    for (int x = 0; x < ImageSize; x++)
                    {
                        int sOff = (srcY * ImageSize + x) * 4;
                        for (int sy = 0; sy < scale; sy++)
                        {
                            for (int sx = 0; sx < scale; sx++)
                            {
                                int dx = xOffset + x * scale + sx;
                                int dy = y * scale + sy;
                                int dOff = (dy * outW + dx) * 4;
                                rgba[dOff + 0] = src[sOff + 0];
                                rgba[dOff + 1] = src[sOff + 1];
                                rgba[dOff + 2] = src[sOff + 2];
                                rgba[dOff + 3] = 255;
                            }
                        }
                    }
                }
            }
            WriteRgbaPng(path, outW, outH, rgba);
        }
        catch { }
    }

    private static string? FindRepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "XEngine.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return null;
    }

    internal static void WriteRgbaPng(string path, int width, int height, byte[] rgba)
    {
        using var fs = File.Create(path);
        fs.Write([137, 80, 78, 71, 13, 10, 26, 10]);

        byte[] ihdr = new byte[13];
        WriteBE(ihdr, 0, (uint)width);
        WriteBE(ihdr, 4, (uint)height);
        ihdr[8] = 8; // bit depth
        ihdr[9] = 6; // RGBA
        WriteChunk(fs, "IHDR", ihdr);

        byte[] raw = new byte[height * (1 + width * 4)];
        for (int y = 0; y < height; y++)
        {
            int rowStart = y * (1 + width * 4);
            raw[rowStart] = 0;
            Buffer.BlockCopy(rgba, y * width * 4, raw, rowStart + 1, width * 4);
        }

        using var ms = new MemoryStream();
        using (var zlib = new ZLibStream(ms, CompressionLevel.Fastest, leaveOpen: true))
            zlib.Write(raw, 0, raw.Length);
        WriteChunk(fs, "IDAT", ms.ToArray());
        WriteChunk(fs, "IEND", Array.Empty<byte>());
    }

    private static void WriteChunk(Stream stream, string type, byte[] data)
    {
        byte[] len = new byte[4];
        WriteBE(len, 0, (uint)data.Length);
        stream.Write(len);
        byte[] typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        stream.Write(typeBytes);
        if (data.Length > 0) stream.Write(data);
        uint crc = Crc32(typeBytes, data);
        byte[] crcBytes = new byte[4];
        WriteBE(crcBytes, 0, crc);
        stream.Write(crcBytes);
    }

    private static void WriteBE(byte[] buf, int offset, uint value)
    {
        buf[offset + 0] = (byte)(value >> 24);
        buf[offset + 1] = (byte)(value >> 16);
        buf[offset + 2] = (byte)(value >> 8);
        buf[offset + 3] = (byte)value;
    }

    private static uint Crc32(byte[] a, byte[] b)
    {
        uint crc = 0xFFFF_FFFFu;
        crc = UpdateCrc(crc, a);
        crc = UpdateCrc(crc, b);
        return crc ^ 0xFFFF_FFFFu;
    }

    private static uint UpdateCrc(uint crc, byte[] data)
    {
        for (int i = 0; i < data.Length; i++)
        {
            crc ^= data[i];
            for (int k = 0; k < 8; k++)
                crc = (crc & 1u) != 0 ? (crc >> 1) ^ 0xEDB8_8320u : (crc >> 1);
        }
        return crc;
    }

    private static D3D12GraphicsDevice? TryCreateD3D12Device()
    {
        try
        {
            var device = new D3D12GraphicsDevice(new GraphicsDeviceOptions());
            device.Initialize(null);
            return device;
        }
        catch { return null; }
    }

    private static VulkanGraphicsDevice? TryCreateVulkanDevice()
    {
        try
        {
            var device = new VulkanGraphicsDevice(new GraphicsDeviceOptions());
            device.Initialize(null);
            return device;
        }
        catch { return null; }
    }
}
