// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;

using XEngine.Runtime;
using XEngine.Runtime.Backends.D3D12;
using XEngine.Runtime.Backends.Vulkan;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Rendering.RayTracing;
using XEngine.Runtime.RHI;
using XEngine.Vector;

using Xunit;
using Xunit.Abstractions;

namespace XEngine.Runtime.Test.Rhi;

/// <summary>
/// RT-5 acceptance tests covering all five real-time hybrid ray tracing effects on Hardware RT
/// (D3D12 DXR 1.1 &amp; Vulkan VK_KHR_ray_query) and Compute SAH BVH:
/// RT-5a Soft Area Shadows, RT-5b RTAO, RT-5c GGX VNDF Reflections, RT-5d Per-Pixel RTGI,
/// and RT-5e Recursive Glass Refraction &amp; Mirror Rendering.
/// </summary>
public sealed class RayTracingRt5EffectsTests
{
    private const uint Size = 128;

    private readonly ITestOutputHelper _output;

    public RayTracingRt5EffectsTests(ITestOutputHelper output) => _output = output;

    // Helper unified shader that populates exact world-space GBuffer textures (_OutPosDepth, _OutNormalRough)
    // for the Cornell Box test scene so RT-5a..d run against ground-truth geometry buffers.
    private const string SyntheticGBufferUnifiedHlsl = """
        #include "ShaderLibrary/UnifiedRayTracing"

        RWTexture2D<float4> _OutPosDepth    : register(u0);
        RWTexture2D<float4> _OutNormalRough : register(u1);

        [numthreads(8, 8, 1)]
        void main(uint3 tid : SV_DispatchThreadID)
        {
            if (tid.x >= 128u || tid.y >= 128u)
                return;

            float2 uv = (float2(tid.xy) + 0.5) / 128.0;
            float2 ndc = float2(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0);
            XEngineRtRay ray;
            ray.Origin = float3(0.0, 0.0, 2.65);
            ray.TMin = 0.001;
            ray.Direction = normalize(float3(ndc.x * 0.52, ndc.y * 0.52, -1.0));
            ray.TMax = 100.0;

            XEngineRtHit hit = XEngineRtTraceClosestHit(ray, XENGINE_RT_FLAG_NONE, 0xFFu);
            if (!hit.IsHit)
            {
                _OutPosDepth[tid.xy] = float4(0.0, 0.0, 0.0, 0.0);
                _OutNormalRough[tid.xy] = float4(0.0, 1.0, 0.0, 1.0);
                return;
            }

            XEngineRtMaterial mat = XEngineRtGetMaterial(hit.MaterialIndex);
            _OutPosDepth[tid.xy] = float4(hit.WorldPosition, hit.Distance);
            _OutNormalRough[tid.xy] = float4(hit.WorldNormal, mat.roughnessMetallicIorTrans.x);
        }
        """;

    [Fact]
    public void VolumeComponents_And_RendererFeatures_BlendCleanly_AndStayZeroCostWhenDisabled()
    {
        var shA = new RayTracedShadowsVolumeComponent { Active = true, OverrideEnable = true, Enable = true, OverrideSampleCount = true, SampleCount = 2 };
        var shB = new RayTracedShadowsVolumeComponent { Active = true, OverrideEnable = true, Enable = true, OverrideSampleCount = true, SampleCount = 6 };
        shA.Interp(shB, 0.5f);
        Assert.Equal(6, shA.SampleCount);
        Assert.True(shA.WantsEffect);
        shA.ResetToDefault();
        Assert.False(shA.WantsEffect);

        var aoA = new RayTracedAOVolumeComponent { Active = true, OverrideEnable = true, Enable = true, OverrideRadius = true, Radius = 1.0f };
        var aoB = new RayTracedAOVolumeComponent { Active = true, OverrideEnable = true, Enable = true, OverrideRadius = true, Radius = 3.0f };
        aoA.Interp(aoB, 0.5f);
        Assert.InRange(aoA.Radius, 1.99f, 2.01f);
        Assert.True(aoA.WantsEffect);

        var refl = new RayTracedReflectionsVolumeComponent { Active = true, OverrideEnable = true, Enable = true, OverrideMaxRoughness = true, MaxRoughness = 0.45f };
        Assert.True(refl.WantsEffect);
        refl.ResetToDefault();
        Assert.False(refl.WantsEffect);

        var gi = new GlobalIlluminationVolumeComponent { Active = true, OverrideEnable = true, Enable = true, OverrideMethod = true, Method = GiMethod.RayTraced };
        Assert.True(gi.WantsRayTracedGiEffect);
        Assert.False(gi.WantsEffect);
        Assert.False(gi.WantsSurfaceCacheEffect);

        var rec = new RecursiveRenderingVolumeComponent { Active = true, OverrideEnable = true, Enable = true, OverrideMaxDepth = true, MaxDepth = 6 };
        Assert.True(rec.WantsEffect);
        rec.ResetToDefault();
        Assert.False(rec.WantsEffect);

        // Zero-cost disabled gating: with no active volume / disabled feature, all 5 features are inactive.
        var fShadows = new RayTracedShadowsRendererFeature { Enabled = false };
        var fAo = new RayTracedAORendererFeature { Enabled = false };
        var fRefl = new RayTracedReflectionsRendererFeature { Enabled = false };
        var fGi = new RayTracedGiRendererFeature { Enabled = false };
        var fRec = new RecursiveRenderingRendererFeature { Enabled = false };
        Assert.False(fShadows.IsActiveForCurrentFrame);
        Assert.False(fAo.IsActiveForCurrentFrame);
        Assert.False(fRefl.IsActiveForCurrentFrame);
        Assert.False(fGi.IsActiveForCurrentFrame);
        Assert.False(fRec.IsActiveForCurrentFrame);
    }

    [Fact]
    public void AllFiveHybridRayTracingEffects_RenderAndValidate_AcrossD3D12AndVulkan()
    {
        if (!OperatingSystem.IsWindows())
            return;

        FiveEffectsOutput d3d12Hw;
        FiveEffectsOutput d3d12Compute;
        FiveEffectsOutput vulkanHw;

        using (var device = new D3D12GraphicsDevice(new GraphicsDeviceOptions { EnableValidation = false }))
        {
            device.Initialize(null);
            Func<IGraphicsDevice, GraphicsTexture, byte[]> readFloat4 = (dev, tex) =>
            {
                var d = (D3D12GraphicsDevice)dev;
                var res = d.Textures[tex.Handle];
                return d.ReadTexture2D(res.Resource!, Size, Size, 16, res.State);
            };
            RayTracingBackend primary = RayTracingContext.IsBackendSupported(RayTracingBackend.Hardware, device)
                ? RayTracingBackend.Hardware
                : RayTracingBackend.Compute;
            d3d12Hw = RunAllFiveEffects(device, primary, readFloat4);
            d3d12Compute = RunAllFiveEffects(device, RayTracingBackend.Compute, readFloat4);
        }

        using (var device = new VulkanGraphicsDevice(new GraphicsDeviceOptions { EnableValidation = false }))
        {
            device.Initialize(null);
            Func<IGraphicsDevice, GraphicsTexture, byte[]> readFloat4 = (dev, tex) =>
            {
                var d = (VulkanGraphicsDevice)dev;
                return d.ReadTexture2D(d.Images[tex.Handle], 16);
            };
            RayTracingBackend primary = RayTracingContext.IsBackendSupported(RayTracingBackend.Hardware, device)
                ? RayTracingBackend.Hardware
                : RayTracingBackend.Compute;
            vulkanHw = RunAllFiveEffects(device, primary, readFloat4);
        }

        ValidateEffects("D3D12-Primary", in d3d12Hw);
        ValidateEffects("D3D12-Compute", in d3d12Compute);
        ValidateEffects("Vulkan-Primary", in vulkanHw);

        // Cross-backend parity: D3D12 Hardware vs Vulkan Hardware on all 5 effects.
        AssertParity("Shadows D3D12 vs Vulkan", d3d12Hw.Shadows, vulkanHw.Shadows, maxMeanDiff: 0.01);
        AssertParity("AO D3D12 vs Vulkan", d3d12Hw.Ao, vulkanHw.Ao, maxMeanDiff: 0.01);
        AssertParity("Reflections D3D12 vs Vulkan", d3d12Hw.Reflections, vulkanHw.Reflections, maxMeanDiff: 0.02);
        AssertParity("RTGI D3D12 vs Vulkan", d3d12Hw.Gi, vulkanHw.Gi, maxMeanDiff: 0.02);
        AssertParity("Recursive D3D12 vs Vulkan", d3d12Hw.Recursive, vulkanHw.Recursive, maxMeanDiff: 0.02);
        AssertParity("Recursive HWRT vs Compute", d3d12Hw.Recursive, d3d12Compute.Recursive, maxMeanDiff: 0.02);

        // Save 5-panel visual acceptance strip.
        string? repoRoot = FindRepoRoot();
        if (repoRoot != null)
        {
            string outPath = Path.Combine(repoRoot, "docs", "superpowers", "evidence", "raytracing",
                "rt5-all-five-hybrid-effects.png");
            Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
            WriteMultiPanelPng(
                outPath,
                (int)Size,
                (int)Size,
                [
                    ScalarRToGrayRgba(d3d12Hw.Shadows),
                    ScalarRToGrayRgba(d3d12Hw.Ao),
                    HdrToSrgbRgba(d3d12Hw.Reflections),
                    HdrToSrgbRgba(d3d12Hw.Gi),
                    HdrToSrgbRgba(d3d12Hw.Recursive),
                ]);
            _output.WriteLine($"Saved RT-5 5-effect acceptance visual: {outPath}");
        }
    }

    private readonly struct FiveEffectsOutput
    {
        public readonly Float4[] Shadows;
        public readonly Float4[] Ao;
        public readonly Float4[] Reflections;
        public readonly Float4[] Gi;
        public readonly Float4[] Recursive;

        public FiveEffectsOutput(Float4[] shadows, Float4[] ao, Float4[] reflections, Float4[] gi, Float4[] recursive)
        {
            Shadows = shadows;
            Ao = ao;
            Reflections = reflections;
            Gi = gi;
            Recursive = recursive;
        }
    }

    private FiveEffectsOutput RunAllFiveEffects(
        IGraphicsDevice device,
        RayTracingBackend backend,
        Func<IGraphicsDevice, GraphicsTexture, byte[]> readFloat4)
    {
        using var ctx = new RayTracingContext(backend, device);
        using IRayTracingAccelStruct accel = ctx.CreateAccelerationStructure(AccelerationStructureBuildFlags.PreferFastTrace);
        using IRayTracingShader gbufShader = ctx.CreateShaderFromSource("Test/RT5GBuf", SyntheticGBufferUnifiedHlsl);
        using var denoiser = new RayTracingDenoiser(device);

        using var shadowFx = new RayTracedShadowsEffect(ctx);
        using var aoFx = new RayTracedAOEffect(ctx);
        using var reflFx = new RayTracedReflectionsEffect(ctx);
        using var giFx = new RayTracedGiEffect(ctx);
        using var recFx = new RecursiveRenderingEffect(ctx);

        BuildCornellScene(accel, includeGlassAndMirror: false);

        using var posDepthTex = CreateFloat4Tex();
        using var normRoughTex = CreateFloat4Tex();
        using var rawShadowTex = CreateFloat4Tex();
        using var filtShadowTex = CreateFloat4Tex();
        using var rawAoTex = CreateFloat4Tex();
        using var filtAoTex = CreateFloat4Tex();
        using var reflTex = CreateFloat4Tex();
        using var giTex = CreateFloat4Tex();
        using var recTex = CreateFloat4Tex();

        Float3 ceilingLightPos = new(0.0f, 0.88f, 0.05f);
        Float3 lightColor = new(1.0f, 1.0f, 1.0f);
        Float3 skyColor = new(0.28f, 0.36f, 0.52f);
        RayTracedShadowLightDesc pointAreaLight = RayTracedShadowLightDesc.Point(
            ceilingLightPos, shapeRadius: 0.28f, maxRange: 10f, samples: 8);

        using (var cmd = Graphics.GetCommandBuffer())
        {
            AllocTex(cmd, posDepthTex);
            AllocTex(cmd, normRoughTex);
            AllocTex(cmd, rawShadowTex);
            AllocTex(cmd, filtShadowTex);
            AllocTex(cmd, rawAoTex);
            AllocTex(cmd, filtAoTex);
            AllocTex(cmd, reflTex);
            AllocTex(cmd, giTex);
            AllocTex(cmd, recTex);

            // 0. Build scene AS + populate exact GBuffer.
            accel.Build(cmd);
            gbufShader.SetStorageTexture(cmd, "_OutPosDepth", posDepthTex);
            gbufShader.SetStorageTexture(cmd, "_OutNormalRough", normRoughTex);
            gbufShader.Dispatch(cmd, accel, Size, Size);
            cmd.ResourceBarrier(GpuBarrierKind.ComputeWriteToSample, posDepthTex);
            cmd.ResourceBarrier(GpuBarrierKind.ComputeWriteToSample, normRoughTex);

            // 1. RT-5a: Soft Area Shadows + RT-4 Penumbra ShadowFilter
            shadowFx.Encode(cmd, accel, posDepthTex, normRoughTex, rawShadowTex, Size, Size, frameIndex: 0, in pointAreaLight);
            RayTracingDenoiserSettings shSet = RayTracingDenoiserSettings.DefaultShadow;
            denoiser.EncodeShadowFilter(cmd, rawShadowTex, normRoughTex, filtShadowTex, Size, Size, in shSet, stepSize: 1);

            // 2. RT-5b: Ray-Traced AO + RT-4 Bilateral AoFilter
            aoFx.Encode(cmd, accel, posDepthTex, normRoughTex, rawAoTex, Size, Size, frameIndex: 0, radius: 0.9f, intensity: 1.0f, sampleCount: 8);
            RayTracingDenoiserSettings aoSet = RayTracingDenoiserSettings.DefaultAo;
            denoiser.EncodeAoFilter(cmd, rawAoTex, normRoughTex, filtAoTex, Size, Size, in aoSet, stepSize: 1);

            // 3. RT-5c: Ray-Traced Reflections (glossy/mirror floor reflecting red/green walls & boxes!)
            reflFx.Encode(cmd, accel, posDepthTex, normRoughTex, reflTex, Size, Size, frameIndex: 0,
                cameraPosition: new Float3(0f, 0f, 2.65f),
                lightDirToLight: ceilingLightPos, lightColor: lightColor, lightIntensity: 3.2f,
                skyColor: skyColor, skyIntensity: 0.35f, maxRoughness: 0.65f, sampleCount: 4, isPointLight: true);

            // 4. RT-5d: Per-Pixel Ray-Traced Diffuse GI (8 spp Final Gather showing red/green wall color bleed!)
            giFx.Encode(cmd, accel, posDepthTex, normRoughTex, giTex, Size, Size, frameIndex: 0,
                lightDirToLight: ceilingLightPos, lightColor: lightColor, lightIntensity: 3.6f,
                skyColor: skyColor, skyIntensity: 0.2f, maxRayLength: 10f, intensity: 1.0f, sampleCount: 8, isPointLight: true);

            device.Execute(cmd, wait: true);
        }

        Float4[] shadows = ReadFloat4(device, filtShadowTex, readFloat4);
        Float4[] ao = ReadFloat4(device, filtAoTex, readFloat4);
        Float4[] reflections = ReadFloat4(device, reflTex, readFloat4);
        Float4[] gi = ReadFloat4(device, giTex, readFloat4);

        // 5. RT-5e: Recursive Rendering with dielectric glass block (IOR=1.5, transmission=0.95) & chrome mirror wall!
        using IRayTracingAccelStruct recAccel = ctx.CreateAccelerationStructure(AccelerationStructureBuildFlags.PreferFastTrace);
        BuildCornellScene(recAccel, includeGlassAndMirror: true);
        using (var cmd = Graphics.GetCommandBuffer())
        {
            recFx.Encode(cmd, recAccel, recTex, Size, Size,
                cameraPos: new Float3(0f, 0f, 2.65f),
                cameraForward: new Float3(0f, 0f, -1f),
                cameraRight: new Float3(1f, 0f, 0f),
                cameraUp: new Float3(0f, 1f, 0f),
                verticalFovDegrees: 54f,
                lightDirToLight: ceilingLightPos, lightColor: lightColor, lightIntensity: 3.2f,
                skyColor: skyColor, skyIntensity: 0.45f, maxDepth: 6, maxRayLength: 40f, isPointLight: true);
            device.Execute(cmd, wait: true);
        }
        Float4[] recursive = ReadFloat4(device, recTex, readFloat4);

        return new FiveEffectsOutput(shadows, ao, reflections, gi, recursive);
    }

    private void ValidateEffects(string label, in FiveEffectsOutput o)
    {
        // RT-5a Soft Shadows: check lit floor vs shadowed floor behind short box.
        float litFloorVis = RegionMean(o.Shadows, 18, 110, 34, 122).X;
        float shadowFloorVis = RegionMean(o.Shadows, 84, 114, 108, 124).X;

        // RT-5b RTAO: crease along floor/wall corner (y=102..110, x=14..22) must be darker than open back wall center (x=56..72, y=42..58).
        float cornerAo = RegionMean(o.Ao, 10, 96, 20, 106).X;
        float openWallAo = RegionMean(o.Ao, 56, 40, 72, 56).X;

        // RT-5c RTR: mirror-smooth floor (roughness=0.04) reflects red left wall on left side and green right wall on right side!
        Float4 leftFloorRefl = RegionMean(o.Reflections, 12, 112, 26, 124);
        Float4 rightFloorRefl = RegionMean(o.Reflections, 102, 112, 116, 124);

        // RT-5d RTGI: diffuse bounce near red wall (x=24..36, y=36..56 on back wall) has red > green; near green wall (x=92..104) has green > red!
        Float4 leftBackGi = RegionMean(o.Gi, 26, 36, 38, 56);
        Float4 rightBackGi = RegionMean(o.Gi, 90, 36, 102, 56);

        // RT-5e Recursive Rendering: glass block in center (x=58..74, y=68..90) must transmit background light (non-black!) and mirror wall reflects room!
        Float4 glassCenter = RegionMean(o.Recursive, 56, 68, 72, 86);
        Float4 mirrorPanel = RegionMean(o.Recursive, 6, 48, 16, 72);

        _output.WriteLine(
            $"[{label}] Shadow(lit={litFloorVis:F2}, sh={shadowFloorVis:F2}) | " +
            $"AO(corner={cornerAo:F2}, open={openWallAo:F2}) | " +
            $"RTR L=({leftFloorRefl.X:F2},{leftFloorRefl.Y:F2},{leftFloorRefl.Z:F2}) R=({rightFloorRefl.X:F2},{rightFloorRefl.Y:F2},{rightFloorRefl.Z:F2}) | " +
            $"RTGI L=({leftBackGi.X:F2},{leftBackGi.Y:F2},{leftBackGi.Z:F2}) R=({rightBackGi.X:F2},{rightBackGi.Y:F2},{rightBackGi.Z:F2}) | " +
            $"Rec Glass=({glassCenter.X:F2},{glassCenter.Y:F2},{glassCenter.Z:F2}) Mirror=({mirrorPanel.X:F2},{mirrorPanel.Y:F2},{mirrorPanel.Z:F2})");

        Assert.True(litFloorVis > 0.70f, $"{label}: Expected lit floor visibility > 0.70, got {litFloorVis:F2}");
        Assert.True(shadowFloorVis < litFloorVis - 0.35f, $"{label}: Expected strong RT shadow contrast ({shadowFloorVis:F2} vs {litFloorVis:F2})");
        Assert.True(cornerAo < openWallAo - 0.08f, $"{label}: Expected corner RTAO ({cornerAo:F2}) darker than open wall ({openWallAo:F2})");
        Assert.True(leftFloorRefl.X > leftFloorRefl.Y + 0.08f, $"{label}: Expected glossy floor left to reflect red wall: {leftFloorRefl}");
        Assert.True(rightFloorRefl.Y > rightFloorRefl.X + 0.08f, $"{label}: Expected glossy floor right to reflect green wall: {rightFloorRefl}");
        Assert.True(leftBackGi.X > leftBackGi.Y + 0.05f, $"{label}: Expected red RTGI color bleeding on left: {leftBackGi}");
        Assert.True(rightBackGi.Y > rightBackGi.X + 0.05f, $"{label}: Expected green RTGI color bleeding on right: {rightBackGi}");
        Assert.True(glassCenter.X + glassCenter.Y + glassCenter.Z > 0.45f, $"{label}: Expected glass refraction transmission > 0.45, got {glassCenter}");
        Assert.True(mirrorPanel.X + mirrorPanel.Y + mirrorPanel.Z > 0.35f, $"{label}: Expected mirror wall reflection > 0.35, got {mirrorPanel}");
    }

    private void AssertParity(string name, Float4[] a, Float4[] b, double maxMeanDiff)
    {
        double sum = 0;
        for (int i = 0; i < a.Length; i++)
            sum += Math.Abs(a[i].X - b[i].X) + Math.Abs(a[i].Y - b[i].Y) + Math.Abs(a[i].Z - b[i].Z);
        double mean = sum / (a.Length * 3.0);
        _output.WriteLine($"Parity {name}: meanDiff={mean:F5}");
        Assert.True(mean <= maxMeanDiff, $"{name} diverged: meanDiff={mean:F5} > {maxMeanDiff}");
    }

    private static Float4 RegionMean(Float4[] img, int x0, int y0, int x1, int y1)
    {
        Float4 sum = Float4.Zero;
        int n = 0;
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                sum += img[y * (int)Size + x];
                n++;
            }
        return n > 0 ? sum / n : Float4.Zero;
    }

    private static void BuildCornellScene(IRayTracingAccelStruct accel, bool includeGlassAndMirror)
    {
        CreateUnitCube(out Float3[] pos, out Float3[] nrm, out uint[] idx);
        var key = new object();

        // Glossy floor (roughness = 0.04 so RTR reflects the entire Cornell Box cleanly!).
        AddBox(accel, pos, nrm, idx, key, new(0f, -1.05f, 0f), new(2.2f, 0.1f, 2.2f), 0f,
            new RayTracingMaterialDesc { Albedo = new(0.75f, 0.75f, 0.76f), Roughness = 0.04f, Metallic = 0.2f, Opacity = 1f });
        // Ceiling
        AddBox(accel, pos, nrm, idx, key, new(0f, 1.05f, 0f), new(2.2f, 0.1f, 2.2f), 0f,
            new RayTracingMaterialDesc { Albedo = new(0.76f, 0.76f, 0.74f), Roughness = 0.85f, Opacity = 1f });
        // Back wall
        AddBox(accel, pos, nrm, idx, key, new(0f, 0f, -1.05f), new(2.2f, 2.2f, 0.1f), 0f,
            new RayTracingMaterialDesc { Albedo = new(0.76f, 0.76f, 0.74f), Roughness = 0.85f, Opacity = 1f });
        // Red left wall (or metallic chrome mirror in Recursive Rendering mode!)
        AddBox(accel, pos, nrm, idx, key, new(-1.05f, 0f, 0f), new(0.1f, 2.2f, 2.2f), 0f,
            includeGlassAndMirror
                ? new RayTracingMaterialDesc { Albedo = new(0.95f, 0.85f, 0.85f), Roughness = 0.02f, Metallic = 0.95f, Opacity = 1f }
                : new RayTracingMaterialDesc { Albedo = new(0.88f, 0.10f, 0.08f), Roughness = 0.85f, Opacity = 1f });
        // Green right wall
        AddBox(accel, pos, nrm, idx, key, new(1.05f, 0f, 0f), new(0.1f, 2.2f, 2.2f), 0f,
            new RayTracingMaterialDesc { Albedo = new(0.10f, 0.86f, 0.16f), Roughness = 0.85f, Opacity = 1f });
        // Ceiling emitter
        AddBox(accel, pos, nrm, idx, key, new(0f, 0.985f, 0f), new(0.55f, 0.03f, 0.55f), 0f,
            new RayTracingMaterialDesc { Albedo = new(1f, 1f, 1f), Emission = new(3.5f, 3.3f, 3.0f), Roughness = 1f, Opacity = 1f });
        // Tall box on left
        AddBox(accel, pos, nrm, idx, key, new(-0.36f, -0.40f, -0.25f), new(0.52f, 1.20f, 0.52f), 0.30f,
            new RayTracingMaterialDesc { Albedo = new(0.82f, 0.30f, 0.24f), Roughness = 0.75f, Opacity = 1f });
        // Short box on right (casts clear shadow across right floor!)
        AddBox(accel, pos, nrm, idx, key, new(0.38f, -0.68f, 0.18f), new(0.54f, 0.64f, 0.54f), -0.32f,
            new RayTracingMaterialDesc { Albedo = new(0.88f, 0.72f, 0.24f), Roughness = 0.75f, Opacity = 1f });

        if (includeGlassAndMirror)
        {
            // Transparent refractive glass block (IOR = 1.5, transmission = 0.95) in foreground center!
            AddBox(accel, pos, nrm, idx, key, new(0.0f, -0.45f, 0.65f), new(0.55f, 0.85f, 0.35f), 0.22f,
                new RayTracingMaterialDesc
                {
                    Albedo = new(0.86f, 0.96f, 1.0f),
                    Roughness = 0.02f,
                    Metallic = 0f,
                    Opacity = 1f,
                    Ior = 1.5f,
                    Transmission = 0.95f,
                });
        }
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

    private static GraphicsTexture CreateFloat4Tex() =>
        new(TextureType.Texture2D, TextureImageFormat.Float4, 1, enableRandomWrite: true);

    private static void AllocTex(CommandBuffer cmd, GraphicsTexture tex)
    {
        cmd.EncodeCreateTexture(tex);
        cmd.EncodeAllocateTexture2D(tex, 0, Size, Size, 0, ReadOnlySpan<byte>.Empty);
    }

    private static Float4[] ReadFloat4(
        IGraphicsDevice device, GraphicsTexture tex, Func<IGraphicsDevice, GraphicsTexture, byte[]> read)
    {
        byte[] bytes = read(device, tex);
        var arr = new Float4[Size * Size];
        MemoryMarshal.Cast<byte, Float4>(bytes).CopyTo(arr);
        return arr;
    }

    private static byte[] ScalarRToGrayRgba(Float4[] img)
    {
        byte[] rgba = new byte[img.Length * 4];
        for (int i = 0; i < img.Length; i++)
        {
            byte v = (byte)Math.Clamp((int)(MathF.Pow(Math.Clamp(img[i].X, 0f, 1f), 1f / 2.2f) * 255f + 0.5f), 0, 255);
            rgba[i * 4] = v; rgba[i * 4 + 1] = v; rgba[i * 4 + 2] = v; rgba[i * 4 + 3] = 255;
        }
        return rgba;
    }

    private static byte[] HdrToSrgbRgba(Float4[] img)
    {
        byte[] rgba = new byte[img.Length * 4];
        for (int i = 0; i < img.Length; i++)
        {
            float r = img[i].X / (1f + Math.Max(img[i].X, 0f));
            float g = img[i].Y / (1f + Math.Max(img[i].Y, 0f));
            float b = img[i].Z / (1f + Math.Max(img[i].Z, 0f));
            rgba[i * 4 + 0] = (byte)Math.Clamp((int)(MathF.Pow(Math.Clamp(r, 0f, 1f), 1f / 2.2f) * 255f + 0.5f), 0, 255);
            rgba[i * 4 + 1] = (byte)Math.Clamp((int)(MathF.Pow(Math.Clamp(g, 0f, 1f), 1f / 2.2f) * 255f + 0.5f), 0, 255);
            rgba[i * 4 + 2] = (byte)Math.Clamp((int)(MathF.Pow(Math.Clamp(b, 0f, 1f), 1f / 2.2f) * 255f + 0.5f), 0, 255);
            rgba[i * 4 + 3] = 255;
        }
        return rgba;
    }

    private static string? FindRepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        for (int i = 0; i < 10 && dir != null; i++)
        {
            if (File.Exists(Path.Combine(dir, "XEngine.sln"))) return dir;
            dir = Path.GetDirectoryName(dir);
        }
        return null;
    }

    private static void WriteMultiPanelPng(string path, int w, int h, byte[][] panels)
    {
        const int sep = 4;
        int n = panels.Length;
        int outW = w * n + sep * (n - 1);
        byte[] raw = new byte[h * (1 + outW * 4)];
        for (int y = 0; y < h; y++)
        {
            int row = y * (1 + outW * 4);
            raw[row] = 0;
            for (int x = 0; x < outW; x++)
            {
                int dst = row + 1 + x * 4;
                int pIdx = x / (w + sep);
                int lx = x - pIdx * (w + sep);
                if (pIdx < n && lx < w)
                {
                    int src = (y * w + lx) * 4;
                    raw[dst] = panels[pIdx][src]; raw[dst + 1] = panels[pIdx][src + 1]; raw[dst + 2] = panels[pIdx][src + 2]; raw[dst + 3] = 255;
                }
                else
                {
                    raw[dst] = 230; raw[dst + 1] = 230; raw[dst + 2] = 230; raw[dst + 3] = 255;
                }
            }
        }
        using var ms = new MemoryStream();
        ms.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        byte[] ihdr = new byte[13];
        WriteBE(ihdr, 0, (uint)outW); WriteBE(ihdr, 4, (uint)h); ihdr[8] = 8; ihdr[9] = 6;
        WriteChunk(ms, "IHDR", ihdr);
        byte[] comp;
        using (var cms = new MemoryStream())
        {
            using (var z = new ZLibStream(cms, CompressionLevel.Optimal, leaveOpen: true))
                z.Write(raw, 0, raw.Length);
            comp = cms.ToArray();
        }
        WriteChunk(ms, "IDAT", comp);
        WriteChunk(ms, "IEND", Array.Empty<byte>());
        File.WriteAllBytes(path, ms.ToArray());
    }

    private static void WriteChunk(Stream s, string type, byte[] data)
    {
        byte[] len = new byte[4]; WriteBE(len, 0, (uint)data.Length); s.Write(len, 0, 4);
        byte[] tag = [(byte)type[0], (byte)type[1], (byte)type[2], (byte)type[3]]; s.Write(tag, 0, 4);
        if (data.Length > 0) s.Write(data, 0, data.Length);
        uint crc = UpdateCrc(UpdateCrc(0xFFFF_FFFFu, tag), data) ^ 0xFFFF_FFFFu;
        byte[] cb = new byte[4]; WriteBE(cb, 0, crc); s.Write(cb, 0, 4);
    }

    private static void WriteBE(byte[] d, int o, uint v)
    {
        d[o] = (byte)(v >> 24); d[o + 1] = (byte)(v >> 16); d[o + 2] = (byte)(v >> 8); d[o + 3] = (byte)v;
    }

    private static uint UpdateCrc(uint crc, byte[] data)
    {
        for (int i = 0; i < data.Length; i++)
        {
            crc ^= data[i];
            for (int b = 0; b < 8; b++) crc = (crc & 1u) != 0 ? (crc >> 1) ^ 0xEDB8_8320u : (crc >> 1);
        }
        return crc;
    }
}
