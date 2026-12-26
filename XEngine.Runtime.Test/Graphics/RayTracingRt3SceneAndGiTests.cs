// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;

using XEngine.Runtime;
using XEngine.Runtime.Backends.D3D12;
using XEngine.Runtime.Backends.Vulkan;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Rendering.RayTracing;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Vector;

using Xunit;
using Xunit.Abstractions;

namespace XEngine.Runtime.Test.Rhi;

/// <summary>
/// RT-3 acceptance tests: <see cref="RayTracingSceneManager"/> (RayTracingMode, layer/radius culling,
/// O(1) zero-allocation steady-state fast path), GPU Compute Skinning (<c>RayTracingSkinning.shader</c>)
/// → Hardware BLAS Refit parity against Compute SAH BVH refit, and Unified Ray Tracing Surface Cache GI
/// (<c>SurfaceCacheUnified.shader</c>) running real hardware RayQuery on D3D12 &amp; Vulkan.
/// </summary>
public sealed class RayTracingRt3SceneAndGiTests
{
    private const uint ImageSize = 128;

    private readonly ITestOutputHelper _output;

    public RayTracingRt3SceneAndGiTests(ITestOutputHelper output) => _output = output;

    private const string SkinnedPreviewUnifiedHlsl = """
        #include "ShaderLibrary/UnifiedRayTracing"

        RWTexture2D<float4> _OutTex : register(u0);

        [numthreads(8, 8, 1)]
        void main(uint3 tid : SV_DispatchThreadID)
        {
            if (tid.x >= 128u || tid.y >= 128u)
                return;

            float2 uv = (float2(tid.xy) + 0.5) / 128.0;
            float2 ndc = float2(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0);
            XEngineRtRay ray;
            ray.Origin = float3(0.0, 0.75, 2.8);
            ray.TMin = 0.001;
            ray.Direction = normalize(float3(ndc.x * 0.58, ndc.y * 0.58, -1.0));
            ray.TMax = 50.0;

            XEngineRtHit hit = XEngineRtTraceClosestHit(ray, XENGINE_RT_FLAG_NONE, 0xFFu);
            if (!hit.IsHit)
            {
                float grad = saturate(uv.y);
                _OutTex[tid.xy] = float4(lerp(float3(0.08, 0.10, 0.16), float3(0.16, 0.20, 0.28), grad), 1.0);
                return;
            }

            XEngineRtMaterial mat = XEngineRtGetMaterial(hit.MaterialIndex);
            float3 lightDir = normalize(float3(0.55, 0.80, 0.65));
            float ndotl = max(dot(hit.WorldNormal, lightDir), 0.0);

            XEngineRtRay shadowRay;
            shadowRay.Origin = XEngineRtOffsetRayOrigin(hit.WorldPosition, hit.GeometricNormal, 0.004);
            shadowRay.TMin = 0.001;
            shadowRay.Direction = lightDir;
            shadowRay.TMax = 20.0;
            bool occ = XEngineRtTraceAnyHit(shadowRay, XENGINE_RT_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH, 0xFFu);

            float3 col = mat.albedoOpacity.rgb * (0.20 + (occ ? 0.0 : 0.85 * ndotl));
            col = pow(saturate(col), 1.0 / 2.2);
            _OutTex[tid.xy] = float4(col, 1.0);
        }
        """;

    [Fact]
    public void RayTracingSceneManager_HonorsRayTracingMode_Culling_AndZeroAllocSteadyState()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var device = new D3D12GraphicsDevice(new GraphicsDeviceOptions { EnableValidation = false });
        device.Initialize(null);

        using var scene = new Scene();
        using var mesh = CreateCubeMeshResource();
        using var mat = new Material(Shader.LoadDefault(DefaultShader.Standard));

        // Static object
        var staticGo = new GameObject("StaticBox");
        scene.Add(staticGo);
        staticGo.Transform.Position = new Float3(-1f, 0f, 0f);
        var staticMr = staticGo.AddComponent<MeshRenderer>();
        staticMr.Mesh = new AssetRef<Mesh>(mesh);
        staticMr.Material = new AssetRef<Material>(mat);
        staticMr.RayTracingMode = RayTracingMode.Static;

        // DynamicTransform object
        var dynGo = new GameObject("DynamicBox");
        scene.Add(dynGo);
        dynGo.Transform.Position = new Float3(1f, 0f, 0f);
        var dynMr = dynGo.AddComponent<MeshRenderer>();
        dynMr.Mesh = new AssetRef<Mesh>(mesh);
        dynMr.Material = new AssetRef<Material>(mat);
        dynMr.RayTracingMode = RayTracingMode.DynamicTransform;

        // RayTracingMode.Off object -> must be excluded
        var offGo = new GameObject("ExcludedBox");
        scene.Add(offGo);
        var offMr = offGo.AddComponent<MeshRenderer>();
        offMr.Mesh = new AssetRef<Mesh>(mesh);
        offMr.Material = new AssetRef<Material>(mat);
        offMr.RayTracingMode = RayTracingMode.Off;

        // Layer 5 object -> excluded when CullingLayerMask excludes bit 5
        var layerGo = new GameObject("Layer5Box") { LayerIndex = 5 };
        scene.Add(layerGo);
        var layerMr = layerGo.AddComponent<MeshRenderer>();
        layerMr.Mesh = new AssetRef<Mesh>(mesh);
        layerMr.Material = new AssetRef<Material>(mat);
        layerMr.RayTracingMode = RayTracingMode.Static;

        // Far object (distance 50) -> excluded when CullingRadius = 10
        var farGo = new GameObject("FarBox");
        scene.Add(farGo);
        farGo.Transform.Position = new Float3(50f, 0f, 0f);
        var farMr = farGo.AddComponent<MeshRenderer>();
        farMr.Mesh = new AssetRef<Mesh>(mesh);
        farMr.Material = new AssetRef<Material>(mat);

        RayTracingSceneManager mgr = scene.GetOrCreateRayTracingSceneManager(RayTracingBackend.Auto, device);
        mgr.CullingLayerMask = ~(1u << 5);
        mgr.CullingRadius = 0f;

        using (var cmd = Graphics.GetCommandBuffer())
        {
            int count = mgr.SyncScene(scene, null, cmd);
            device.Execute(cmd, wait: true);
            // Static + Dynamic + Far = 3 (Off & Layer5 excluded)
            Assert.Equal(3, count);
            Assert.False(mgr.LastSyncHitFastPath);
        }

        // Steady-state frame: O(1) fast path with zero allocations and unchanged accel version.
        uint verBefore = mgr.AccelerationStructure.Version;
        using (var cmd = Graphics.GetCommandBuffer())
        {
            // Warm up once, then measure steady-state GC bytes.
            mgr.SyncScene(scene, null, cmd);
            Assert.True(mgr.LastSyncHitFastPath);
            Assert.Equal(verBefore, mgr.AccelerationStructure.Version);

            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            mgr.SyncScene(scene, null, cmd);
            long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
            Assert.True(mgr.LastSyncHitFastPath);
            Assert.Equal(0L, allocDelta);
            device.Execute(cmd, wait: true);
        }

        // Moving DynamicTransform object updates incrementally via fast path & bumps accel version.
        dynGo.Transform.Position = new Float3(2.5f, 0.5f, 0f);
        using (var cmd = Graphics.GetCommandBuffer())
        {
            mgr.SyncScene(scene, null, cmd);
            device.Execute(cmd, wait: true);
            Assert.True(mgr.LastSyncHitFastPath);
            Assert.NotEqual(verBefore, mgr.AccelerationStructure.Version);
        }

        // Enabling CullingRadius = 10 culls FarBox (distance 50 from camera at origin).
        var camGo = new GameObject("Cam");
        scene.Add(camGo);
        var cam = camGo.AddComponent<Camera>();
        mgr.CullingRadius = 10f;
        using (var cmd = Graphics.GetCommandBuffer())
        {
            int count = mgr.SyncScene(scene, cam, cmd);
            device.Execute(cmd, wait: true);
            Assert.Equal(2, count);
        }

        _output.WriteLine($"RayTracingSceneManager verified: Backend={mgr.ActiveBackend}, SteadyStateAlloc=0 B, FastPathCpu={mgr.LastSyncCpuMs:F4} ms");
    }

    [Fact]
    public void GpuSkinningBlasRefit_And_SurfaceCacheUnifiedHardwareRayQuery_AcceptAndMatch()
    {
        if (!OperatingSystem.IsWindows())
            return;

        byte[]? d3d12Rest = null;
        byte[]? d3d12BentHw = null;
        byte[]? d3d12BentCompute = null;
        byte[]? vulkanBentHw = null;

        SurfaceCachePatchGpu[]? d3d12ScHw = null;
        SurfaceCachePatchGpu[]? d3d12ScCompute = null;
        SurfaceCachePatchGpu[]? vulkanScHw = null;
        double hwMsPerDispatch = 0;
        double computeMsPerDispatch = 0;

        // 1. D3D12: GPU Compute Skinning BLAS Refit + SurfaceCacheUnified Hardware vs Compute
        using (var device = new D3D12GraphicsDevice(new GraphicsDeviceOptions { EnableValidation = false }))
        {
            device.Initialize(null);
            Func<IGraphicsDevice, GraphicsTexture, byte[]> d3d12ReadTex = (dev, tex) =>
            {
                var d = (D3D12GraphicsDevice)dev;
                var res = d.Textures[tex.Handle];
                return d.ReadTexture2D(res.Resource!, ImageSize, ImageSize, 4, res.State);
            };
            Func<IGraphicsDevice, GraphicsBuffer, int, byte[]> d3d12ReadBuf = (dev, buf, len) =>
            {
                var d = (D3D12GraphicsDevice)dev;
                return d.ReadBuffer(d.Buffers[buf.Handle], 0, len);
            };

            if (RayTracingContext.IsBackendSupported(RayTracingBackend.Hardware, device))
            {
                (d3d12Rest, d3d12BentHw) = RunSkinnedColumnTest(device, RayTracingBackend.Hardware, d3d12ReadTex);
                (d3d12ScHw, hwMsPerDispatch) = RunSurfaceCacheUnifiedTest(device, RayTracingBackend.Hardware, d3d12ReadBuf);
            }
            (_, d3d12BentCompute) = RunSkinnedColumnTest(device, RayTracingBackend.Compute, d3d12ReadTex);
            (d3d12ScCompute, computeMsPerDispatch) = RunSurfaceCacheUnifiedTest(device, RayTracingBackend.Compute, d3d12ReadBuf);
        }

        // 2. Vulkan: GPU Compute Skinning BLAS Refit + SurfaceCacheUnified Hardware
        using (var device = new VulkanGraphicsDevice(new GraphicsDeviceOptions { EnableValidation = false }))
        {
            device.Initialize(null);
            Func<IGraphicsDevice, GraphicsTexture, byte[]> vkReadTex = (dev, tex) =>
            {
                var d = (VulkanGraphicsDevice)dev;
                return d.ReadTexture2D(d.Images[tex.Handle], 4);
            };
            Func<IGraphicsDevice, GraphicsBuffer, int, byte[]> vkReadBuf = (dev, buf, len) =>
            {
                var d = (VulkanGraphicsDevice)dev;
                return d.ReadBuffer(d.Buffers[buf.Handle], 0, len);
            };

            if (RayTracingContext.IsBackendSupported(RayTracingBackend.Hardware, device))
            {
                (_, vulkanBentHw) = RunSkinnedColumnTest(device, RayTracingBackend.Hardware, vkReadTex);
                (vulkanScHw, _) = RunSurfaceCacheUnifiedTest(device, RayTracingBackend.Hardware, vkReadBuf);
            }
        }

        // Validate GPU Skinning BLAS Refit parity across D3D12 HWRT, Vulkan HWRT, and Compute BVH!
        Assert.NotNull(d3d12BentCompute);
        if (d3d12Rest != null && d3d12BentHw != null)
        {
            int bentDelta = CountChangedPixels(d3d12Rest, d3d12BentHw, threshold: 10);
            _output.WriteLine($"GPU Skinning BLAS Refit (D3D12 HWRT): rest vs bent changed {bentDelta} pixels.");
            Assert.True(bentDelta > 500, $"Expected >500 changed pixels when bending skinned mesh, got {bentDelta}.");

            AssertImageParity("D3D12-GpuSkin-HWRT", d3d12BentHw, "D3D12-CpuSkin-ComputeBVH", d3d12BentCompute!);
            if (vulkanBentHw != null)
                AssertImageParity("D3D12-GpuSkin-HWRT", d3d12BentHw, "Vulkan-GpuSkin-HWRT", vulkanBentHw);
        }

        // Validate SurfaceCacheUnified GI physics & cross-backend parity!
        Assert.NotNull(d3d12ScCompute);
        ValidateSurfaceCachePatches("D3D12-SurfaceCache-Compute", d3d12ScCompute!);

        if (d3d12ScHw != null)
        {
            ValidateSurfaceCachePatches("D3D12-SurfaceCache-HWRT", d3d12ScHw);
            AssertPatchParity("D3D12-SC-HWRT", d3d12ScHw, "D3D12-SC-Compute", d3d12ScCompute!);
            _output.WriteLine($"SurfaceCacheUnified 256-patch dispatch benchmark: Hardware={hwMsPerDispatch:F3} ms vs Compute={computeMsPerDispatch:F3} ms");
        }
        if (vulkanScHw != null)
        {
            ValidateSurfaceCachePatches("Vulkan-SurfaceCache-HWRT", vulkanScHw);
            if (d3d12ScHw != null)
                AssertPatchParity("D3D12-SC-HWRT", d3d12ScHw, "Vulkan-SC-HWRT", vulkanScHw);
        }

        // Save 4-panel visual acceptance PNG: Rest | Bent D3D12 HWRT | Bent Vulkan HWRT | SurfaceCache GI Floor Irradiance
        string? repoRoot = FindRepoRoot();
        if (repoRoot != null)
        {
            byte[] giPanel = RenderSurfaceCachePatchHeatmap(d3d12ScHw ?? d3d12ScCompute!, 16, 16, (int)ImageSize);
            string outPath = Path.Combine(repoRoot, "docs", "superpowers", "evidence", "raytracing",
                "rt3-surfacecache-hwrt-and-skinning.png");
            Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
            WriteQuadPanelPng(
                outPath,
                (int)ImageSize,
                (int)ImageSize,
                d3d12Rest ?? d3d12BentCompute!,
                d3d12BentHw ?? d3d12BentCompute!,
                vulkanBentHw ?? d3d12BentCompute!,
                giPanel);
            _output.WriteLine($"Saved RT-3 acceptance visual: {outPath}");
        }
    }

    private (byte[] RestPixels, byte[] BentPixels) RunSkinnedColumnTest(
        IGraphicsDevice device,
        RayTracingBackend backend,
        Func<IGraphicsDevice, GraphicsTexture, byte[]> readTex)
    {
        using var ctx = new RayTracingContext(backend, device);
        using IRayTracingAccelStruct accel = ctx.CreateAccelerationStructure(
            AccelerationStructureBuildFlags.PreferFastBuild | AccelerationStructureBuildFlags.AllowUpdate);
        using IRayTracingShader shader = ctx.CreateShaderFromSource("Test/RT3SkinnedPreview", SkinnedPreviewUnifiedHlsl);

        // Static floor plane under the skinned column so we also see its bent shadow!
        CreateFloorQuad(out Float3[] floorPos, out Float3[] floorNrm, out uint[] floorIdx);
        var floorDesc = RayTracingMeshInstanceDesc.Create(
            floorPos, floorIdx, Float4x4.Identity,
            new RayTracingMaterialDesc { Albedo = new Float3(0.70f, 0.72f, 0.75f), Roughness = 0.85f, Opacity = 1f },
            normals: floorNrm);
        accel.AddInstance(in floorDesc);

        // Rigged 2-bone vertical segmented column (y in [0, 1.5]): bone 1 = base, bone 2 = upper arm (1-based!).
        CreateSkinnedColumnMesh(
            out Float3[] colPos, out Float3[] colNrm, out uint[] colIdx,
            out Float4[] boneIdx, out Float4[] boneWgt);

        var colDesc = RayTracingMeshInstanceDesc.Create(
            colPos, colIdx, Float4x4.Identity,
            new RayTracingMaterialDesc { Albedo = new Float3(0.24f, 0.62f, 0.92f), Roughness = 0.45f, Opacity = 1f },
            normals: colNrm);
        colDesc.IsDynamicGeometry = true;
        int colHandle = accel.AddInstance(in colDesc);

        using var outTex = new GraphicsTexture(TextureType.Texture2D, TextureImageFormat.Color4b, 1, enableRandomWrite: true);

        // Frame 0: Identity skinning matrices (straight vertical column).
        Float4x4[] restBones = [Float4x4.Identity, Float4x4.Identity];
        accel.UpdateInstanceSkinning(colHandle, boneIdx, boneWgt, restBones);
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
        byte[] restPixels = readTex(device, outTex);

        // Frame 1: Bend upper bone (bone 2) by 55 degrees around Z pivot at y = 0.65 (triggers GPU skinning + BLAS refit!).
        float angle = -55f * MathF.PI / 180f;
        Float4x4 pivotToOrigin = Float4x4.CreateTranslation(new Float3(0f, -0.65f, 0f));
        Float4x4 rotZ = CreateRotationZ(angle);
        Float4x4 originToPivot = Float4x4.CreateTranslation(new Float3(0f, 0.65f, 0f));
        Float4x4 upperBone = originToPivot * rotZ * pivotToOrigin;

        Float4x4[] bentBones = [Float4x4.Identity, upperBone];
        accel.UpdateInstanceSkinning(colHandle, boneIdx, boneWgt, bentBones);
        using (var cmd = Graphics.GetCommandBuffer())
        {
            accel.Build(cmd);
            shader.SetStorageTexture(cmd, "_OutTex", outTex);
            shader.Dispatch(cmd, accel, ImageSize, ImageSize);
            cmd.ResourceBarrier(GpuBarrierKind.ComputeWriteToSample, outTex);
            device.Execute(cmd, wait: true);
        }
        byte[] bentPixels = readTex(device, outTex);
        return (restPixels, bentPixels);
    }

    private (SurfaceCachePatchGpu[] Patches, double AvgMsPerDispatch) RunSurfaceCacheUnifiedTest(
        IGraphicsDevice device,
        RayTracingBackend backend,
        Func<IGraphicsDevice, GraphicsBuffer, int, byte[]> readBuf)
    {
        using var ctx = new RayTracingContext(backend, device);
        using IRayTracingAccelStruct accel = ctx.CreateAccelerationStructure(AccelerationStructureBuildFlags.PreferFastTrace);

        Shader scShaderAsset = Shader.LoadDefault(DefaultShader.SurfaceCacheUnified);
        string hlsl = scShaderAsset.GetPass("EstimateUnified").HlslComputeSource;
        using IRayTracingShader scShader = ctx.CreateShaderFromSource("Test/RT3SurfaceCacheUnified", hlsl);

        // Cornell Box walls + central blocker for Surface Cache multi-bounce color bleeding & shadow test.
        CreateUnitCubeArrays(out Float3[] cubePos, out Float3[] cubeNrm, out uint[] cubeIdx);
        var cubeKey = new object();
        AddBox(accel, cubePos, cubeNrm, cubeIdx, cubeKey, new Float3(0f, -1.05f, 0f), new Float3(2.2f, 0.1f, 2.2f), new Float3(0.75f, 0.75f, 0.75f));
        AddBox(accel, cubePos, cubeNrm, cubeIdx, cubeKey, new Float3(0f,  1.05f, 0f), new Float3(2.2f, 0.1f, 2.2f), new Float3(0.75f, 0.75f, 0.75f));
        AddBox(accel, cubePos, cubeNrm, cubeIdx, cubeKey, new Float3(0f,  0f, -1.05f), new Float3(2.2f, 2.2f, 0.1f), new Float3(0.75f, 0.75f, 0.75f));
        AddBox(accel, cubePos, cubeNrm, cubeIdx, cubeKey, new Float3(-1.05f, 0f, 0f), new Float3(0.1f, 2.2f, 2.2f), new Float3(0.90f, 0.08f, 0.06f)); // Red left wall
        AddBox(accel, cubePos, cubeNrm, cubeIdx, cubeKey, new Float3( 1.05f, 0f, 0f), new Float3(0.1f, 2.2f, 2.2f), new Float3(0.08f, 0.88f, 0.12f)); // Green right wall
        // Floating shadow caster above center of floor (blocks direct ceiling light at floor center).
        AddBox(accel, cubePos, cubeNrm, cubeIdx, cubeKey, new Float3(0f, -0.35f, 0f), new Float3(0.55f, 0.12f, 0.55f), new Float3(0.45f, 0.45f, 0.45f));

        // 16x16 = 256 surface patches covering the floor y = -0.995, x/z in [-0.9, 0.9].
        const int grid = 16;
        const int patchCount = grid * grid;
        var initPatches = new SurfaceCachePatchGpu[patchCount];
        for (int gz = 0; gz < grid; gz++)
        {
            for (int gx = 0; gx < grid; gx++)
            {
                float x = -0.90f + (gx + 0.5f) * (1.80f / grid);
                float z = -0.90f + (gz + 0.5f) * (1.80f / grid);
                initPatches[gz * grid + gx] = new SurfaceCachePatchGpu
                {
                    Position = new Float4(x, -0.995f, z, 0f),
                    Normal = new Float4(0f, 1f, 0f, 0f),
                    IrradianceConfidence = new Float4(0f, 0f, 0f, 0f),
                };
            }
        }

        // Ceiling neutral-white point light (casts shadows onto floor and bounces symmetrically off red/green walls!).
        SurfaceCacheGpuLight[] lights =
        [
            new SurfaceCacheGpuLight
            {
                TypePos = new Float4(1f, 0f, 0.85f, 0f),
                DirRange = new Float4(0f, -1f, 0f, 8f),
                ColorIntensity = new Float4(1f, 1f, 1f, 4.5f),
                SpotShadow = new Float4(-1f, 1f, 1f, 0f),
            },
        ];

        SurfaceCacheGpuEstimateParams[] pArr =
        [
            new SurfaceCacheGpuEstimateParams
            {
                SkyAndIntensity = new Float4(0.05f, 0.05f, 0.06f, 0.2f),
                CountsAndFlags = new Float4(patchCount, lights.Length, 0f, 1f), // multiBounce = 1
                SliceRange = new Float4(0f, patchCount, 0f, 0f),
            },
        ];

        using var paramsBuf = new GraphicsBuffer(BufferType.StructuredBuffer, (uint)(Marshal.SizeOf<SurfaceCacheGpuEstimateParams>()), (uint)Marshal.SizeOf<SurfaceCacheGpuEstimateParams>(), device);
        using var lightsBuf = new GraphicsBuffer(BufferType.StructuredBuffer, (uint)(Marshal.SizeOf<SurfaceCacheGpuLight>()), (uint)Marshal.SizeOf<SurfaceCacheGpuLight>(), device);
        using var patchesBuf = new GraphicsBuffer(BufferType.StructuredBuffer, (uint)(patchCount * Marshal.SizeOf<SurfaceCachePatchGpu>()), (uint)Marshal.SizeOf<SurfaceCachePatchGpu>(), device);

        using (var cmd = Graphics.GetCommandBuffer())
        {
            cmd.EncodeCreateBuffer(paramsBuf, false, MemoryMarshal.AsBytes(pArr.AsSpan()));
            cmd.EncodeCreateBuffer(lightsBuf, false, MemoryMarshal.AsBytes(lights.AsSpan()));
            cmd.EncodeCreateBuffer(patchesBuf, false, MemoryMarshal.AsBytes(initPatches.AsSpan()));
            accel.Build(cmd);
            scShader.SetBuffer(cmd, "_Params", paramsBuf);
            scShader.SetBuffer(cmd, "_Lights", lightsBuf);
            scShader.SetBuffer(cmd, "_Patches", patchesBuf);
            scShader.Dispatch(cmd, accel, (uint)patchCount, 1u, 1u);
            cmd.ResourceBarrier(GpuBarrierKind.ComputeToPixel, patchesBuf);
            device.Execute(cmd, wait: true);
        }

        byte[] rawBytes = readBuf(device, patchesBuf, patchCount * Marshal.SizeOf<SurfaceCachePatchGpu>());
        var result = new SurfaceCachePatchGpu[patchCount];
        MemoryMarshal.Cast<byte, SurfaceCachePatchGpu>(rawBytes).CopyTo(result);

        // Quick 20-dispatch throughput benchmark (measuring steady-state ray tracing dispatch on already-built AS).
        const int benchIters = 20;
        long t0 = Stopwatch.GetTimestamp();
        using (var cmd = Graphics.GetCommandBuffer())
        {
            for (int it = 0; it < benchIters; it++)
            {
                scShader.SetBuffer(cmd, "_Params", paramsBuf);
                scShader.SetBuffer(cmd, "_Lights", lightsBuf);
                scShader.SetBuffer(cmd, "_Patches", patchesBuf);
                scShader.Dispatch(cmd, accel, (uint)patchCount, 1u, 1u);
                cmd.ResourceBarrier(GpuBarrierKind.ComputeToCompute, patchesBuf);
            }
            device.Execute(cmd, wait: true);
        }
        double avgMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds / benchIters;
        return (result, avgMs);
    }

    private void ValidateSurfaceCachePatches(string label, SurfaceCachePatchGpu[] patches)
    {
        // Left-side floor patch near red wall (gx=1, gz=8): warm red bounce > green bounce.
        Float4 leftIrr = patches[8 * 16 + 1].IrradianceConfidence;
        // Right-side floor patch near green wall (gx=14, gz=8): green bounce > red bounce.
        Float4 rightIrr = patches[8 * 16 + 14].IrradianceConfidence;
        // Center floor patch directly under blocker (gx=8, gz=8): shadowed, much dimmer than unshadowed corner (gx=2, gz=2).
        Float4 centerShadowed = patches[8 * 16 + 8].IrradianceConfidence;
        Float4 unshadowed = patches[2 * 16 + 8].IrradianceConfidence;

        _output.WriteLine(
            $"[{label}] LeftRedWall=({leftIrr.X:F3},{leftIrr.Y:F3},{leftIrr.Z:F3}), " +
            $"RightGreenWall=({rightIrr.X:F3},{rightIrr.Y:F3},{rightIrr.Z:F3}), " +
            $"ShadowedCenter=({centerShadowed.X:F3},{centerShadowed.Y:F3},{centerShadowed.Z:F3}), " +
            $"Unshadowed=({unshadowed.X:F3},{unshadowed.Y:F3},{unshadowed.Z:F3})");

        Assert.True(leftIrr.X > leftIrr.Y + 0.02f && leftIrr.X > leftIrr.Z + 0.02f,
            $"{label}: Expected red multi-bounce color bleeding near red wall, got ({leftIrr.X},{leftIrr.Y},{leftIrr.Z}).");
        Assert.True(rightIrr.Y > rightIrr.X + 0.02f && rightIrr.Y > rightIrr.Z + 0.02f,
            $"{label}: Expected green multi-bounce color bleeding near green wall, got ({rightIrr.X},{rightIrr.Y},{rightIrr.Z}).");

        float centerLum = centerShadowed.X + centerShadowed.Y + centerShadowed.Z;
        float litLum = unshadowed.X + unshadowed.Y + unshadowed.Z;
        Assert.True(centerLum < litLum * 0.45f,
            $"{label}: Expected center patch under occluder ({centerLum:F3}) to be strongly shadowed vs unshadowed ({litLum:F3}).");
    }

    private void AssertPatchParity(string labelA, SurfaceCachePatchGpu[] a, string labelB, SurfaceCachePatchGpu[] b)
    {
        Assert.Equal(a.Length, b.Length);
        double sumAbs = 0;
        float maxAbs = 0f;
        for (int i = 0; i < a.Length; i++)
        {
            float dx = MathF.Abs(a[i].IrradianceConfidence.X - b[i].IrradianceConfidence.X);
            float dy = MathF.Abs(a[i].IrradianceConfidence.Y - b[i].IrradianceConfidence.Y);
            float dz = MathF.Abs(a[i].IrradianceConfidence.Z - b[i].IrradianceConfidence.Z);
            sumAbs += dx + dy + dz;
            maxAbs = MathF.Max(maxAbs, MathF.Max(dx, MathF.Max(dy, dz)));
        }
        double meanAbs = sumAbs / (a.Length * 3.0);
        _output.WriteLine($"SurfaceCache Patch Parity {labelA} vs {labelB}: meanAbs={meanAbs:F5}, maxAbs={maxAbs:F5}");
        Assert.True(meanAbs < 0.015, $"{labelA} vs {labelB} mean irradiance diff {meanAbs:F5} exceeded 0.015.");
    }

    private void AssertImageParity(string labelA, byte[] a, string labelB, byte[] b)
    {
        Assert.Equal(a.Length, b.Length);
        int pixelCount = a.Length / 4;
        long totalDiff = 0;
        int within2 = 0;
        for (int i = 0; i < pixelCount; i++)
        {
            int o = i * 4;
            int dr = Math.Abs(a[o] - b[o]);
            int dg = Math.Abs(a[o + 1] - b[o + 1]);
            int db = Math.Abs(a[o + 2] - b[o + 2]);
            totalDiff += dr + dg + db;
            if (Math.Max(dr, Math.Max(dg, db)) <= 2) within2++;
        }
        double meanDiff = totalDiff / (double)(pixelCount * 3);
        double pctWithin2 = 100.0 * within2 / pixelCount;
        _output.WriteLine($"Image Parity {labelA} vs {labelB}: meanDiff={meanDiff:F3}/255, within<=2={pctWithin2:F2}%");
        Assert.True(meanDiff < 1.0, $"{labelA} vs {labelB} mean diff {meanDiff:F3} exceeded 1.0/255.");
        Assert.True(pctWithin2 >= 98.5, $"{labelA} vs {labelB} only {pctWithin2:F2}% pixels within <=2/255.");
    }

    private static int CountChangedPixels(byte[] a, byte[] b, int threshold)
    {
        int changed = 0;
        for (int i = 0; i < a.Length; i += 4)
        {
            if (Math.Abs(a[i] - b[i]) > threshold
                || Math.Abs(a[i + 1] - b[i + 1]) > threshold
                || Math.Abs(a[i + 2] - b[i + 2]) > threshold)
                changed++;
        }
        return changed;
    }

    private static byte[] RenderSurfaceCachePatchHeatmap(SurfaceCachePatchGpu[] patches, int gridW, int gridH, int outSize)
    {
        byte[] rgba = new byte[outSize * outSize * 4];
        for (int y = 0; y < outSize; y++)
        {
            float v = (y + 0.5f) / outSize * (gridH - 1);
            int y0 = Math.Clamp((int)v, 0, gridH - 1);
            int y1 = Math.Min(y0 + 1, gridH - 1);
            float fy = v - y0;
            for (int x = 0; x < outSize; x++)
            {
                float u = (x + 0.5f) / outSize * (gridW - 1);
                int x0 = Math.Clamp((int)u, 0, gridW - 1);
                int x1 = Math.Min(x0 + 1, gridW - 1);
                float fx = u - x0;

                Float4 c00 = patches[y0 * gridW + x0].IrradianceConfidence;
                Float4 c10 = patches[y0 * gridW + x1].IrradianceConfidence;
                Float4 c01 = patches[y1 * gridW + x0].IrradianceConfidence;
                Float4 c11 = patches[y1 * gridW + x1].IrradianceConfidence;

                float r = Lerp(Lerp(c00.X, c10.X, fx), Lerp(c01.X, c11.X, fx), fy);
                float g = Lerp(Lerp(c00.Y, c10.Y, fx), Lerp(c01.Y, c11.Y, fx), fy);
                float b = Lerp(Lerp(c00.Z, c10.Z, fx), Lerp(c01.Z, c11.Z, fx), fy);

                // Tone-map + gamma encode.
                r = MathF.Pow(Math.Clamp(r / (1f + r), 0f, 1f), 1f / 2.2f);
                g = MathF.Pow(Math.Clamp(g / (1f + g), 0f, 1f), 1f / 2.2f);
                b = MathF.Pow(Math.Clamp(b / (1f + b), 0f, 1f), 1f / 2.2f);

                int o = (y * outSize + x) * 4;
                rgba[o + 0] = (byte)Math.Clamp((int)(r * 255f + 0.5f), 0, 255);
                rgba[o + 1] = (byte)Math.Clamp((int)(g * 255f + 0.5f), 0, 255);
                rgba[o + 2] = (byte)Math.Clamp((int)(b * 255f + 0.5f), 0, 255);
                rgba[o + 3] = 255;
            }
        }
        return rgba;
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    private static void CreateSkinnedColumnMesh(
        out Float3[] positions,
        out Float3[] normals,
        out uint[] indices,
        out Float4[] boneIndices,
        out Float4[] boneWeights)
    {
        const int rings = 9; // y = 0..1.5
        const int sides = 8;
        const float radius = 0.22f;
        const float height = 1.50f;

        positions = new Float3[rings * sides + 2];
        normals = new Float3[positions.Length];
        boneIndices = new Float4[positions.Length];
        boneWeights = new Float4[positions.Length];

        for (int r = 0; r < rings; r++)
        {
            float t = r / (float)(rings - 1);
            float y = t * height;
            // Smooth bend weight transition around mid-height (y in [0.45, 0.85]).
            float w2 = Math.Clamp((t - 0.30f) / 0.35f, 0f, 1f);
            float w1 = 1f - w2;
            for (int s = 0; s < sides; s++)
            {
                float a = s * (MathF.PI * 2f / sides);
                float cx = MathF.Cos(a);
                float sz = MathF.Sin(a);
                int vi = r * sides + s;
                positions[vi] = new Float3(cx * radius, y, sz * radius);
                normals[vi] = new Float3(cx, 0f, sz);
                // 1-based bone indices: bone 1 = root, bone 2 = upper bending segment.
                boneIndices[vi] = new Float4(1f, 2f, 0f, 0f);
                boneWeights[vi] = new Float4(w1, w2, 0f, 0f);
            }
        }

        int botCap = rings * sides;
        int topCap = botCap + 1;
        positions[botCap] = new Float3(0f, 0f, 0f);
        normals[botCap] = new Float3(0f, -1f, 0f);
        boneIndices[botCap] = new Float4(1f, 0f, 0f, 0f);
        boneWeights[botCap] = new Float4(1f, 0f, 0f, 0f);

        positions[topCap] = new Float3(0f, height, 0f);
        normals[topCap] = new Float3(0f, 1f, 0f);
        boneIndices[topCap] = new Float4(2f, 0f, 0f, 0f);
        boneWeights[topCap] = new Float4(1f, 0f, 0f, 0f);

        int sideTris = (rings - 1) * sides * 2;
        int capTris = sides * 2;
        indices = new uint[(sideTris + capTris) * 3];
        int cursor = 0;
        for (int r = 0; r < rings - 1; r++)
        {
            for (int s = 0; s < sides; s++)
            {
                uint sNext = (uint)((s + 1) % sides);
                uint i0 = (uint)(r * sides + s);
                uint i1 = (uint)(r * sides + sNext);
                uint i2 = (uint)((r + 1) * sides + sNext);
                uint i3 = (uint)((r + 1) * sides + s);
                indices[cursor++] = i0; indices[cursor++] = i1; indices[cursor++] = i2;
                indices[cursor++] = i0; indices[cursor++] = i2; indices[cursor++] = i3;
            }
        }
        for (int s = 0; s < sides; s++)
        {
            uint sNext = (uint)((s + 1) % sides);
            indices[cursor++] = (uint)botCap;
            indices[cursor++] = sNext;
            indices[cursor++] = (uint)s;

            uint topBase = (uint)((rings - 1) * sides);
            indices[cursor++] = (uint)topCap;
            indices[cursor++] = topBase + (uint)s;
            indices[cursor++] = topBase + sNext;
        }
    }

    private static void CreateFloorQuad(out Float3[] pos, out Float3[] nrm, out uint[] idx)
    {
        pos = [new(-3f, 0f, -3f), new(-3f, 0f, 3f), new(3f, 0f, 3f), new(3f, 0f, -3f)];
        nrm = [Float3.UnitY, Float3.UnitY, Float3.UnitY, Float3.UnitY];
        idx = [0u, 1u, 2u, 0u, 2u, 3u];
    }

    private static Float4x4 CreateRotationZ(float radians)
    {
        float c = MathF.Cos(radians);
        float s = MathF.Sin(radians);
        return new Float4x4(
            new Float4(c, s, 0f, 0f),
            new Float4(-s, c, 0f, 0f),
            new Float4(0f, 0f, 1f, 0f),
            new Float4(0f, 0f, 0f, 1f));
    }

    private static void AddBox(
        IRayTracingAccelStruct accel, Float3[] pos, Float3[] nrm, uint[] idx, object key,
        Float3 center, Float3 scale, Float3 albedo)
    {
        var l2w = new Float4x4(
            new Float4(scale.X, 0f, 0f, 0f),
            new Float4(0f, scale.Y, 0f, 0f),
            new Float4(0f, 0f, scale.Z, 0f),
            new Float4(center.X, center.Y, center.Z, 1f));
        var mat = new RayTracingMaterialDesc { Albedo = albedo, Roughness = 0.85f, Opacity = 1f };
        var desc = RayTracingMeshInstanceDesc.Create(pos, idx, in l2w, in mat, normals: nrm, meshKey: key);
        accel.AddInstance(in desc);
    }

    private static Mesh CreateCubeMeshResource()
    {
        CreateUnitCubeArrays(out Float3[] pos, out Float3[] nrm, out uint[] idx);
        var mesh = new Mesh
        {
            Vertices = pos,
            Normals = nrm,
            Indices = idx,
        };
        return mesh;
    }

    private static void CreateUnitCubeArrays(out Float3[] positions, out Float3[] normals, out uint[] indices)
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
        normals =
        [
            new(0,0,1), new(0,0,1), new(0,0,1), new(0,0,1),
            new(0,0,-1), new(0,0,-1), new(0,0,-1), new(0,0,-1),
            new(1,0,0), new(1,0,0), new(1,0,0), new(1,0,0),
            new(-1,0,0), new(-1,0,0), new(-1,0,0), new(-1,0,0),
            new(0,1,0), new(0,1,0), new(0,1,0), new(0,1,0),
            new(0,-1,0), new(0,-1,0), new(0,-1,0), new(0,-1,0),
        ];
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
            raw[rowStart] = 0;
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
        ihdr[8] = 8;
        ihdr[9] = 6;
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
        if (data.Length > 0) s.Write(data, 0, data.Length);
        uint crc = 0xFFFF_FFFFu;
        crc = UpdateCrc(crc, tag);
        crc = UpdateCrc(crc, data);
        byte[] crcBytes = new byte[4];
        WriteBigEndian(crcBytes, 0, crc ^ 0xFFFF_FFFFu);
        s.Write(crcBytes, 0, 4);
    }

    private static void WriteBigEndian(byte[] dst, int offset, uint v)
    {
        dst[offset + 0] = (byte)(v >> 24);
        dst[offset + 1] = (byte)(v >> 16);
        dst[offset + 2] = (byte)(v >> 8);
        dst[offset + 3] = (byte)v;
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
