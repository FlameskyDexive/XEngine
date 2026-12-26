// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

using XEngine.Runtime;
using XEngine.Runtime.Backends.D3D11;
using XEngine.Runtime.Backends.D3D12;
using XEngine.Runtime.Backends.Vulkan;
using XEngine.Runtime.Rendering.RayTracing;
using XEngine.Runtime.RHI;
using XEngine.Vector;

using Xunit;
using Xunit.Abstractions;

namespace XEngine.Runtime.Test.Rhi;

/// <summary>
/// RT-2 acceptance tests: UnifiedRayTracing dual-backend core (Hardware Inline RayQuery +
/// GPU Compute 8-bin SAH BVH), single-source <c>UnifiedRayTracing.hlsl</c> compilation,
/// shared BLAS deduplication, non-uniform scale normals, instance masks, alpha-clip cutout,
/// dynamic transform / geometry refit, and cross-backend pixel parity on a Cornell Box scene.
/// </summary>
public sealed class RayTracingRt2UnifiedTests
{
    private const uint ImageSize = 128;

    private readonly ITestOutputHelper _output;

    public RayTracingRt2UnifiedTests(ITestOutputHelper output) => _output = output;

    // Single-source Unified Ray Tracing Cornell Box shader compiled identically for BOTH
    // XENGINE_RT_HARDWARE and XENGINE_RT_COMPUTE across D3D12, Vulkan, and D3D11.
    private const string CornellBoxUnifiedHlsl = """
        #include "ShaderLibrary/UnifiedRayTracing"

        RWTexture2D<float4> _OutTex : register(u0);

        [numthreads(8, 8, 1)]
        void main(uint3 tid : SV_DispatchThreadID)
        {
            if (tid.x >= 128u || tid.y >= 128u)
                return;

            // Perspective camera looking down -Z into a [-1, 1]^3 Cornell Box from z = 2.65.
            float2 uv = (float2(tid.xy) + 0.5) / 128.0;
            float2 ndc = float2(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0);
            float3 camPos = float3(0.0, 0.0, 2.65);
            float3 rayDir = normalize(float3(ndc.x * 0.52, ndc.y * 0.52, -1.0));

            XEngineRtRay primary;
            primary.Origin = camPos;
            primary.TMin = 0.001;
            primary.Direction = rayDir;
            primary.TMax = 100.0;

            // Mask 0x01 excludes hidden mask=0x02 test blocker.
            XEngineRtHit hit = XEngineRtTraceClosestHit(primary, XENGINE_RT_FLAG_NONE, 0x01u);
            if (!hit.IsHit)
            {
                _OutTex[tid.xy] = float4(0.04, 0.05, 0.08, 1.0);
                return;
            }

            XEngineRtMaterial mat = XEngineRtGetMaterial(hit.MaterialIndex);
            float3 color = mat.emissionAlphaCutoff.rgb;

            // Direct illumination from ceiling area light center (0, 0.94, 0) + hard shadow ray.
            float3 lightPos = float3(0.0, 0.94, 0.0);
            float3 toLight = lightPos - hit.WorldPosition;
            float distSq = dot(toLight, toLight);
            float lightDist = sqrt(max(distSq, 1e-6));
            float3 L = toLight / lightDist;
            float ndotl = max(dot(hit.WorldNormal, L), 0.0);

            float visibility = 0.0;
            if (ndotl > 0.0)
            {
                XEngineRtRay shadowRay;
                shadowRay.Origin = XEngineRtOffsetRayOrigin(hit.WorldPosition, hit.GeometricNormal, 0.003);
                shadowRay.TMin = 0.001;
                shadowRay.Direction = L;
                shadowRay.TMax = max(lightDist - 0.02, 0.002);
                bool occluded = XEngineRtTraceAnyHit(
                    shadowRay,
                    XENGINE_RT_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH,
                    0x01u);
                visibility = occluded ? 0.0 : 1.0;
            }

            // Simple 1-bounce specular/ambient accent to exercise smooth normals & material roughness.
            float atten = 2.1 / (1.0 + 0.65 * distSq);
            float3 ambient = mat.albedoOpacity.rgb * float3(0.10, 0.10, 0.11);
            float3 direct = mat.albedoOpacity.rgb * (ndotl * atten * visibility);

            // Subtle reflection probe on smooth/metallic surfaces (roughness < 0.25).
            float3 refl = float3(0.0, 0.0, 0.0);
            if (mat.roughnessMetallicIorTrans.x < 0.25)
            {
                XEngineRtRay reflRay;
                reflRay.Origin = XEngineRtOffsetRayOrigin(hit.WorldPosition, hit.GeometricNormal, 0.003);
                reflRay.TMin = 0.001;
                reflRay.Direction = reflect(rayDir, hit.WorldNormal);
                reflRay.TMax = 50.0;
                XEngineRtHit rHit = XEngineRtTraceClosestHit(reflRay, XENGINE_RT_FLAG_NONE, 0x01u);
                if (rHit.IsHit)
                {
                    XEngineRtMaterial rMat = XEngineRtGetMaterial(rHit.MaterialIndex);
                    refl = (rMat.albedoOpacity.rgb * 0.55 + rMat.emissionAlphaCutoff.rgb) * 0.45;
                }
            }

            color += ambient + direct + refl;
            // Simple Reinhard + sRGB gamma encode for clean visual inspection.
            color = color / (1.0 + color);
            color = pow(saturate(color), 1.0 / 2.2);
            _OutTex[tid.xy] = float4(color, 1.0);
        }
        """;

    [Fact]
    public void SahBvhBuilder_BuildsValidHierarchy_AndRefitsDynamicGeometry()
    {
        CreateUnitCubeMesh(out Float3[] positions, out _, out _, out uint[] indices);
        SahBvhBuilder.BuildResult blas = SahBvhBuilder.BuildTriangles(positions, indices, maxLeafSize: 4);

        Assert.NotEmpty(blas.Nodes);
        Assert.Equal(indices.Length / 3, blas.Order.Length);
        Assert.InRange(blas.RootMin.X, -0.501f, -0.499f);
        Assert.InRange(blas.RootMax.X, 0.499f, 0.501f);

        // Every triangle index 0..11 must appear in exactly one leaf.
        var seen = new HashSet<int>();
        for (int i = 0; i < blas.Nodes.Length; i++)
        {
            if (!blas.Nodes[i].IsLeaf)
                continue;
            int end = blas.Nodes[i].First + blas.Nodes[i].Count;
            for (int k = blas.Nodes[i].First; k < end; k++)
                Assert.True(seen.Add(blas.Order[k]), "Duplicate triangle in SAH BVH leaf.");
        }
        Assert.Equal(indices.Length / 3, seen.Count);

        // Translate all vertices by (+3, -2, +1) and refit without changing topology.
        int originalNodeCount = blas.Nodes.Length;
        for (int i = 0; i < positions.Length; i++)
            positions[i] += new Float3(3f, -2f, 1f);
        SahBvhBuilder.RefitTriangles(blas.Nodes, blas.Order, positions, indices);

        Assert.Equal(originalNodeCount, blas.Nodes.Length);
        Assert.InRange(blas.Nodes[0].Min.X, 2.499f, 2.501f);
        Assert.InRange(blas.Nodes[0].Max.X, 3.499f, 3.501f);
        Assert.InRange(blas.Nodes[0].Min.Y, -2.501f, -2.499f);
        Assert.InRange(blas.Nodes[0].Max.Z, 1.499f, 1.501f);

        // Single-instance-leaf TLAS must guarantee count == 1 on every leaf.
        Float3[] mins = [new Float3(-2, -1, -1), new Float3(0, 0, 0), new Float3(2, 1, 2), new Float3(-3, 2, -2), new Float3(0, 0, 0)];
        Float3[] maxs = [new Float3(-1, 0, 0), new Float3(1, 1, 1), new Float3(3, 2, 3), new Float3(-2, 3, -1), new Float3(1, 1, 1)];
        SahBvhBuilder.BuildResult tlas = SahBvhBuilder.BuildAabbs(mins, maxs, maxLeafSize: 1);
        var seenInst = new HashSet<int>();
        for (int i = 0; i < tlas.Nodes.Length; i++)
        {
            if (!tlas.Nodes[i].IsLeaf)
                continue;
            Assert.Equal(1, tlas.Nodes[i].Count);
            Assert.True(seenInst.Add(tlas.Order[tlas.Nodes[i].First]));
        }
        Assert.Equal(mins.Length, seenInst.Count);
    }

    [Fact]
    public void RayTracingContext_BackendSelection_ResolvesAutoAndFallbackCleanly()
    {
        using var nullDev = new NullGraphicsDevice();
        Assert.False(RayTracingContext.IsBackendSupported(RayTracingBackend.Hardware, nullDev));
        Assert.False(RayTracingContext.IsBackendSupported(RayTracingBackend.Compute, nullDev));
        Assert.Throws<NotSupportedException>(() => new RayTracingContext(RayTracingBackend.Auto, nullDev));

        if (!OperatingSystem.IsWindows())
            return;

        using var d3d11 = new D3D11GraphicsDevice(new GraphicsDeviceOptions { EnableValidation = false });
        d3d11.Initialize(null);
        Assert.False(RayTracingContext.IsBackendSupported(RayTracingBackend.Hardware, d3d11));
        Assert.True(RayTracingContext.IsBackendSupported(RayTracingBackend.Compute, d3d11));

        using var ctx = new RayTracingContext(RayTracingBackend.Auto, d3d11);
        Assert.Equal(RayTracingBackend.Compute, ctx.ActiveBackend);
        Assert.False(ctx.IsHardwareAccelerated);
        Assert.Throws<NotSupportedException>(() => new RayTracingContext(RayTracingBackend.Hardware, d3d11));
    }

    [Fact]
    public void UnifiedRayTracing_CornellBox_HardwareAndCompute_MatchAcrossD3D12VulkanD3D11()
    {
        if (!OperatingSystem.IsWindows())
            return;

        byte[]? d3d12Hw = null;
        byte[]? d3d12Compute = null;
        byte[]? d3d12HwMoved = null;
        byte[]? vulkanHw = null;
        byte[]? vulkanCompute = null;
        byte[]? d3d11Compute = null;

        // 1. D3D12: Hardware (DXR 1.1) + Compute (SAH BVH) + Dynamic Transform/Geometry Refit
        using (var device = new D3D12GraphicsDevice(new GraphicsDeviceOptions { EnableValidation = false }))
        {
            device.Initialize(null);
            Func<IGraphicsDevice, GraphicsTexture, byte[]> d3d12Read = (dev, tex) =>
            {
                var d = (D3D12GraphicsDevice)dev;
                var res = d.Textures[tex.Handle];
                return d.ReadTexture2D(res.Resource!, ImageSize, ImageSize, 4, res.State);
            };
            if (RayTracingContext.IsBackendSupported(RayTracingBackend.Hardware, device))
            {
                (d3d12Hw, d3d12HwMoved) = RenderCornellBox(device, RayTracingBackend.Hardware, d3d12Read, verifyDynamicUpdate: true);
            }
            (d3d12Compute, _) = RenderCornellBox(device, RayTracingBackend.Compute, d3d12Read, verifyDynamicUpdate: true);
        }

        // 2. Vulkan: Hardware (VK_KHR_ray_query) + Compute (SAH BVH)
        using (var device = new VulkanGraphicsDevice(new GraphicsDeviceOptions { EnableValidation = false }))
        {
            device.Initialize(null);
            Func<IGraphicsDevice, GraphicsTexture, byte[]> vkRead = (dev, tex) =>
            {
                var d = (VulkanGraphicsDevice)dev;
                return d.ReadTexture2D(d.Images[tex.Handle], 4);
            };
            if (RayTracingContext.IsBackendSupported(RayTracingBackend.Hardware, device))
            {
                (vulkanHw, _) = RenderCornellBox(device, RayTracingBackend.Hardware, vkRead, verifyDynamicUpdate: false);
            }
            (vulkanCompute, _) = RenderCornellBox(device, RayTracingBackend.Compute, vkRead, verifyDynamicUpdate: false);
        }

        // 3. D3D11: Compute (SAH BVH) fallback on legacy DX11!
        using (var device = new D3D11GraphicsDevice(new GraphicsDeviceOptions { EnableValidation = false }))
        {
            device.Initialize(null);
            Func<IGraphicsDevice, GraphicsTexture, byte[]> d3d11Read = (dev, tex) =>
            {
                var d = (D3D11GraphicsDevice)dev;
                return d.ReadTextureSubresource(d.Textures[tex.Handle], 0, 0);
            };
            (d3d11Compute, _) = RenderCornellBox(device, RayTracingBackend.Compute, d3d11Read, verifyDynamicUpdate: false);
        }

        Assert.NotNull(d3d12Compute);
        Assert.NotNull(vulkanCompute);
        Assert.NotNull(d3d11Compute);

        ValidateCornellBoxSemantics("D3D12-Compute", d3d12Compute!);
        ValidateCornellBoxSemantics("Vulkan-Compute", vulkanCompute!);
        ValidateCornellBoxSemantics("D3D11-Compute", d3d11Compute!);
        AssertImageParity("D3D12-Compute", d3d12Compute!, "Vulkan-Compute", vulkanCompute!);
        AssertImageParity("D3D12-Compute", d3d12Compute!, "D3D11-Compute", d3d11Compute!);

        if (d3d12Hw != null)
        {
            ValidateCornellBoxSemantics("D3D12-Hardware", d3d12Hw);
            AssertImageParity("D3D12-Hardware", d3d12Hw, "D3D12-Compute", d3d12Compute!);

            Assert.NotNull(d3d12HwMoved);
            int movedChangedPixels = CountChangedPixels(d3d12Hw, d3d12HwMoved!, threshold: 10);
            _output.WriteLine($"Dynamic transform + geometry refit changed {movedChangedPixels} pixels.");
            Assert.True(movedChangedPixels > 150, $"Expected >150 changed pixels after dynamic move/refit, got {movedChangedPixels}.");
        }

        if (vulkanHw != null)
        {
            ValidateCornellBoxSemantics("Vulkan-Hardware", vulkanHw);
            AssertImageParity("Vulkan-Hardware", vulkanHw, "Vulkan-Compute", vulkanCompute!);
            if (d3d12Hw != null)
                AssertImageParity("D3D12-Hardware", d3d12Hw, "Vulkan-Hardware", vulkanHw);
        }

        // Save 4-panel visual acceptance PNG: D3D12 HWRT | D3D12 Compute | Vulkan HWRT | D3D11 Compute
        string? repoRoot = FindRepoRoot();
        if (repoRoot != null)
        {
            string outPath = Path.Combine(repoRoot, "docs", "superpowers", "evidence", "raytracing",
                "rt2-unified-hw-vs-compute.png");
            Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
            WriteQuadPanelPng(
                outPath,
                (int)ImageSize,
                (int)ImageSize,
                d3d12Hw ?? d3d12Compute!,
                d3d12Compute!,
                vulkanHw ?? vulkanCompute!,
                d3d11Compute!);
            _output.WriteLine($"Saved RT-2 acceptance visual: {outPath}");
        }
    }

    private (byte[] Initial, byte[]? AfterDynamicUpdate) RenderCornellBox(
        IGraphicsDevice device,
        RayTracingBackend backend,
        Func<IGraphicsDevice, GraphicsTexture, byte[]> readback,
        bool verifyDynamicUpdate)
    {
        using var ctx = new RayTracingContext(backend, device);
        Assert.Equal(backend, ctx.ActiveBackend);

        using IRayTracingAccelStruct accel = ctx.CreateAccelerationStructure(
            AccelerationStructureBuildFlags.PreferFastTrace | AccelerationStructureBuildFlags.AllowUpdate);
        using IRayTracingShader shader = ctx.CreateShaderFromSource("Test/RT2CornellBox", CornellBoxUnifiedHlsl);

        // Shared unit cube mesh reused across walls and interior boxes (validates shared BLAS deduplication!).
        CreateUnitCubeMesh(out Float3[] cubePos, out Float3[] cubeNrm, out Float2[] cubeUv, out uint[] cubeIdx);
        var cubeKey = new object();

        // Floor, ceiling, back wall, red left wall, green right wall (thin scaled boxes).
        AddBox(accel, cubePos, cubeNrm, cubeUv, cubeIdx, cubeKey,
            new Float3(0f, -1.05f, 0f), new Float3(2.2f, 0.1f, 2.2f), 0f,
            new RayTracingMaterialDesc { Albedo = new Float3(0.76f, 0.76f, 0.74f), Roughness = 0.85f, Opacity = 1f }, customId: 1);
        AddBox(accel, cubePos, cubeNrm, cubeUv, cubeIdx, cubeKey,
            new Float3(0f, 1.05f, 0f), new Float3(2.2f, 0.1f, 2.2f), 0f,
            new RayTracingMaterialDesc { Albedo = new Float3(0.76f, 0.76f, 0.74f), Roughness = 0.85f, Opacity = 1f }, customId: 2);
        AddBox(accel, cubePos, cubeNrm, cubeUv, cubeIdx, cubeKey,
            new Float3(0f, 0f, -1.05f), new Float3(2.2f, 2.2f, 0.1f), 0f,
            new RayTracingMaterialDesc { Albedo = new Float3(0.76f, 0.76f, 0.74f), Roughness = 0.85f, Opacity = 1f }, customId: 3);
        AddBox(accel, cubePos, cubeNrm, cubeUv, cubeIdx, cubeKey,
            new Float3(-1.05f, 0f, 0f), new Float3(0.1f, 2.2f, 2.2f), 0f,
            new RayTracingMaterialDesc { Albedo = new Float3(0.82f, 0.12f, 0.10f), Roughness = 0.85f, Opacity = 1f }, customId: 4);
        AddBox(accel, cubePos, cubeNrm, cubeUv, cubeIdx, cubeKey,
            new Float3(1.05f, 0f, 0f), new Float3(0.1f, 2.2f, 2.2f), 0f,
            new RayTracingMaterialDesc { Albedo = new Float3(0.12f, 0.78f, 0.18f), Roughness = 0.85f, Opacity = 1f }, customId: 5);

        // Emissive ceiling area light panel.
        AddBox(accel, cubePos, cubeNrm, cubeUv, cubeIdx, cubeKey,
            new Float3(0f, 0.985f, 0f), new Float3(0.55f, 0.03f, 0.55f), 0f,
            new RayTracingMaterialDesc { Albedo = new Float3(1f, 1f, 1f), Emission = new Float3(4.0f, 3.8f, 3.4f), Roughness = 1f, Opacity = 1f }, customId: 6);

        // Tall rotated glossy box on the left (roughness = 0.12 triggers secondary reflection bounce!).
        AddBox(accel, cubePos, cubeNrm, cubeUv, cubeIdx, cubeKey,
            new Float3(-0.34f, -0.40f, -0.22f), new Float3(0.56f, 1.20f, 0.56f), 0.32f,
            new RayTracingMaterialDesc { Albedo = new Float3(0.75f, 0.78f, 0.86f), Roughness = 0.12f, Metallic = 0.6f, Opacity = 1f }, customId: 7);

        // Short rotated warm box on the right (we'll move it in the dynamic transform check).
        int shortBoxHandle = AddBox(accel, cubePos, cubeNrm, cubeUv, cubeIdx, cubeKey,
            new Float3(0.36f, -0.70f, 0.20f), new Float3(0.56f, 0.60f, 0.56f), -0.35f,
            new RayTracingMaterialDesc { Albedo = new Float3(0.88f, 0.68f, 0.24f), Roughness = 0.65f, Opacity = 1f }, customId: 8);

        // Dynamic-geometry floating diamond/prism mesh (tests dynamic BLAS refit).
        Float3[] dynPos =
        [
            new Float3(0.0f,  0.18f, 0.0f),
            new Float3(-0.18f, -0.10f, 0.18f),
            new Float3( 0.18f, -0.10f, 0.18f),
            new Float3( 0.0f, -0.10f, -0.20f),
        ];
        uint[] dynIdx = [0u, 1u, 2u, 0u, 2u, 3u, 0u, 3u, 1u, 1u, 3u, 2u];
        var dynDesc = RayTracingMeshInstanceDesc.Create(
            dynPos, dynIdx,
            Float4x4.CreateTranslation(new Float3(0.0f, 0.22f, 0.18f)),
            new RayTracingMaterialDesc { Albedo = new Float3(0.22f, 0.58f, 0.95f), Roughness = 0.35f, Opacity = 1f },
            customInstanceId: 9);
        dynDesc.IsDynamicGeometry = true;
        int dynHandle = accel.AddInstance(in dynDesc);

        // Alpha-clipped cutout quad in front of the scene with opacity 0.2 < threshold 0.5 -> rays must pass right through!
        AddBox(accel, cubePos, cubeNrm, cubeUv, cubeIdx, cubeKey,
            new Float3(0f, 0f, 1.35f), new Float3(1.8f, 1.8f, 0.01f), 0f,
            new RayTracingMaterialDesc { Albedo = new Float3(1f, 0f, 1f), Roughness = 1f, AlphaClip = true, AlphaClipThreshold = 0.5f, Opacity = 0.2f },
            customId: 10, mask: 0x01u, opaque: false);

        // Hidden blocker with mask = 0x02 right in front of the camera -> must be ignored by mask 0x01 rays!
        AddBox(accel, cubePos, cubeNrm, cubeUv, cubeIdx, cubeKey,
            new Float3(0f, 0f, 1.6f), new Float3(2.0f, 2.0f, 0.05f), 0f,
            new RayTracingMaterialDesc { Albedo = new Float3(1f, 1f, 0f), Roughness = 1f, Opacity = 1f },
            customId: 11, mask: 0x02u, opaque: true);

        // 11 instances total, but 10 share 1 cube BLAS + 1 dynamic prism = only 2 unique meshes!
        Assert.Equal(11, accel.InstanceCount);
        Assert.Equal(2, accel.UniqueMeshCount);

        using var outTex = new GraphicsTexture(TextureType.Texture2D, TextureImageFormat.Color4b, 1, enableRandomWrite: true);
        using (var cmd = Graphics.GetCommandBuffer())
        {
            cmd.EncodeCreateTexture(outTex);
            cmd.EncodeAllocateTexture2D(outTex, 0, ImageSize, ImageSize, 0, ReadOnlySpan<byte>.Empty);
            accel.Build(cmd);
            shader.SetStorageTexture(cmd, "_OutTex", outTex);
            shader.Dispatch(cmd, accel, ImageSize, ImageSize);
            cmd.ResourceBarrier(GpuBarrierKind.ComputeWriteToSample, outTex);
            device.Execute(cmd, wait: true);
        }

        Assert.True(accel.EstimatedGpuMemoryBytes > 0ul);
        byte[] initialPixels = readback(device, outTex);

        // Clean-frame zero-rebuild fast path: Build(cmd) on unchanged scene must keep identical Version & output.
        uint versionBefore = accel.Version;
        using (var cmd = Graphics.GetCommandBuffer())
        {
            accel.Build(cmd);
            shader.SetStorageTexture(cmd, "_OutTex", outTex);
            shader.Dispatch(cmd, accel, ImageSize, ImageSize);
            cmd.ResourceBarrier(GpuBarrierKind.ComputeWriteToSample, outTex);
            device.Execute(cmd, wait: true);
        }
        Assert.Equal(versionBefore, accel.Version);
        byte[] cleanFramePixels = readback(device, outTex);
        Assert.Equal(initialPixels, cleanFramePixels);

        byte[]? movedPixels = null;
        if (verifyDynamicUpdate)
        {
            // Dynamic transform update + dynamic geometry vertex refit.
            accel.UpdateInstanceTransform(shortBoxHandle,
                CreateTrs(new Float3(-0.02f, -0.70f, 0.35f), new Float3(0.56f, 0.60f, 0.56f), 0.45f));
            Float3[] stretched = (Float3[])dynPos.Clone();
            stretched[0] = new Float3(0.0f, 0.42f, 0.0f);
            accel.UpdateInstanceGeometry(dynHandle, stretched);

            using (var cmd = Graphics.GetCommandBuffer())
            {
                accel.Build(cmd);
                shader.SetStorageTexture(cmd, "_OutTex", outTex);
                shader.Dispatch(cmd, accel, ImageSize, ImageSize);
                cmd.ResourceBarrier(GpuBarrierKind.ComputeWriteToSample, outTex);
                device.Execute(cmd, wait: true);
            }
            movedPixels = readback(device, outTex);
        }

        _output.WriteLine($"[{device.Backend}/{backend}] UniqueMeshes={accel.UniqueMeshCount}, Instances={accel.InstanceCount}, EstMem={accel.EstimatedGpuMemoryBytes} B");
        return (initialPixels, movedPixels);
    }

    private void ValidateCornellBoxSemantics(string label, byte[] rgba)
    {
        // Left wall mid-pixel (x=14, y=64): strongly red (R >> G && R >> B).
        (byte lr, byte lg, byte lb) = SampleRgb(rgba, 14, 64);
        Assert.True(lr > lg + 45 && lr > lb + 45,
            $"{label}: Expected red left wall at (14,64), got RGB=({lr},{lg},{lb}).");

        // Right wall mid-pixel (x=114, y=64): strongly green (G >> R && G >> B).
        (byte rr, byte rg, byte rb) = SampleRgb(rgba, 114, 64);
        Assert.True(rg > rr + 45 && rg > rb + 45,
            $"{label}: Expected green right wall at (114,64), got RGB=({rr},{rg},{rb}).");

        // Ceiling emitter (x=64, y=14): bright white/warm light (all channels > 200).
        (byte er, byte eg, byte eb) = SampleRgb(rgba, 64, 14);
        Assert.True(er > 190 && eg > 185 && eb > 175,
            $"{label}: Expected bright ceiling emitter at (64,14), got RGB=({er},{eg},{eb}).");

        // Ensure neither the magenta alpha-clip plane (opacity 0.2 < 0.5) nor yellow mask=0x02 blocker blocked the view!
        (byte cr, byte cg, byte cb) = SampleRgb(rgba, 64, 52);
        Assert.False(cr > 180 && cg < 60 && cb > 180, $"{label}: Alpha-clip transparent quad should not have blocked center view.");
        Assert.False(cr > 200 && cg > 200 && cb < 40, $"{label}: Mask=0x02 blocker should have been excluded.");

        _output.WriteLine($"[{label}] LeftWall=({lr},{lg},{lb}), RightWall=({rr},{rg},{rb}), Emitter=({er},{eg},{eb}), Center=({cr},{cg},{cb})");
    }

    private void AssertImageParity(string labelA, byte[] a, string labelB, byte[] b)
    {
        Assert.Equal(a.Length, b.Length);
        int pixelCount = a.Length / 4;
        long totalChannelDiff = 0;
        int within2 = 0;
        int maxDiff = 0;
        for (int i = 0; i < pixelCount; i++)
        {
            int o = i * 4;
            int dr = Math.Abs(a[o] - b[o]);
            int dg = Math.Abs(a[o + 1] - b[o + 1]);
            int db = Math.Abs(a[o + 2] - b[o + 2]);
            int m = Math.Max(dr, Math.Max(dg, db));
            totalChannelDiff += dr + dg + db;
            if (m <= 2) within2++;
            if (m > maxDiff) maxDiff = m;
        }
        double meanDiff = totalChannelDiff / (double)(pixelCount * 3);
        double pctWithin2 = 100.0 * within2 / pixelCount;
        _output.WriteLine($"Parity {labelA} vs {labelB}: meanDiff={meanDiff:F3}/255, within<=2={pctWithin2:F2}%, maxDiff={maxDiff}/255");
        Assert.True(meanDiff < 1.0, $"{labelA} vs {labelB} mean channel diff {meanDiff:F3} exceeded 1.0/255.");
        Assert.True(pctWithin2 >= 99.0, $"{labelA} vs {labelB} only {pctWithin2:F2}% of pixels matched within <=2/255.");
    }

    private static int CountChangedPixels(byte[] a, byte[] b, int threshold)
    {
        int changed = 0;
        for (int i = 0; i < a.Length; i += 4)
        {
            if (Math.Abs(a[i] - b[i]) > threshold
                || Math.Abs(a[i + 1] - b[i + 1]) > threshold
                || Math.Abs(a[i + 2] - b[i + 2]) > threshold)
            {
                changed++;
            }
        }
        return changed;
    }

    private static (byte R, byte G, byte B) SampleRgb(byte[] rgba, int x, int y)
    {
        int o = (y * (int)ImageSize + x) * 4;
        return (rgba[o], rgba[o + 1], rgba[o + 2]);
    }

    private static int AddBox(
        IRayTracingAccelStruct accel,
        Float3[] positions,
        Float3[] normals,
        Float2[] uvs,
        uint[] indices,
        object meshKey,
        Float3 center,
        Float3 scale,
        float yawRadians,
        in RayTracingMaterialDesc material,
        uint customId,
        uint mask = 0x01u,
        bool opaque = true)
    {
        Float4x4 trs = CreateTrs(center, scale, yawRadians);
        var desc = RayTracingMeshInstanceDesc.Create(
            positions, indices, in trs, in material,
            normals: normals, uvs: uvs, meshKey: meshKey,
            mask: mask, customInstanceId: customId, opaque: opaque);
        return accel.AddInstance(in desc);
    }

    private static Float4x4 CreateTrs(Float3 pos, Float3 scale, float yawRadians)
    {
        float c = MathF.Cos(yawRadians);
        float s = MathF.Sin(yawRadians);
        return new Float4x4(
            new Float4(c * scale.X, 0f, -s * scale.X, 0f),
            new Float4(0f, scale.Y, 0f, 0f),
            new Float4(s * scale.Z, 0f, c * scale.Z, 0f),
            new Float4(pos.X, pos.Y, pos.Z, 1f));
    }

    private static void CreateUnitCubeMesh(out Float3[] positions, out Float3[] normals, out Float2[] uvs, out uint[] indices)
    {
        // 24 vertices (4 per face) with crisp face normals, CCW outward winding.
        positions =
        [
            // +Z
            new(-0.5f, -0.5f,  0.5f), new( 0.5f, -0.5f,  0.5f), new( 0.5f,  0.5f,  0.5f), new(-0.5f,  0.5f,  0.5f),
            // -Z
            new( 0.5f, -0.5f, -0.5f), new(-0.5f, -0.5f, -0.5f), new(-0.5f,  0.5f, -0.5f), new( 0.5f,  0.5f, -0.5f),
            // +X
            new( 0.5f, -0.5f,  0.5f), new( 0.5f, -0.5f, -0.5f), new( 0.5f,  0.5f, -0.5f), new( 0.5f,  0.5f,  0.5f),
            // -X
            new(-0.5f, -0.5f, -0.5f), new(-0.5f, -0.5f,  0.5f), new(-0.5f,  0.5f,  0.5f), new(-0.5f,  0.5f, -0.5f),
            // +Y
            new(-0.5f,  0.5f,  0.5f), new( 0.5f,  0.5f,  0.5f), new( 0.5f,  0.5f, -0.5f), new(-0.5f,  0.5f, -0.5f),
            // -Y
            new(-0.5f, -0.5f, -0.5f), new( 0.5f, -0.5f, -0.5f), new( 0.5f, -0.5f,  0.5f), new(-0.5f, -0.5f,  0.5f),
        ];
        normals =
        [
            new(0,0,1), new(0,0,1), new(0,0,1), new(0,0,1),
            new(0,0,-1), new(0,0,-1), new(0,0,-1), new(0,0,-1),
            new(1,0,0), new(1,0,0), new(1,0,0), new(1,0,0),
            new(-1,0,0), new(-1,0,0), new(-1,0,0), new(-1,0,0),
            new(0,1,0), new(0,1,0), new(0,1,0), new(0,1,0),
            new(0,-1,0), new(0,-1,0), new(0,-1,0), new(0,-1,0),
        ];
        uvs = new Float2[24];
        for (int f = 0; f < 6; f++)
        {
            uvs[f * 4 + 0] = new Float2(0f, 0f);
            uvs[f * 4 + 1] = new Float2(1f, 0f);
            uvs[f * 4 + 2] = new Float2(1f, 1f);
            uvs[f * 4 + 3] = new Float2(0f, 1f);
        }
        indices = new uint[36];
        for (uint f = 0; f < 6; f++)
        {
            uint v = f * 4;
            uint o = f * 6;
            indices[o + 0] = v + 0; indices[o + 1] = v + 1; indices[o + 2] = v + 2;
            indices[o + 3] = v + 0; indices[o + 4] = v + 2; indices[o + 5] = v + 3;
        }
    }

    private static string? FindRepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        for (int i = 0; i < 10 && dir != null; i++)
        {
            if (File.Exists(Path.Combine(dir, "XEngine.sln")))
                return dir;
            dir = Path.GetDirectoryName(dir);
        }
        return null;
    }

    private static void WriteQuadPanelPng(string path, int w, int h, byte[] p0, byte[] p1, byte[] p2, byte[] p3)
    {
        const int sep = 4;
        int outW = w * 4 + sep * 3;
        int outH = h;
        byte[] raw = new byte[outH * (1 + outW * 4)];
        byte[][] panels = [p0, p1, p2, p3];

        for (int y = 0; y < outH; y++)
        {
            int rowStart = y * (1 + outW * 4);
            raw[rowStart] = 0; // PNG None filter
            for (int x = 0; x < outW; x++)
            {
                int dst = rowStart + 1 + x * 4;
                int panelIdx = x / (w + sep);
                int localX = x - panelIdx * (w + sep);
                if (panelIdx < 4 && localX < w)
                {
                    int src = (y * w + localX) * 4;
                    raw[dst + 0] = panels[panelIdx][src + 0];
                    raw[dst + 1] = panels[panelIdx][src + 1];
                    raw[dst + 2] = panels[panelIdx][src + 2];
                    raw[dst + 3] = 255;
                }
                else
                {
                    raw[dst + 0] = 230;
                    raw[dst + 1] = 230;
                    raw[dst + 2] = 230;
                    raw[dst + 3] = 255;
                }
            }
        }

        using var ms = new MemoryStream();
        ms.Write([137, 80, 78, 71, 13, 10, 26, 10]);

        byte[] ihdr = new byte[13];
        WriteBigEndian(ihdr, 0, (uint)outW);
        WriteBigEndian(ihdr, 4, (uint)outH);
        ihdr[8] = 8; // bit depth
        ihdr[9] = 6; // RGBA
        WritePngChunk(ms, "IHDR", ihdr);

        byte[] compressed;
        using (var cms = new MemoryStream())
        {
            using (var zlib = new ZLibStream(cms, CompressionLevel.Optimal, leaveOpen: true))
                zlib.Write(raw, 0, raw.Length);
            compressed = cms.ToArray();
        }
        WritePngChunk(ms, "IDAT", compressed);
        WritePngChunk(ms, "IEND", Array.Empty<byte>());
        File.WriteAllBytes(path, ms.ToArray());
    }

    private static void WritePngChunk(Stream s, string type, byte[] data)
    {
        byte[] len = new byte[4];
        WriteBigEndian(len, 0, (uint)data.Length);
        s.Write(len, 0, 4);
        byte[] tag = [(byte)type[0], (byte)type[1], (byte)type[2], (byte)type[3]];
        s.Write(tag, 0, 4);
        if (data.Length > 0)
            s.Write(data, 0, data.Length);
        uint crc = Crc32(tag, data);
        byte[] crcBytes = new byte[4];
        WriteBigEndian(crcBytes, 0, crc);
        s.Write(crcBytes, 0, 4);
    }

    private static void WriteBigEndian(byte[] dst, int offset, uint v)
    {
        dst[offset + 0] = (byte)(v >> 24);
        dst[offset + 1] = (byte)(v >> 16);
        dst[offset + 2] = (byte)(v >> 8);
        dst[offset + 3] = (byte)v;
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
            for (int bit = 0; bit < 8; bit++)
                crc = (crc & 1u) != 0 ? (crc >> 1) ^ 0xEDB8_8320u : (crc >> 1);
        }
        return crc;
    }
}
