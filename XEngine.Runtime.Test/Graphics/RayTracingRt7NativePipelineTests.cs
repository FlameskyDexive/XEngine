// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;

using XEngine.Runtime;
using XEngine.Runtime.Backends.D3D12;
using XEngine.Runtime.Backends.Vulkan;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Runtime.RHI.Shaders;
using XEngine.Vector;

using Xunit;
using Xunit.Abstractions;

namespace XEngine.Runtime.Test.Rhi;

/// <summary>
/// RT-7 acceptance tests for the native hardware ray-tracing pipeline:
/// Slang multi-entry library compilation (DXIL <c>lib_6_5</c> &amp; SPIR-V <c>SPV_KHR_ray_tracing</c>),
/// aligned Shader Binding Table (RayGen + 2 Miss shaders + 2 per-instance HitGroups),
/// recursive hardware <c>TraceRay</c> (mirror reflection -> diffuse hit -> shadow ray -> MissShadow),
/// command-stream skip-table safety, and pixel-for-pixel D3D12 DXR vs Vulkan <c>VK_KHR_ray_tracing_pipeline</c> parity.
/// </summary>
public sealed class RayTracingRt7NativePipelineTests
{
    private const uint Size = 128;

    private readonly ITestOutputHelper _output;

    public RayTracingRt7NativePipelineTests(ITestOutputHelper output) => _output = output;

    // Single-source multi-stage HLSL ray-tracing library:
    //   - RayGen (primary pinhole camera rays)
    //   - MissPrimary (index 0: sky gradient)
    //   - MissShadow  (index 1: unoccluded sun visibility)
    //   - HitGroupMirror  (SBT slot 0: recursive TraceRay chrome-gold mirror cube)
    //   - HitGroupDiffuse (SBT slot 1: diffuse shaded coral box + checkerboard floor with hardware shadow rays)
    private const string NativeRayTracingLibraryHlsl = """
        RaytracingAccelerationStructure _Scene : register(t0);
        RWTexture2D<float4> _OutColor          : register(u0);

        struct PrimaryPayload
        {
            float3 Color;
            uint Depth;
        };

        struct ShadowPayload
        {
            float Visible;
        };

        float3 ComputeFaceNormal(uint primIdx, float3 rayDir)
        {
            // Cube has 6 faces x 2 tris: +Z, -Z, +X, -X, +Y, -Y (faces 0..5).
            uint face = primIdx / 2u;
            float3 n = float3(0.0, 1.0, 0.0);
            if (face == 0u) n = float3(0.0, 0.0, 1.0);
            else if (face == 1u) n = float3(0.0, 0.0, -1.0);
            else if (face == 2u) n = float3(1.0, 0.0, 0.0);
            else if (face == 3u) n = float3(-1.0, 0.0, 0.0);
            else if (face == 4u) n = float3(0.0, 1.0, 0.0);
            else n = float3(0.0, -1.0, 0.0);

            float3x4 o2w = ObjectToWorld3x4();
            float3 wn = normalize(float3(
                o2w[0].x * n.x + o2w[0].y * n.y + o2w[0].z * n.z,
                o2w[1].x * n.x + o2w[1].y * n.y + o2w[1].z * n.z,
                o2w[2].x * n.x + o2w[2].y * n.y + o2w[2].z * n.z));
            return dot(wn, rayDir) > 0.0 ? -wn : wn;
        }

        [shader("raygeneration")]
        void RayGen()
        {
            uint3 idx = DispatchRaysIndex();
            uint3 dim = DispatchRaysDimensions();
            float2 uv = (float2(idx.xy) + 0.5) / float2(dim.xy);
            float2 ndc = float2(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0);

            float3 eye = float3(0.0, 1.15, 3.35);
            float3 fwd = normalize(float3(0.0, -0.22, -1.0));
            float3 right = normalize(cross(fwd, float3(0.0, 1.0, 0.0)));
            float3 up = normalize(cross(right, fwd));

            RayDesc ray;
            ray.Origin = eye;
            ray.Direction = normalize(fwd + right * (ndc.x * 0.58) + up * (ndc.y * 0.58));
            ray.TMin = 0.001;
            ray.TMax = 100.0;

            PrimaryPayload payload;
            payload.Color = float3(0.0, 0.0, 0.0);
            payload.Depth = 0u;

            TraceRay(_Scene, RAY_FLAG_NONE, 0xFFu, 0u, 1u, 0u, ray, payload);
            _OutColor[idx.xy] = float4(payload.Color, 1.0);
        }

        [shader("miss")]
        void MissPrimary(inout PrimaryPayload payload)
        {
            float3 d = normalize(WorldRayDirection());
            float t = saturate(d.y * 0.5 + 0.5);
            float3 horizon = float3(0.75, 0.84, 0.96);
            float3 zenith  = float3(0.14, 0.34, 0.72);
            payload.Color = lerp(horizon, zenith, pow(t, 0.7));
        }

        [shader("miss")]
        void MissShadow(inout ShadowPayload payload)
        {
            payload.Visible = 1.0;
        }

        [shader("closesthit")]
        void ClosestHitDiffuse(inout PrimaryPayload payload, in BuiltInTriangleIntersectionAttributes attr)
        {
            float3 hitPos = WorldRayOrigin() + WorldRayDirection() * RayTCurrent();
            float3 N = ComputeFaceNormal(PrimitiveIndex(), WorldRayDirection());
            uint instId = InstanceID();

            float3 albedo;
            if (instId == 2u)
            {
                // Procedural checkerboard ground plane
                int cx = (int)floor(hitPos.x * 2.0);
                int cz = (int)floor(hitPos.z * 2.0);
                bool even = ((cx + cz) & 1) == 0;
                albedo = even ? float3(0.84, 0.84, 0.82) : float3(0.24, 0.28, 0.34);
            }
            else
            {
                // Vivid coral-red box with subtle barycentric accent
                albedo = float3(0.90, 0.24, 0.18) + float3(0.04, 0.08, 0.02) * attr.barycentrics.x;
            }

            float3 sunDir = normalize(float3(0.55, 0.85, 0.40));
            float ndotl = max(dot(N, sunDir), 0.0);
            float vis = 0.0;
            if (ndotl > 0.0 && payload.Depth < 2u)
            {
                RayDesc sRay;
                sRay.Origin = hitPos + N * 0.004;
                sRay.Direction = sunDir;
                sRay.TMin = 0.001;
                sRay.TMax = 50.0;

                ShadowPayload sp;
                sp.Visible = 0.0;
                TraceRay(
                    _Scene,
                    RAY_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH | RAY_FLAG_SKIP_CLOSEST_HIT_SHADER,
                    0xFFu,
                    0u,
                    1u,
                    1u, // MissShadow at SBT miss index 1!
                    sRay,
                    sp);
                vis = sp.Visible;
            }

            float3 ambient = float3(0.18, 0.22, 0.30);
            float3 direct = float3(1.15, 1.08, 0.96) * (ndotl * vis);
            payload.Color = albedo * (ambient + direct);
        }

        [shader("closesthit")]
        void ClosestHitMirror(inout PrimaryPayload payload, in BuiltInTriangleIntersectionAttributes attr)
        {
            float3 hitPos = WorldRayOrigin() + WorldRayDirection() * RayTCurrent();
            float3 V = -WorldRayDirection();
            float3 N = ComputeFaceNormal(PrimitiveIndex(), WorldRayDirection());
            float3 R = reflect(-V, N);

            float3 reflColor = float3(0.2, 0.3, 0.4);
            if (payload.Depth < 2u)
            {
                RayDesc rRay;
                rRay.Origin = hitPos + N * 0.004;
                rRay.Direction = R;
                rRay.TMin = 0.001;
                rRay.TMax = 100.0;

                PrimaryPayload rp;
                rp.Color = float3(0.0, 0.0, 0.0);
                rp.Depth = payload.Depth + 1u;
                TraceRay(_Scene, RAY_FLAG_NONE, 0xFFu, 0u, 1u, 0u, rRay, rp);
                reflColor = rp.Color;
            }

            // Polished gold-chrome Fresnel tint
            float fresnel = 0.65 + 0.35 * pow(saturate(1.0 - max(dot(N, V), 0.0)), 4.0);
            float3 tint = float3(0.96, 0.86, 0.62);
            payload.Color = reflColor * tint * fresnel;
        }
        """;

    [Fact]
    public void RayTracingPipelineOpcodes_SkipCleanly_OnNonRtBackends()
    {
        var desc = new RayTracingPipelineDesc
        {
            Name = "DummyPipeline",
            Format = ShaderBytecodeFormat.Dxil,
            LibraryBytecode = new byte[] { 1, 2, 3, 4 },
            BindingLayout = new ShaderBindingLayout(),
            RayGenEntryPoint = "RayGen",
            MissEntryPoints = new[] { "MissPrimary" },
            HitGroups = new[] { new RayTracingHitGroupDesc("HitGroup0", "ClosestHit0") },
            MaxPayloadSizeBytes = 32,
            MaxAttributeSizeBytes = 8,
            MaxRecursionDepth = 2,
        };
        var dummyPipe = new GraphicsRayTracingPipeline(desc, ownerDevice: null);

        using var cmd = Graphics.GetCommandBuffer();
        cmd.EncodeCreateRayTracingPipeline(dummyPipe);
        cmd.DispatchRays(dummyPipe, 128, 128, 1, missShaderIndex: 0);
        cmd.EncodeDisposeRayTracingPipeline(dummyPipe);

        ReadOnlySpan<byte> stream = cmd._stream.AsSpan(0, cmd._streamPos);
        var objects = cmd._objects;
        int pos = 0;
        int skipped = 0;
        while (pos < stream.Length)
        {
            var op = (CommandOpcode)MemoryMarshal.Read<ushort>(stream.Slice(pos));
            pos += sizeof(ushort);
            Assert.True(ComputeCommandLayout.TrySkip(op, stream, ref pos, objects),
                $"Expected ComputeCommandLayout.TrySkip to handle {op}.");
            skipped++;
        }
        Assert.Equal(3, skipped);
        Assert.Equal(stream.Length, pos);
    }

    [Fact]
    public void NativeRayTracingPipeline_DispatchRays_MultiHitGroup_And_Recursion_ParityAcrossD3D12AndVulkan()
    {
        if (!OperatingSystem.IsWindows())
            return;

        Float4[]? d3d12Pixels = null;
        Float4[]? vulkanPixels = null;

        // 1) D3D12 DXR (ID3D12Device5.CreateStateObject + ID3D12GraphicsCommandList4.DispatchRays)
        using (var device = new D3D12GraphicsDevice(new GraphicsDeviceOptions { EnableValidation = false }))
        {
            device.Initialize(null);
            if (RayTracingShader.IsSupported(device))
            {
                d3d12Pixels = RunNativePipelineScene(device, (dev, tex) =>
                {
                    var d = (D3D12GraphicsDevice)dev;
                    var res = d.Textures[tex.Handle];
                    return d.ReadTexture2D(res.Resource!, Size, Size, 16, res.State);
                });
                ValidateRenderedScene("D3D12 DXR", d3d12Pixels);
            }
            else
            {
                _output.WriteLine($"[RT-7] Skipping D3D12 DXR pipeline test (tier={device.Capabilities.RayTracing.Tier}).");
            }
        }

        // 2) Vulkan VK_KHR_ray_tracing_pipeline (vkCreateRayTracingPipelinesKHR + vkCmdTraceRaysKHR)
        using (var device = new VulkanGraphicsDevice(new GraphicsDeviceOptions { EnableValidation = false }))
        {
            device.Initialize(null);
            if (RayTracingShader.IsSupported(device))
            {
                vulkanPixels = RunNativePipelineScene(device, (dev, tex) =>
                {
                    var d = (VulkanGraphicsDevice)dev;
                    return d.ReadTexture2D(d.Images[tex.Handle], 16);
                });
                ValidateRenderedScene("Vulkan KHR RT Pipeline", vulkanPixels);
            }
            else
            {
                _output.WriteLine($"[RT-7] Skipping Vulkan RT pipeline test (tier={device.Capabilities.RayTracing.Tier}).");
            }
        }

        // On hardware supporting FullPipeline (e.g. Intel Arc 140T), BOTH backends MUST run and match pixel-for-pixel!
        if (d3d12Pixels != null && vulkanPixels != null)
        {
            float maxChannelDiff = 0f;
            double meanDiff = 0;
            for (int i = 0; i < d3d12Pixels.Length; i++)
            {
                float dr = MathF.Abs(d3d12Pixels[i].X - vulkanPixels[i].X);
                float dg = MathF.Abs(d3d12Pixels[i].Y - vulkanPixels[i].Y);
                float db = MathF.Abs(d3d12Pixels[i].Z - vulkanPixels[i].Z);
                maxChannelDiff = Math.Max(maxChannelDiff, Math.Max(dr, Math.Max(dg, db)));
                meanDiff += (dr + dg + db) / 3.0;
            }
            meanDiff /= d3d12Pixels.Length;
            _output.WriteLine($"[RT-7] D3D12 DXR vs Vulkan VK_KHR_ray_tracing_pipeline parity: meanDiff={meanDiff:F6} maxChannelDiff={maxChannelDiff:F6}");
            Assert.True(meanDiff < 0.002, $"D3D12 DXR vs Vulkan RT pipeline diverged: meanDiff={meanDiff:F6}");

            // Save 3-panel visual acceptance strip: [D3D12 DXR | Vulkan VK_KHR_rt_pipeline | 10x Amplified Diff]
            string evidenceDir = Path.Combine(FindRepoRoot(), "docs", "superpowers", "evidence", "raytracing");
            Directory.CreateDirectory(evidenceDir);
            string pngPath = Path.Combine(evidenceDir, "rt7-native-dispatchrays-d3d12-vulkan.png");

            byte[] pD3d12 = LinearToSrgbRgba8(d3d12Pixels);
            byte[] pVulkan = LinearToSrgbRgba8(vulkanPixels);
            byte[] pDiff = ComputeAmplifiedDiffRgba8(d3d12Pixels, vulkanPixels, gain: 10f);
            SaveSideBySidePng(pngPath, (int)Size, (int)Size, pD3d12, pVulkan, pDiff);
            _output.WriteLine($"[RT-7] Saved visual acceptance evidence -> {pngPath}");
            Assert.True(File.Exists(pngPath) && new FileInfo(pngPath).Length > 1024);
        }
    }

    private Float4[] RunNativePipelineScene(
        IGraphicsDevice device,
        Func<IGraphicsDevice, GraphicsTexture, byte[]> readTextureRgba32F)
    {
        using RayTracingShader rtShader = RayTracingShader.CreateFromSource(
            name: "Rt7NativeShowcase",
            hlslSource: NativeRayTracingLibraryHlsl,
            rayGenEntryPoint: "RayGen",
            missEntryPoints: new[] { "MissPrimary", "MissShadow" },
            hitGroups: new[]
            {
                new RayTracingHitGroupDesc("HitGroupMirror", "ClosestHitMirror"),
                new RayTracingHitGroupDesc("HitGroupDiffuse", "ClosestHitDiffuse"),
            },
            maxPayloadSizeBytes: 32,
            maxAttributeSizeBytes: 8,
            maxRecursionDepth: 3,
            device: device);

        Assert.NotEqual(0u, rtShader.Pipeline.Handle);

        CreateUnitCube(out Float3[] cubePos, out uint[] cubeIdx);
        uint vbBytes = (uint)(cubePos.Length * Marshal.SizeOf<Float3>());
        uint ibBytes = (uint)(cubeIdx.Length * sizeof(uint));

        var vb = new GraphicsBuffer(BufferType.VertexBuffer, vbBytes, (uint)Marshal.SizeOf<Float3>(), device);
        var ib = new GraphicsBuffer(BufferType.ElementsBuffer, ibBytes, sizeof(uint), device);
        var blas = new GraphicsAccelerationStructure(AccelerationStructureLevel.BottomLevel, AccelerationStructureBuildFlags.PreferFastTrace, submitCreate: false);
        var tlas = new GraphicsAccelerationStructure(AccelerationStructureLevel.TopLevel, AccelerationStructureBuildFlags.PreferFastTrace, submitCreate: false);
        var outTex = new GraphicsTexture(TextureType.Texture2D, TextureImageFormat.Float4, 1, enableRandomWrite: true);

        try
        {
            using (var cmd = Graphics.GetCommandBuffer())
            {
                cmd.EncodeCreateBuffer(vb, dynamic: false, MemoryMarshal.AsBytes(cubePos.AsSpan()));
                cmd.EncodeCreateBuffer(ib, dynamic: false, MemoryMarshal.AsBytes(cubeIdx.AsSpan()));
                cmd.EncodeCreateTexture(outTex);
                cmd.EncodeAllocateTexture2D(outTex, 0, Size, Size, 0, ReadOnlySpan<byte>.Empty);

                cmd.EncodeCreateAccelerationStructure(blas);
                cmd.EncodeCreateAccelerationStructure(tlas);

                var geom = new RayTracingTriangleGeometryDesc
                {
                    VertexBuffer = vb,
                    VertexCount = (uint)cubePos.Length,
                    VertexStride = (uint)Marshal.SizeOf<Float3>(),
                    VertexByteOffset = 0,
                    IndexBuffer = ib,
                    IndexCount = (uint)cubeIdx.Length,
                    Index32Bit = true,
                    IndexByteOffset = 0,
                    Flags = RayTracingGeometryFlags.Opaque,
                };
                cmd.BuildBottomLevelAS(blas, new[] { geom }, isUpdate: false);

                // Instance 0: Left gold-chrome MIRROR cube (SBT HitGroup 0 -> HitGroupMirror)
                // Instance 1: Right vivid coral DIFFUSE cube (SBT HitGroup 1 -> HitGroupDiffuse)
                // Instance 2: Checkerboard floor slab (SBT HitGroup 1 -> HitGroupDiffuse)
                Float4x4 xform0 = CreateTrs(new Float3(-0.78f, 0.05f, -0.15f), new Float3(1.10f, 1.30f, 1.10f), yaw: 0.45f);
                Float4x4 xform1 = CreateTrs(new Float3(0.82f, -0.10f, 0.20f), new Float3(0.95f, 1.00f, 0.95f), yaw: -0.35f);
                Float4x4 xform2 = CreateTrs(new Float3(0.0f, -0.65f, 0.0f), new Float3(14.0f, 0.10f, 14.0f), yaw: 0.0f);
                var instances = new[]
                {
                    RayTracingInstanceDesc.Create(in xform0, blasHandle: 0u, instanceId: 0u, mask: 0xFF, sbtOffset: 0u, flags: RayTracingInstanceFlags.None),
                    RayTracingInstanceDesc.Create(in xform1, blasHandle: 0u, instanceId: 1u, mask: 0xFF, sbtOffset: 1u, flags: RayTracingInstanceFlags.None),
                    RayTracingInstanceDesc.Create(in xform2, blasHandle: 0u, instanceId: 2u, mask: 0xFF, sbtOffset: 1u, flags: RayTracingInstanceFlags.None),
                };
                cmd.BuildTopLevelAS(tlas, instances, new[] { blas, blas, blas }, isUpdate: false);

                rtShader.SetAccelerationStructure(cmd, "_Scene", tlas);
                rtShader.SetStorageTexture(cmd, "_OutColor", outTex);
                rtShader.Dispatch(cmd, Size, Size, 1u, missShaderIndex: 0u);
                cmd.ResourceBarrier(GpuBarrierKind.ComputeWriteToSample, outTex);

                device.Execute(cmd, wait: true);
            }

            byte[] raw = readTextureRgba32F(device, outTex);
            var pixels = new Float4[Size * Size];
            MemoryMarshal.Cast<byte, Float4>(raw).CopyTo(pixels);
            return pixels;
        }
        finally
        {
            using var clean = Graphics.GetCommandBuffer();
            if (outTex.Handle != 0) { clean.EncodeDisposeTexture(outTex); outTex.Handle = 0; }
            if (tlas.Handle != 0) { clean.EncodeDisposeAccelerationStructure(tlas); tlas.Handle = 0; }
            if (blas.Handle != 0) { clean.EncodeDisposeAccelerationStructure(blas); blas.Handle = 0; }
            if (ib.Handle != 0) { clean.EncodeDisposeBuffer(ib); ib.Handle = 0; }
            if (vb.Handle != 0) { clean.EncodeDisposeBuffer(vb); vb.Handle = 0; }
            device.Execute(clean, wait: true);
        }
    }

    private void ValidateRenderedScene(string label, Float4[] pixels)
    {
        // Top strip -> sky gradient (MissPrimary: blue > red)
        Float3 sky = AvgRegion(pixels, 40, 88, 2, 16);
        Assert.True(sky.Z > sky.X * 1.25f, $"[{label}] Expected blue sky from MissPrimary: {sky}");

        // Right coral box -> HitGroupDiffuse (red > green & red > blue)
        Float3 coralBox = AvgRegion(pixels, 82, 102, 58, 78);
        Assert.True(coralBox.X > coralBox.Y * 1.5f && coralBox.X > 0.35f,
            $"[{label}] Expected coral diffuse box from HitGroupDiffuse: {coralBox}");

        // Left mirror box -> HitGroupMirror recursive TraceRay (non-black, reflects sky/coral/floor!)
        Float3 mirrorBox = AvgRegion(pixels, 28, 48, 46, 74);
        Assert.True(mirrorBox.X + mirrorBox.Y + mirrorBox.Z > 0.4f,
            $"[{label}] Expected bright recursive reflection from HitGroupMirror: {mirrorBox}");

        // Verify hardware shadow ray contrast on checkerboard floor (shadowed area vs sunlit area).
        float minFloorLum = float.MaxValue, maxFloorLum = 0f;
        for (int y = 96; y < 120; y++)
        {
            for (int x = 10; x < 118; x++)
            {
                Float4 p = pixels[y * (int)Size + x];
                float lum = p.X * 0.2126f + p.Y * 0.7152f + p.Z * 0.0722f;
                if (lum < minFloorLum) minFloorLum = lum;
                if (lum > maxFloorLum) maxFloorLum = lum;
            }
        }
        Assert.True(maxFloorLum > minFloorLum * 3.0f,
            $"[{label}] Expected strong floor shadow + checker contrast: min={minFloorLum:F3}, max={maxFloorLum:F3}");

        _output.WriteLine($"[RT-7] {label} validated: sky=({sky.X:F2},{sky.Y:F2},{sky.Z:F2}) coral=({coralBox.X:F2},{coralBox.Y:F2},{coralBox.Z:F2}) mirror=({mirrorBox.X:F2},{mirrorBox.Y:F2},{mirrorBox.Z:F2}) floorLum=[{minFloorLum:F3}..{maxFloorLum:F3}]");
    }

    private static Float4x4 CreateTrs(Float3 pos, Float3 scale, float yaw)
    {
        float c = MathF.Cos(yaw), s = MathF.Sin(yaw);
        return new Float4x4(
            new Float4(c * scale.X, 0f, -s * scale.X, 0f),
            new Float4(0f, scale.Y, 0f, 0f),
            new Float4(s * scale.Z, 0f, c * scale.Z, 0f),
            new Float4(pos.X, pos.Y, pos.Z, 1f));
    }

    private static void CreateUnitCube(out Float3[] positions, out uint[] indices)
    {
        positions =
        [
            new(-0.5f, -0.5f,  0.5f), new( 0.5f, -0.5f,  0.5f), new( 0.5f,  0.5f,  0.5f), new(-0.5f,  0.5f,  0.5f),
            new( 0.5f, -0.5f, -0.5f), new(-0.5f, -0.5f, -0.5f), new(-0.5f,  0.5f, -0.5f), new( 0.5f,  0.5f, -0.5f),
            new( 0.5f, -0.5f,  0.5f), new( 0.5f, -0.5f, -0.5f), new( 0.5f,  0.5f, -0.5f), new( 0.5f,  0.5f,  0.5f),
            new(-0.5f, -0.5f, -0.5f), new(-0.5f, -0.5f,  0.5f), new(-0.5f,  0.5f,  0.5f), new(-0.5f,  0.5f, -0.5f),
            new(-0.5f,  0.5f,  0.5f), new( 0.5f,  0.5f,  0.5f), new( 0.5f,  0.5f, -0.5f), new(-0.5f,  0.5f, -0.5f),
            new(-0.5f, -0.5f, -0.5f), new( 0.5f, -0.5f, -0.5f), new( 0.5f, -0.5f,  0.5f), new(-0.5f, -0.5f,  0.5f),
        ];
        indices = new uint[36];
        for (uint f = 0; f < 6; f++)
        {
            uint v = f * 4, o = f * 6;
            indices[o] = v; indices[o + 1] = v + 1; indices[o + 2] = v + 2;
            indices[o + 3] = v; indices[o + 4] = v + 2; indices[o + 5] = v + 3;
        }
    }

    private static Float3 AvgRegion(Float4[] px, int x0, int x1, int y0, int y1)
    {
        double r = 0, g = 0, b = 0;
        int n = 0;
        for (int y = y0; y < y1; y++)
        {
            for (int x = x0; x < x1; x++)
            {
                Float4 p = px[y * (int)Size + x];
                r += p.X; g += p.Y; b += p.Z;
                n++;
            }
        }
        return n > 0 ? new Float3((float)(r / n), (float)(g / n), (float)(b / n)) : Float3.Zero;
    }

    private static byte[] LinearToSrgbRgba8(Float4[] pixels)
    {
        var rgba = new byte[pixels.Length * 4];
        for (int i = 0; i < pixels.Length; i++)
        {
            float r = Math.Clamp(pixels[i].X, 0f, 1f);
            float g = Math.Clamp(pixels[i].Y, 0f, 1f);
            float b = Math.Clamp(pixels[i].Z, 0f, 1f);
            rgba[i * 4 + 0] = (byte)Math.Clamp((int)(MathF.Pow(r, 1f / 2.2f) * 255f + 0.5f), 0, 255);
            rgba[i * 4 + 1] = (byte)Math.Clamp((int)(MathF.Pow(g, 1f / 2.2f) * 255f + 0.5f), 0, 255);
            rgba[i * 4 + 2] = (byte)Math.Clamp((int)(MathF.Pow(b, 1f / 2.2f) * 255f + 0.5f), 0, 255);
            rgba[i * 4 + 3] = 255;
        }
        return rgba;
    }

    private static byte[] ComputeAmplifiedDiffRgba8(Float4[] a, Float4[] b, float gain)
    {
        var rgba = new byte[a.Length * 4];
        for (int i = 0; i < a.Length; i++)
        {
            rgba[i * 4 + 0] = (byte)Math.Clamp((int)(MathF.Abs(a[i].X - b[i].X) * gain * 255f + 0.5f), 0, 255);
            rgba[i * 4 + 1] = (byte)Math.Clamp((int)(MathF.Abs(a[i].Y - b[i].Y) * gain * 255f + 0.5f), 0, 255);
            rgba[i * 4 + 2] = (byte)Math.Clamp((int)(MathF.Abs(a[i].Z - b[i].Z) * gain * 255f + 0.5f), 0, 255);
            rgba[i * 4 + 3] = 255;
        }
        return rgba;
    }

    private static string FindRepoRoot()
    {
        string dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            if (File.Exists(Path.Combine(dir, "XEngine.sln"))) return dir;
            dir = Path.GetDirectoryName(dir) ?? "";
        }
        return Directory.GetCurrentDirectory();
    }

    private static void SaveSideBySidePng(string path, int tileW, int tileH, params byte[][] tiles)
    {
        int pad = 4;
        int outW = tiles.Length * tileW + (tiles.Length - 1) * pad;
        int outH = tileH;
        var img = new byte[outW * outH * 4];
        for (int i = 0; i < img.Length; i += 4) { img[i] = 24; img[i + 1] = 24; img[i + 2] = 28; img[i + 3] = 255; }
        for (int t = 0; t < tiles.Length; t++)
        {
            int ox = t * (tileW + pad);
            for (int y = 0; y < tileH; y++)
                Buffer.BlockCopy(tiles[t], y * tileW * 4, img, (y * outW + ox) * 4, tileW * 4);
        }
        WriteMinimalPng(path, outW, outH, img);
    }

    private static void WriteMinimalPng(string path, int width, int height, byte[] rgba)
    {
        using var fs = File.Create(path);
        fs.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        using (var ihdr = new MemoryStream())
        {
            WriteBE32(ihdr, width); WriteBE32(ihdr, height);
            ihdr.WriteByte(8); ihdr.WriteByte(6); ihdr.WriteByte(0); ihdr.WriteByte(0); ihdr.WriteByte(0);
            WriteChunk(fs, "IHDR", ihdr.ToArray());
        }
        byte[] raw = new byte[height * (1 + width * 4)];
        for (int y = 0; y < height; y++)
        {
            int dstRow = y * (1 + width * 4);
            raw[dstRow] = 0;
            Buffer.BlockCopy(rgba, y * width * 4, raw, dstRow + 1, width * 4);
        }
        byte[] compressed;
        using (var ms = new MemoryStream())
        {
            using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
                z.Write(raw, 0, raw.Length);
            compressed = ms.ToArray();
        }
        WriteChunk(fs, "IDAT", compressed);
        WriteChunk(fs, "IEND", Array.Empty<byte>());
    }

    private static void WriteBE32(Stream s, int v)
    {
        s.WriteByte((byte)((v >> 24) & 0xFF)); s.WriteByte((byte)((v >> 16) & 0xFF));
        s.WriteByte((byte)((v >> 8) & 0xFF)); s.WriteByte((byte)(v & 0xFF));
    }

    private static void WriteChunk(Stream s, string type, byte[] data)
    {
        WriteBE32(s, data.Length);
        byte[] tb = System.Text.Encoding.ASCII.GetBytes(type);
        s.Write(tb, 0, 4); s.Write(data, 0, data.Length);
        uint crc = 0xFFFFFFFFu;
        void Update(byte[] b) { for (int i = 0; i < b.Length; i++) { crc ^= b[i]; for (int k = 0; k < 8; k++) crc = (crc & 1u) != 0 ? (crc >> 1) ^ 0xEDB88320u : (crc >> 1); } }
        Update(tb); Update(data);
        WriteBE32(s, unchecked((int)~crc));
    }
}
