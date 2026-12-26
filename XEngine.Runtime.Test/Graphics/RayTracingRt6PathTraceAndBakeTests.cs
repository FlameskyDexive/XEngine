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
/// RT-6 acceptance tests:
/// - RT-6a Progressive Monte Carlo Path Tracing (White Furnace energy conservation, progressive convergence,
///   thin-lens Depth of Field, camera-move auto-reset, and D3D12 vs Vulkan cross-API parity).
/// - RT-6b Unified GPU Lightmap &amp; L2 Spherical Harmonics Probe Baker (UV1 conservative rasterization,
///   seam dilation, RGBM round-trip, multi-bounce GI + shadows, Hardware RayQuery vs Compute SAH BVH speedup,
///   L2 SH directional lobe fidelity, and D3D12 vs Vulkan parity).
/// </summary>
public sealed class RayTracingRt6PathTraceAndBakeTests
{
    private const int PtSize = 128;
    private const int LmSize = 64;

    private readonly ITestOutputHelper _output;

    public RayTracingRt6PathTraceAndBakeTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void PathTracingVolume_Feature_And_GpuLightmapUtilities_ContractTests()
    {
        // Volume blending & zero-cost disabled gating
        var volA = new PathTracingVolumeComponent { Active = true, OverrideEnable = true, Enable = true, OverrideMaxDepth = true, MaxDepth = 4, OverrideApertureRadius = true, ApertureRadius = 0.0f };
        var volB = new PathTracingVolumeComponent { Active = true, OverrideEnable = true, Enable = true, OverrideMaxDepth = true, MaxDepth = 8, OverrideApertureRadius = true, ApertureRadius = 0.2f };
        volA.Interp(volB, 0.5f);
        Assert.True(volA.WantsEffect);
        Assert.Equal(8, volA.MaxDepth);
        Assert.InRange(volA.ApertureRadius, 0.09f, 0.11f);
        volA.ResetToDefault();
        Assert.False(volA.WantsEffect);

        var feature = new PathTracingRendererFeature { Enabled = false };
        Assert.False(feature.IsActiveForCurrentFrame);

        // Settings hash changes on camera move or lens change
        var s0 = PathTracingSettings.FromLookAt(128, 128, new Float3(0, 0, 3), Float3.Zero, Float3.UnitY);
        var s1 = s0;
        s1.CameraPosition = new Float3(0.1f, 0, 3);
        var s2 = s0;
        s2.ApertureRadius = 0.15f;
        Assert.Equal(PathTracingEffect.ComputeSettingsHash(in s0), PathTracingEffect.ComputeSettingsHash(in s0));
        Assert.NotEqual(PathTracingEffect.ComputeSettingsHash(in s0), PathTracingEffect.ComputeSettingsHash(in s1));
        Assert.NotEqual(PathTracingEffect.ComputeSettingsHash(in s0), PathTracingEffect.ComputeSettingsHash(in s2));

        // UV1 conservative rasterization of a unit floor quad into a 16x16 atlas
        var floorMesh = CreateQuadMesh(new Float3(-1, -1, -1), new Float3(1, -1, -1), new Float3(1, -1, 1), new Float3(-1, -1, 1), Float3.UnitY);
        var texels = new GpuBakeTexel[16 * 16];
        var coverage = new byte[16 * 16];
        int covered = GpuLightmapBaker.RasterizeMeshToAtlasGrid(
            floorMesh, Float4x4.Identity, new Float2(0.5f, 0.5f), new Float2(0.25f, 0.25f), 16, 16, texels, coverage);
        // 0.5x0.5 quad in 16x16 atlas = 8x8 interior + conservative border -> up to ~11x11=121 texels
        Assert.InRange(covered, 64, 144);
        // Center texel (8,8) maps to uv=(0.53125,0.53125) -> local UV=(0.5625,0.5625) -> world y=-1, normal=+Y
        int cIdx = 8 * 16 + 8;
        Assert.Equal((byte)1, coverage[cIdx]);
        Assert.InRange(texels[cIdx].PosValid.Y, -1.01f, -0.99f);
        Assert.InRange(texels[cIdx].Normal.Y, 0.99f, 1.01f);

        // Dilation fills uncovered neighbors around covered region without overwriting interior texels
        var irr = new Float4[16 * 16];
        for (int i = 0; i < irr.Length; i++)
            if (coverage[i] != 0) irr[i] = new Float4(0.8f, 0.4f, 0.2f, 1f);
        int preNonZero = CountNonZero(irr);
        GpuLightmapBaker.DilateIrradianceGrid(irr, coverage, 16, 16, 2);
        int postNonZero = CountNonZero(irr);
        Assert.True(postNonZero > preNonZero, $"Expected dilation to fill gutter texels ({preNonZero} -> {postNonZero}).");
        Assert.InRange(irr[cIdx].X, 0.799f, 0.801f);

        // RGBM encode/decode round-trip (LDR + HDR)
        var hdr = new[] { new Float4(0.5f, 0.25f, 0.1f, 1f), new Float4(6.2f, 3.1f, 1.55f, 1f) };
        byte[] rgbm = GpuLightmapBaker.EncodeRGBM(hdr, 2, 1, 8f);
        for (int i = 0; i < 2; i++)
        {
            float a = rgbm[i * 4 + 3] / 255f;
            float r = (rgbm[i * 4 + 0] / 255f) * a * 8f;
            float g = (rgbm[i * 4 + 1] / 255f) * a * 8f;
            float b = (rgbm[i * 4 + 2] / 255f) * a * 8f;
            Assert.InRange(MathF.Abs(r - hdr[i].X), 0f, 0.04f);
            Assert.InRange(MathF.Abs(g - hdr[i].Y), 0f, 0.04f);
            Assert.InRange(MathF.Abs(b - hdr[i].Z), 0f, 0.04f);
        }

        // L2 SH unpacking: constant radiance (1, 0.5, 0.25) -> C0 = L / K0
        const float k0 = 0.2820947918f;
        var rawSh = new Float4[9];
        rawSh[0] = new Float4(1f / k0, 0.5f / k0, 0.25f / k0, 0f);
        var unpacked = GpuLightmapBaker.UnpackProbeSH(rawSh, 1);
        Float3 eval = unpacked[0].Evaluate(Float3.NormalizeSafe(new Float3(1, 2, -1), Float3.UnitY));
        Assert.InRange(eval.X, 0.99f, 1.01f);
        Assert.InRange(eval.Y, 0.49f, 0.51f);
        Assert.InRange(eval.Z, 0.24f, 0.26f);
    }

    [Fact]
    public void PathTracing_WhiteFurnace_ProgressiveConvergence_And_GpuLightmapBake_ValidateAcrossD3D12AndVulkan()
    {
        if (!OperatingSystem.IsWindows())
            return;

        Rt6BackendResults? d3d12Hw = null;
        Rt6BackendResults? d3d12Compute = null;
        Rt6BackendResults? vulkanHw = null;

        // 1) D3D12 Hardware RayQuery + Compute SAH BVH
        using (var device = new D3D12GraphicsDevice(new GraphicsDeviceOptions { EnableValidation = false }))
        {
            device.Initialize(null);
            Func<IGraphicsDevice, GraphicsTexture, uint, uint, byte[]> readTex = (dev, tex, w, h) =>
            {
                var d = (D3D12GraphicsDevice)dev;
                var res = d.Textures[tex.Handle];
                return d.ReadTexture2D(res.Resource!, w, h, 16, res.State);
            };

            if (RayTracingContext.IsBackendSupported(RayTracingBackend.Hardware, device))
                d3d12Hw = RunRt6Suite(device, RayTracingBackend.Hardware, readTex);

            d3d12Compute = RunRt6Suite(device, RayTracingBackend.Compute, readTex);
        }

        // 2) Vulkan VK_KHR_ray_query
        using (var device = new VulkanGraphicsDevice(new GraphicsDeviceOptions { EnableValidation = false }))
        {
            device.Initialize(null);
            Func<IGraphicsDevice, GraphicsTexture, uint, uint, byte[]> readTex = (dev, tex, w, h) =>
            {
                var d = (VulkanGraphicsDevice)dev;
                return d.ReadTexture2D(d.Images[tex.Handle], 16);
            };

            if (RayTracingContext.IsBackendSupported(RayTracingBackend.Hardware, device))
                vulkanHw = RunRt6Suite(device, RayTracingBackend.Hardware, readTex);
        }

        Assert.NotNull(d3d12Compute);
        var primary = d3d12Hw ?? d3d12Compute!;

        // --- Report metrics ---
        if (d3d12Hw != null)
        {
            double lmSpeedup = d3d12Compute!.LightmapBakeMs / Math.Max(d3d12Hw.LightmapBakeMs, 0.001);
            _output.WriteLine($"[RT-6] D3D12 HWRT: FurnaceMean={d3d12Hw.WhiteFurnaceMean:F4} PT1Var={d3d12Hw.Pt1FloorVariance:F5} PT64Var={d3d12Hw.Pt64FloorVariance:F5} LightmapMs={d3d12Hw.LightmapBakeMs:F2}ms (Compute={d3d12Compute.LightmapBakeMs:F2}ms, {lmSpeedup:F2}x)");
        }
        else
        {
            _output.WriteLine($"[RT-6] D3D12 Compute: FurnaceMean={d3d12Compute!.WhiteFurnaceMean:F4} PT1Var={d3d12Compute.Pt1FloorVariance:F5} PT64Var={d3d12Compute.Pt64FloorVariance:F5} LightmapMs={d3d12Compute.LightmapBakeMs:F2}ms");
        }

        // --- Cross-API parity (D3D12 HWRT vs Vulkan HWRT) ---
        if (d3d12Hw != null && vulkanHw != null)
        {
            float ptDiff = ComputeMeanAbsDiff(d3d12Hw.PathTrace64, vulkanHw.PathTrace64);
            float lmDiff = ComputeMeanAbsDiff(d3d12Hw.BakedLightmap, vulkanHw.BakedLightmap);
            float shDiff = ComputeShMaxDiff(d3d12Hw.BakedProbes, vulkanHw.BakedProbes);
            _output.WriteLine($"[RT-6] D3D12 HWRT vs Vulkan HWRT parity: PathTrace64={ptDiff:F6} Lightmap64={lmDiff:F6} ProbeSH={shDiff:F6}");
            Assert.True(ptDiff < 0.002f, $"D3D12 vs Vulkan PathTrace64 diverged: {ptDiff}");
            Assert.True(lmDiff < 0.002f, $"D3D12 vs Vulkan Lightmap64 diverged: {lmDiff}");
            Assert.True(shDiff < 0.005f, $"D3D12 vs Vulkan ProbeSH diverged: {shDiff}");
        }

        // --- Hardware vs Compute parity on D3D12 ---
        if (d3d12Hw != null && d3d12Compute != null)
        {
            float hwVsCompLm = ComputeMeanAbsDiff(d3d12Hw.BakedLightmap, d3d12Compute.BakedLightmap);
            _output.WriteLine($"[RT-6] D3D12 HWRT vs Compute SAH BVH Lightmap64 diff={hwVsCompLm:F6}");
            Assert.True(hwVsCompLm < 0.01f, $"HWRT vs Compute lightmap diverged: {hwVsCompLm}");
        }

        // --- Save 4-panel visual acceptance evidence PNG ---
        // [PathTrace 1spp | PathTrace 64spp | PathTrace 64spp Thin-Lens DoF | GPU Baked Lightmap 64spp]
        string evidenceDir = Path.Combine(FindRepoRoot(), "docs", "superpowers", "evidence", "raytracing");
        Directory.CreateDirectory(evidenceDir);
        string pngPath = Path.Combine(evidenceDir, "rt6-pathtracing-and-gpu-lightmap.png");

        byte[] p1 = TonemapRgba32FToRgba8(primary.PathTrace1, PtSize, PtSize, exposure: 0.72f);
        byte[] p2 = TonemapRgba32FToRgba8(primary.PathTrace64, PtSize, PtSize, exposure: 0.72f);
        byte[] p3 = TonemapRgba32FToRgba8(primary.PathTraceDof64, PtSize, PtSize, exposure: 0.72f);
        byte[] p4 = UpscaleNearestRgba8(TonemapRgba32FToRgba8(primary.BakedLightmap, LmSize, LmSize, exposure: 0.48f), LmSize, LmSize, PtSize, PtSize);

        SaveSideBySidePng(pngPath, PtSize, PtSize, p1, p2, p3, p4);
        _output.WriteLine($"[RT-6] Saved visual acceptance evidence -> {pngPath}");
        Assert.True(File.Exists(pngPath) && new FileInfo(pngPath).Length > 1024);
    }

    private sealed class Rt6BackendResults
    {
        public float WhiteFurnaceMean;
        public float Pt1FloorVariance;
        public float Pt64FloorVariance;
        public Float4[] PathTrace1 = Array.Empty<Float4>();
        public Float4[] PathTrace64 = Array.Empty<Float4>();
        public Float4[] PathTraceDof64 = Array.Empty<Float4>();
        public Float4[] BakedLightmap = Array.Empty<Float4>();
        public SphericalHarmonicsL2[] BakedProbes = Array.Empty<SphericalHarmonicsL2>();
        public double LightmapBakeMs;
    }

    private Rt6BackendResults RunRt6Suite(
        IGraphicsDevice device,
        RayTracingBackend backend,
        Func<IGraphicsDevice, GraphicsTexture, uint, uint, byte[]> readTextureRgba32F)
    {
        var results = new Rt6BackendResults();
        using var ctx = new RayTracingContext(backend, device);
        using var ptEffect = new PathTracingEffect(ctx);
        using var lmBaker = new GpuLightmapBaker(ctx);

        // =========================================================================
        // 1) WHITE FURNACE ENERGY CONSERVATION TEST (albedo=1, roughness=1, sky=1)
        // =========================================================================
        using (IRayTracingAccelStruct furnaceAs = ctx.CreateAccelerationStructure())
        {
            CreateUnitCube(out var cubePos, out var cubeNrm, out var cubeIdx);
            var whiteMat = new RayTracingMaterialDesc
            {
                Albedo = new Float3(1f, 1f, 1f),
                Roughness = 1f,
                Metallic = 0f,
                Opacity = 1f,
                Ior = 1.5f,
            };
            AddBox(furnaceAs, cubePos, cubeNrm, cubeIdx, new object(), Float3.Zero, Float3.One, 0f, in whiteMat);

            var accumA = CreateStorageTexture(device, 64, 64);
            var accumB = CreateStorageTexture(device, 64, 64);
            try
            {
                using (var buildCmd = Graphics.GetCommandBuffer())
                {
                    furnaceAs.Build(buildCmd);
                    device.Execute(buildCmd, wait: true);
                }

                var fSettings = PathTracingSettings.FromLookAt(64, 64, new Float3(0, 0, 2.2f), Float3.Zero, Float3.UnitY, fovYDegrees: 45f, minDepth: 3, maxDepth: 6);
                fSettings.EnableSky = true;
                fSettings.SkyColor = new Float3(1f, 1f, 1f);
                fSettings.MaxIntensity = 100f;

                ptEffect.ResetAccumulation();
                GraphicsTexture src = accumA, dst = accumB;
                for (int batch = 0; batch < 8; batch++)
                {
                    using var cmd = Graphics.GetCommandBuffer();
                    ptEffect.EncodeSampleBatch(cmd, furnaceAs, src, dst, in fSettings, samplesPerDispatch: 8);
                    device.Execute(cmd, wait: true);
                    (src, dst) = (dst, src);
                }
                Assert.Equal(64, ptEffect.AccumulatedSamples);

                Float4[] furnacePixels = ReadFloat4Texture(device, src, 64, 64, readTextureRgba32F);
                // Measure center pixels hitting the white matte cube AND overall image mean.
                double cubeSum = 0;
                int cubeCount = 0;
                for (int y = 20; y < 44; y++)
                {
                    for (int x = 20; x < 44; x++)
                    {
                        Float4 px = furnacePixels[y * 64 + x];
                        cubeSum += (px.X + px.Y + px.Z) / 3.0;
                        cubeCount++;
                    }
                }
                float cubeMean = (float)(cubeSum / cubeCount);
                results.WhiteFurnaceMean = cubeMean;
                Assert.InRange(cubeMean, 0.96f, 1.04f);
            }
            finally
            {
                DisposeTexture(device, accumA);
                DisposeTexture(device, accumB);
            }
        }

        // =========================================================================
        // 2) CORNELL BOX: PROGRESSIVE PATH TRACING (1spp, 64spp, DoF, Auto-Reset)
        //    + UNIFIED GPU LIGHTMAP BAKER + L2 SH PROBE BAKER
        // =========================================================================
        using IRayTracingAccelStruct cornellAs = ctx.CreateAccelerationStructure();
        BuildCornellBox(cornellAs);
        using (var buildCmd = Graphics.GetCommandBuffer())
        {
            cornellAs.Build(buildCmd);
            device.Execute(buildCmd, wait: true);
        }

        var ptAccumA = CreateStorageTexture(device, PtSize, PtSize);
        var ptAccumB = CreateStorageTexture(device, PtSize, PtSize);
        try
        {
            var ptSettings = PathTracingSettings.FromLookAt(
                PtSize, PtSize,
                eye: new Float3(0f, 0f, 2.65f),
                target: new Float3(0f, 0f, -1f),
                up: Float3.UnitY,
                fovYDegrees: 54f,
                minDepth: 3,
                maxDepth: 6);
            ptSettings.EnableSky = true;
            ptSettings.SkyColor = new Float3(0.10f, 0.11f, 0.14f);
            ptSettings.MaxIntensity = 12f;
            ptSettings.DirectLightType = PathTracingDirectLightType.Point;
            ptSettings.DirectLightPosOrDir = new Float3(0f, 0.88f, 0f);
            ptSettings.DirectLightColor = new Float3(1.65f, 1.55f, 1.40f);
            ptSettings.DirectLightRadius = 0.45f;

            // 2a) Capture 1 spp
            ptEffect.ResetAccumulation();
            using (var cmd = Graphics.GetCommandBuffer())
            {
                ptEffect.EncodeSampleBatch(cmd, cornellAs, ptAccumA, ptAccumB, in ptSettings, samplesPerDispatch: 1);
                device.Execute(cmd, wait: true);
            }
            Assert.Equal(1, ptEffect.AccumulatedSamples);
            results.PathTrace1 = ReadFloat4Texture(device, ptAccumB, PtSize, PtSize, readTextureRgba32F);

            // 2b) Progressive accumulation to 64 spp (7 more batches: 7 + 8*7 = 64)
            GraphicsTexture src = ptAccumB, dst = ptAccumA;
            int[] batches = { 7, 8, 8, 8, 8, 8, 8, 8 };
            for (int i = 0; i < batches.Length; i++)
            {
                using var cmd = Graphics.GetCommandBuffer();
                ptEffect.EncodeSampleBatch(cmd, cornellAs, src, dst, in ptSettings, samplesPerDispatch: batches[i]);
                device.Execute(cmd, wait: true);
                (src, dst) = (dst, src);
            }
            Assert.Equal(64, ptEffect.AccumulatedSamples);
            results.PathTrace64 = ReadFloat4Texture(device, src, PtSize, PtSize, readTextureRgba32F);

            // Verify convergence (spatial variance on back wall drops substantially from 1 spp -> 64 spp)
            results.Pt1FloorVariance = ComputeRegionVariance(results.PathTrace1, PtSize, 48, 80, 28, 52);
            results.Pt64FloorVariance = ComputeRegionVariance(results.PathTrace64, PtSize, 48, 80, 28, 52);
            Assert.True(results.Pt64FloorVariance < results.Pt1FloorVariance * 0.35f,
                $"[{device.Backend}/{backend}] Expected progressive variance drop: 1spp={results.Pt1FloorVariance:F5}, 64spp={results.Pt64FloorVariance:F5}");

            // Verify red/green GI color bleeding on lower-left vs lower-right floor
            Float3 leftFloor = AverageRegionRgb(results.PathTrace64, PtSize, 18, 36, 102, 118);
            Float3 rightFloor = AverageRegionRgb(results.PathTrace64, PtSize, 92, 110, 102, 118);
            Assert.True(leftFloor.X > leftFloor.Y * 1.15f,
                $"[{device.Backend}/{backend}] Expected red wall bleed on left floor: {leftFloor}");
            Assert.True(rightFloor.Y > rightFloor.X * 1.15f,
                $"[{device.Backend}/{backend}] Expected green wall bleed on right floor: {rightFloor}");

            // 2c) Auto-reset check + Thin-Lens Depth of Field (64 spp, focused on foreground glass block)
            var dofSettings = ptSettings;
            dofSettings.ApertureRadius = 0.22f;
            dofSettings.FocusDistance = 2.35f;
            // Calling EncodeSampleBatch with modified settings MUST auto-reset AccumulatedSamples from 64 -> 8!
            src = ptAccumA; dst = ptAccumB;
            using (var cmd = Graphics.GetCommandBuffer())
            {
                ptEffect.EncodeSampleBatch(cmd, cornellAs, src, dst, in dofSettings, samplesPerDispatch: 8);
                device.Execute(cmd, wait: true);
            }
            Assert.Equal(8, ptEffect.AccumulatedSamples);
            (src, dst) = (dst, src);
            for (int b = 0; b < 7; b++)
            {
                using var cmd = Graphics.GetCommandBuffer();
                ptEffect.EncodeSampleBatch(cmd, cornellAs, src, dst, in dofSettings, samplesPerDispatch: 8);
                device.Execute(cmd, wait: true);
                (src, dst) = (dst, src);
            }
            Assert.Equal(64, ptEffect.AccumulatedSamples);
            results.PathTraceDof64 = ReadFloat4Texture(device, src, PtSize, PtSize, readTextureRgba32F);
        }
        finally
        {
            DisposeTexture(device, ptAccumA);
            DisposeTexture(device, ptAccumB);
        }

        // =========================================================================
        // 3) UNIFIED GPU LIGHTMAP BAKER (64x64 Floor Atlas, 64 spp, 3 bounces)
        // =========================================================================
        var floorQuad = CreateQuadMesh(
            new Float3(-1f, -0.999f, -1f),
            new Float3(1f, -0.999f, -1f),
            new Float3(1f, -0.999f, 1f),
            new Float3(-1f, -0.999f, 1f),
            Float3.UnitY);
        var lmTexels = new GpuBakeTexel[LmSize * LmSize];
        var lmCoverage = new byte[LmSize * LmSize];
        int lmCovered = GpuLightmapBaker.RasterizeMeshToAtlasGrid(
            floorQuad, Float4x4.Identity, Float2.One, Float2.Zero, LmSize, LmSize, lmTexels, lmCoverage);
        Assert.Equal(LmSize * LmSize, lmCovered);

        var bakeLights = new[]
        {
            GpuBakeLight.Point(new Float3(0f, 0.85f, 0f), new Float3(1.0f, 0.96f, 0.90f), intensity: 2.8f, range: 6f, castShadows: true),
        };
        var bakeOptions = new GpuLightmapBakeOptions
        {
            Bounces = 3,
            Samples = 64,
            SamplesPerPass = 16,
            ProbeSamples = 256,
            SkyColor = Float3.Zero,
            SkyIntensity = 0f,
            IgnoreAlbedo = false,
            DoBackfaceCull = false,
            DilatePixels = 2,
            MaxRgbMRange = 8f,
        };

        // Warmup shader compile before timing the bake.
        _ = lmBaker.BakeTexelsSync(cornellAs, lmTexels.AsSpan(0, 64), bakeLights, new GpuLightmapBakeOptions { Bounces = 1, Samples = 1, SamplesPerPass = 1 });

        var sw = Stopwatch.StartNew();
        Float4[] bakedFloor = lmBaker.BakeTexelsSync(cornellAs, lmTexels, bakeLights, in bakeOptions);
        sw.Stop();
        results.LightmapBakeMs = sw.Elapsed.TotalMilliseconds;
        results.BakedLightmap = bakedFloor;

        // Verify shadow under the left gold box (x in [-0.62,-0.10], z in [-0.55,-0.03] -> u in [0.19,0.45], v in [0.22,0.48])
        // vs sunlit front-center floor (x in [-0.2,0.2], z in [0.45,0.85] -> u in [0.4,0.6], v in [0.72,0.92]).
        Float3 underLeftBox = AverageRegionRgb(bakedFloor, LmSize, 14, 26, 16, 28);
        Float3 sunlitCenter = AverageRegionRgb(bakedFloor, LmSize, 26, 38, 48, 58);
        float lumShadow = Luminance(underLeftBox);
        float lumLit = Luminance(sunlitCenter);
        Assert.True(lumLit > lumShadow * 2.5f,
            $"[{device.Backend}/{backend}] Expected crisp GPU-baked blocker shadow: lit={lumLit:F3}, shadow={lumShadow:F3}");

        // Verify multi-bounce color bleeding in baked lightmap (near left red wall vs near right green wall)
        Float3 lmNearRed = AverageRegionRgb(bakedFloor, LmSize, 2, 8, 40, 56);
        Float3 lmNearGreen = AverageRegionRgb(bakedFloor, LmSize, 56, 62, 40, 56);
        Assert.True(lmNearRed.X > lmNearRed.Y * 1.15f,
            $"[{device.Backend}/{backend}] Expected red bounce in GPU lightmap near red wall: {lmNearRed}");
        Assert.True(lmNearGreen.Y > lmNearGreen.X * 1.15f,
            $"[{device.Backend}/{backend}] Expected green bounce in GPU lightmap near green wall: {lmNearGreen}");

        // =========================================================================
        // 4) UNIFIED GPU L2 SPHERICAL HARMONICS LIGHT PROBE BAKER (9 probes)
        // =========================================================================
        var probes = new[]
        {
            new Float3(-0.75f, 0.0f, 0.35f), // 0: near red wall
            new Float3( 0.00f, 0.0f, 0.35f), // 1: center
            new Float3( 0.75f, 0.0f, 0.35f), // 2: near green wall
            new Float3(-0.75f, 0.5f, 0.35f),
            new Float3( 0.00f, 0.5f, 0.35f),
            new Float3( 0.75f, 0.5f, 0.35f),
            new Float3(-0.75f,-0.5f, 0.35f),
            new Float3( 0.00f,-0.5f, 0.35f),
            new Float3( 0.75f,-0.5f, 0.35f),
        };
        SphericalHarmonicsL2[] bakedSh = lmBaker.BakeProbesSync(cornellAs, probes, bakeLights, in bakeOptions, seed: 7);
        results.BakedProbes = bakedSh;

        // Probe 0 (near red wall) facing -X (toward red wall) must be warmer (R > G);
        // Probe 2 (near green wall) facing +X (toward green wall) must be greener (G > R);
        // Probe 1 (center) facing +Y (toward emissive ceiling) must be brighter than facing -Y (floor).
        Float3 pRedFacingRed = bakedSh[0].Evaluate(new Float3(-1f, 0f, 0f));
        Float3 pGreenFacingGreen = bakedSh[2].Evaluate(new Float3(1f, 0f, 0f));
        Float3 pCenterUp = bakedSh[1].Evaluate(Float3.UnitY);
        Float3 pCenterDown = bakedSh[1].Evaluate(-Float3.UnitY);

        Assert.True(pRedFacingRed.X > pRedFacingRed.Y * 1.15f,
            $"[{device.Backend}/{backend}] Probe near red wall should show red lobe: {pRedFacingRed}");
        Assert.True(pGreenFacingGreen.Y > pGreenFacingGreen.X * 1.15f,
            $"[{device.Backend}/{backend}] Probe near green wall should show green lobe: {pGreenFacingGreen}");
        Assert.True(Luminance(pCenterUp) > Luminance(pCenterDown) * 1.3f,
            $"[{device.Backend}/{backend}] Center probe +Y ({Luminance(pCenterUp):F3}) should exceed -Y ({Luminance(pCenterDown):F3})");

        return results;
    }

    // ---- Scene & Geometry Builders ----

    private static void BuildCornellBox(IRayTracingAccelStruct accelStruct)
    {
        CreateUnitCube(out var pos, out var nrm, out var idx);
        var key = new object();

        var whiteMat = new RayTracingMaterialDesc { Albedo = new Float3(0.78f, 0.78f, 0.78f), Roughness = 0.95f, Opacity = 1f, Ior = 1.5f };
        var redMat = new RayTracingMaterialDesc { Albedo = new Float3(0.85f, 0.12f, 0.10f), Roughness = 0.95f, Opacity = 1f, Ior = 1.5f };
        var greenMat = new RayTracingMaterialDesc { Albedo = new Float3(0.12f, 0.80f, 0.15f), Roughness = 0.95f, Opacity = 1f, Ior = 1.5f };
        var emissiveMat = new RayTracingMaterialDesc { Albedo = new Float3(1f, 1f, 1f), Emission = new Float3(7.5f, 7.0f, 6.2f), Roughness = 1f, Opacity = 1f, Ior = 1.5f };
        var goldMat = new RayTracingMaterialDesc { Albedo = new Float3(0.96f, 0.78f, 0.32f), Roughness = 0.24f, Metallic = 0.85f, Opacity = 1f, Ior = 1.5f };
        var glassMat = new RayTracingMaterialDesc { Albedo = new Float3(0.82f, 0.96f, 1.0f), Roughness = 0.02f, Metallic = 0f, Opacity = 1f, Ior = 1.5f, Transmission = 0.96f };

        // Floor, ceiling, back wall, left red wall, right green wall (thick slabs matching RT-5)
        AddBox(accelStruct, pos, nrm, idx, key, new Float3(0f, -1.05f, 0f), new Float3(2.2f, 0.1f, 2.2f), 0f, in whiteMat);
        AddBox(accelStruct, pos, nrm, idx, key, new Float3(0f,  1.05f, 0f), new Float3(2.2f, 0.1f, 2.2f), 0f, in whiteMat);
        AddBox(accelStruct, pos, nrm, idx, key, new Float3(0f, 0f, -1.05f), new Float3(2.2f, 2.2f, 0.1f), 0f, in whiteMat);
        AddBox(accelStruct, pos, nrm, idx, key, new Float3(-1.05f, 0f, 0f), new Float3(0.1f, 2.2f, 2.2f), 0f, in redMat);
        AddBox(accelStruct, pos, nrm, idx, key, new Float3( 1.05f, 0f, 0f), new Float3(0.1f, 2.2f, 2.2f), 0f, in greenMat);

        // Overhead emissive area light panel
        AddBox(accelStruct, pos, nrm, idx, key, new Float3(0f, 0.985f, 0f), new Float3(0.65f, 0.03f, 0.65f), 0f, in emissiveMat);

        // Left tall glossy gold pillar
        AddBox(accelStruct, pos, nrm, idx, key, new Float3(-0.36f, -0.45f, -0.28f), new Float3(0.52f, 1.10f, 0.52f), 0.25f, in goldMat);

        // Right foreground refractive glass cube
        AddBox(accelStruct, pos, nrm, idx, key, new Float3(0.36f, -0.68f, 0.25f), new Float3(0.52f, 0.64f, 0.52f), -0.28f, in glassMat);
    }

    private static void AddBox(
        IRayTracingAccelStruct accel, Float3[] pos, Float3[] nrm, uint[] idx, object key,
        Float3 center, Float3 scale, float yaw, in RayTracingMaterialDesc mat)
    {
        float c = MathF.Cos(yaw), s = MathF.Sin(yaw);
        var trs = new Float4x4(
            new Float4(c * scale.X, 0f, -s * scale.X, 0f),
            new Float4(0f, scale.Y, 0f, 0f),
            new Float4(s * scale.Z, 0f, c * scale.Z, 0f),
            new Float4(center.X, center.Y, center.Z, 1f));
        var desc = RayTracingMeshInstanceDesc.Create(pos, idx, in trs, in mat, normals: nrm, meshKey: key);
        accel.AddInstance(in desc);
    }

    private static void CreateUnitCube(out Float3[] positions, out Float3[] normals, out uint[] indices)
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
            uint v = f * 4, o = f * 6;
            indices[o] = v; indices[o + 1] = v + 1; indices[o + 2] = v + 2;
            indices[o + 3] = v; indices[o + 4] = v + 2; indices[o + 5] = v + 3;
        }
    }

    private static Mesh CreateQuadMesh(Float3 p0, Float3 p1, Float3 p2, Float3 p3, Float3 normal)
    {
        return new Mesh
        {
            Vertices = new[] { p0, p1, p2, p3 },
            Normals = new[] { normal, normal, normal, normal },
            UV = new[] { new Float2(0, 0), new Float2(1, 0), new Float2(1, 1), new Float2(0, 1) },
            UV2 = new[] { new Float2(0, 0), new Float2(1, 0), new Float2(1, 1), new Float2(0, 1) },
            Indices = new uint[] { 0, 1, 2, 0, 2, 3 },
        };
    }

    // ---- GPU Texture & Readback Helpers ----

    private static GraphicsTexture CreateStorageTexture(IGraphicsDevice device, uint width, uint height)
    {
        var tex = new GraphicsTexture(TextureType.Texture2D, TextureImageFormat.Float4, 1, enableRandomWrite: true);
        using var cmd = Graphics.GetCommandBuffer();
        cmd.EncodeCreateTexture(tex);
        cmd.EncodeAllocateTexture2D(tex, 0, width, height, 0, ReadOnlySpan<byte>.Empty);
        device.Execute(cmd, wait: true);
        return tex;
    }

    private static void DisposeTexture(IGraphicsDevice device, GraphicsTexture tex)
    {
        if (tex.Handle == 0) return;
        using var cmd = Graphics.GetCommandBuffer();
        cmd.EncodeDisposeTexture(tex);
        tex.Handle = 0;
        device.Execute(cmd, wait: true);
    }

    private static Float4[] ReadFloat4Texture(
        IGraphicsDevice device,
        GraphicsTexture tex,
        uint width,
        uint height,
        Func<IGraphicsDevice, GraphicsTexture, uint, uint, byte[]> reader)
    {
        byte[] raw = reader(device, tex, width, height);
        var arr = new Float4[width * height];
        MemoryMarshal.Cast<byte, Float4>(raw).CopyTo(arr);
        return arr;
    }

    // ---- Metrics & Image Helpers ----

    private static int CountNonZero(Float4[] arr)
    {
        int c = 0;
        for (int i = 0; i < arr.Length; i++)
            if (arr[i].X > 0f || arr[i].Y > 0f || arr[i].Z > 0f) c++;
        return c;
    }

    private static float Luminance(Float3 c) => c.X * 0.2126f + c.Y * 0.7152f + c.Z * 0.0722f;

    private static Float3 AverageRegionRgb(Float4[] pixels, int stride, int x0, int x1, int y0, int y1)
    {
        double r = 0, g = 0, b = 0;
        int n = 0;
        for (int y = y0; y < y1; y++)
        {
            for (int x = x0; x < x1; x++)
            {
                Float4 p = pixels[y * stride + x];
                r += p.X; g += p.Y; b += p.Z;
                n++;
            }
        }
        return n > 0 ? new Float3((float)(r / n), (float)(g / n), (float)(b / n)) : Float3.Zero;
    }

    private static float ComputeRegionVariance(Float4[] pixels, int stride, int x0, int x1, int y0, int y1)
    {
        double sum = 0, sumSq = 0;
        int n = 0;
        for (int y = y0; y < y1; y++)
        {
            for (int x = x0; x < x1; x++)
            {
                Float4 p = pixels[y * stride + x];
                double lum = p.X * 0.2126 + p.Y * 0.7152 + p.Z * 0.0722;
                sum += lum;
                sumSq += lum * lum;
                n++;
            }
        }
        if (n <= 1) return 0f;
        double mean = sum / n;
        return (float)Math.Max(0.0, sumSq / n - mean * mean);
    }

    private static float ComputeMeanAbsDiff(Float4[] a, Float4[] b)
    {
        int n = Math.Min(a.Length, b.Length);
        double sum = 0;
        for (int i = 0; i < n; i++)
        {
            sum += Math.Abs(a[i].X - b[i].X) + Math.Abs(a[i].Y - b[i].Y) + Math.Abs(a[i].Z - b[i].Z);
        }
        return (float)(sum / Math.Max(n * 3, 1));
    }

    private static float ComputeShMaxDiff(SphericalHarmonicsL2[] a, SphericalHarmonicsL2[] b)
    {
        int n = Math.Min(a.Length, b.Length);
        float maxD = 0f;
        Float3[] dirs = { Float3.UnitX, -Float3.UnitX, Float3.UnitY, -Float3.UnitY, Float3.UnitZ, -Float3.UnitZ };
        for (int i = 0; i < n; i++)
        {
            for (int d = 0; d < dirs.Length; d++)
            {
                Float3 ea = a[i].Evaluate(dirs[d]);
                Float3 eb = b[i].Evaluate(dirs[d]);
                maxD = Math.Max(maxD, MathF.Abs(ea.X - eb.X));
                maxD = Math.Max(maxD, MathF.Abs(ea.Y - eb.Y));
                maxD = Math.Max(maxD, MathF.Abs(ea.Z - eb.Z));
            }
        }
        return maxD;
    }

    private static byte[] TonemapRgba32FToRgba8(Float4[] pixels, int w, int h, float exposure)
    {
        var rgba = new byte[w * h * 4];
        for (int i = 0; i < w * h; i++)
        {
            Float4 p = pixels[i];
            float r = AcesTonemap(Math.Max(p.X * exposure, 0f));
            float g = AcesTonemap(Math.Max(p.Y * exposure, 0f));
            float b = AcesTonemap(Math.Max(p.Z * exposure, 0f));
            rgba[i * 4 + 0] = (byte)Math.Clamp((int)(MathF.Pow(r, 1f / 2.2f) * 255f + 0.5f), 0, 255);
            rgba[i * 4 + 1] = (byte)Math.Clamp((int)(MathF.Pow(g, 1f / 2.2f) * 255f + 0.5f), 0, 255);
            rgba[i * 4 + 2] = (byte)Math.Clamp((int)(MathF.Pow(b, 1f / 2.2f) * 255f + 0.5f), 0, 255);
            rgba[i * 4 + 3] = 255;
        }
        return rgba;
    }

    private static float AcesTonemap(float x)
    {
        const float a = 2.51f, b = 0.03f, c = 2.43f, d = 0.59f, e = 0.14f;
        return Math.Clamp((x * (a * x + b)) / (x * (c * x + d) + e), 0f, 1f);
    }

    private static byte[] UpscaleNearestRgba8(byte[] src, int sw, int sh, int dw, int dh)
    {
        var dst = new byte[dw * dh * 4];
        for (int y = 0; y < dh; y++)
        {
            int sy = Math.Min(sh - 1, (y * sh) / dh);
            for (int x = 0; x < dw; x++)
            {
                int sx = Math.Min(sw - 1, (x * sw) / dw);
                int si = (sy * sw + sx) * 4;
                int di = (y * dw + x) * 4;
                dst[di] = src[si]; dst[di + 1] = src[si + 1]; dst[di + 2] = src[si + 2]; dst[di + 3] = 255;
            }
        }
        return dst;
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
        for (int i = 0; i < img.Length; i += 4)
        {
            img[i] = 24; img[i + 1] = 24; img[i + 2] = 28; img[i + 3] = 255;
        }
        for (int t = 0; t < tiles.Length; t++)
        {
            int ox = t * (tileW + pad);
            byte[] src = tiles[t];
            for (int y = 0; y < tileH; y++)
            {
                Buffer.BlockCopy(src, y * tileW * 4, img, (y * outW + ox) * 4, tileW * 4);
            }
        }
        WriteMinimalPng(path, outW, outH, img);
    }

    private static void WriteMinimalPng(string path, int width, int height, byte[] rgba)
    {
        using var fs = File.Create(path);
        fs.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });

        using (var ihdr = new MemoryStream())
        {
            WriteBE32(ihdr, width);
            WriteBE32(ihdr, height);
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
        s.WriteByte((byte)((v >> 24) & 0xFF));
        s.WriteByte((byte)((v >> 16) & 0xFF));
        s.WriteByte((byte)((v >> 8) & 0xFF));
        s.WriteByte((byte)(v & 0xFF));
    }

    private static void WriteChunk(Stream s, string type, byte[] data)
    {
        WriteBE32(s, data.Length);
        byte[] typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        s.Write(typeBytes, 0, 4);
        s.Write(data, 0, data.Length);
        uint crc = Crc32(typeBytes, data);
        WriteBE32(s, unchecked((int)crc));
    }

    private static uint Crc32(byte[] type, byte[] data)
    {
        uint crc = 0xFFFFFFFFu;
        void Update(byte[] buf)
        {
            for (int i = 0; i < buf.Length; i++)
            {
                crc ^= buf[i];
                for (int b = 0; b < 8; b++)
                    crc = (crc & 1u) != 0 ? (crc >> 1) ^ 0xEDB88320u : (crc >> 1);
            }
        }
        Update(type);
        Update(data);
        return ~crc;
    }
}
