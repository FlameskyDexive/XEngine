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
/// RT-4 acceptance tests: <see cref="CameraHistory"/> RT slot expansion and
/// <see cref="RayTracingDenoiser"/> GPU compute SVGF pipeline (TemporalAccumulate with
/// variance clamping &amp; disocclusion rejection, 3-pass À-Trous wavelet filter, penumbra-aware
/// ShadowFilter, and bilateral AoFilter) across D3D12 and Vulkan.
/// </summary>
public sealed class RayTracingRt4DenoiserTests
{
    private const uint Size = 128;

    private readonly ITestOutputHelper _output;

    public RayTracingRt4DenoiserTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void CameraHistory_ExposesAllRtHistorySlots_WithLazyZeroAllocation()
    {
        using var history = new CameraHistory();
        Assert.Equal(12, CameraHistory.SlotCount);

        CameraHistoryId[] rtSlots =
        [
            CameraHistoryId.RtShadows,
            CameraHistoryId.RtShadowsMoments,
            CameraHistoryId.RtAo,
            CameraHistoryId.RtReflections,
            CameraHistoryId.RtReflectionsMoments,
            CameraHistoryId.RtGi,
            CameraHistoryId.RtGiMoments,
            CameraHistoryId.PathTraceAccum,
        ];

        for (int i = 0; i < rtSlots.Length; i++)
        {
            RTHandle handle = history.Get(rtSlots[i]);
            Assert.NotNull(handle);
            // Lazy allocation invariant: no GPU RenderTexture allocated until Alloc() is called.
            Assert.Null(handle.RenderTexture);
        }
    }

    [Fact]
    public void SvgfDenoiser_ReducesNoiseVariance_PreservesEdges_RejectsDisocclusion_AndMatchesD3D12Vulkan()
    {
        if (!OperatingSystem.IsWindows())
            return;

        DenoiserResult d3d12;
        using (var device = new D3D12GraphicsDevice(new GraphicsDeviceOptions { EnableValidation = false }))
        {
            device.Initialize(null);
            d3d12 = RunDenoiserSuite(device, (dev, tex) =>
            {
                var d = (D3D12GraphicsDevice)dev;
                var res = d.Textures[tex.Handle];
                return d.ReadTexture2D(res.Resource!, Size, Size, 16, res.State);
            });
        }

        DenoiserResult vulkan;
        using (var device = new VulkanGraphicsDevice(new GraphicsDeviceOptions { EnableValidation = false }))
        {
            device.Initialize(null);
            vulkan = RunDenoiserSuite(device, (dev, tex) =>
            {
                var d = (VulkanGraphicsDevice)dev;
                return d.ReadTexture2D(d.Images[tex.Handle], 16);
            });
        }

        ValidateDenoiserMetrics("D3D12", in d3d12);
        ValidateDenoiserMetrics("Vulkan", in vulkan);

        // Cross-backend SVGF parity check.
        double meanDiff = ComputeMeanRgbDiff(d3d12.ATrous, vulkan.ATrous);
        _output.WriteLine($"SVGF D3D12 vs Vulkan mean RGB diff = {meanDiff:F6}");
        Assert.True(meanDiff < 0.002, $"SVGF D3D12 vs Vulkan diverged by {meanDiff:F6}.");

        // Save 4-panel visual acceptance PNG: Noisy 1spp | Temporal 8f | SVGF A-Trous | Filtered Shadow Penumbra
        string? repoRoot = FindRepoRoot();
        if (repoRoot != null)
        {
            string outPath = Path.Combine(repoRoot, "docs", "superpowers", "evidence", "raytracing",
                "rt4-svgf-denoiser-before-after.png");
            Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
            WriteQuadPanelPng(
                outPath,
                (int)Size,
                (int)Size,
                Float4ToSrgbRgba(d3d12.NoisyFrame0),
                Float4ToSrgbRgba(d3d12.TemporalFrame7),
                Float4ToSrgbRgba(d3d12.ATrous),
                Float4ToSrgbRgba(d3d12.ShadowFiltered));
            _output.WriteLine($"Saved RT-4 acceptance visual: {outPath}");
        }
    }

    private readonly struct DenoiserResult
    {
        public readonly Float4[] NoisyFrame0;
        public readonly Float4[] TemporalFrame7;
        public readonly Float4[] ATrous;
        public readonly Float4[] DisoccludedFrame8;
        public readonly Float4[] DisoccludedMoments8;
        public readonly Float4[] ShadowNoisy;
        public readonly Float4[] ShadowFiltered;
        public readonly Float4[] AoNoisy;
        public readonly Float4[] AoFiltered;

        public DenoiserResult(
            Float4[] noisyFrame0, Float4[] temporalFrame7, Float4[] atrous,
            Float4[] disoccludedFrame8, Float4[] disoccludedMoments8,
            Float4[] shadowNoisy, Float4[] shadowFiltered,
            Float4[] aoNoisy, Float4[] aoFiltered)
        {
            NoisyFrame0 = noisyFrame0;
            TemporalFrame7 = temporalFrame7;
            ATrous = atrous;
            DisoccludedFrame8 = disoccludedFrame8;
            DisoccludedMoments8 = disoccludedMoments8;
            ShadowNoisy = shadowNoisy;
            ShadowFiltered = shadowFiltered;
            AoNoisy = aoNoisy;
            AoFiltered = aoFiltered;
        }
    }

    private DenoiserResult RunDenoiserSuite(
        IGraphicsDevice device,
        Func<IGraphicsDevice, GraphicsTexture, byte[]> readFloat4)
    {
        using var denoiser = new RayTracingDenoiser(device);
        Assert.True(denoiser.IsSupported);
        Assert.True(denoiser.EnsureShadersReady());

        int count = (int)(Size * Size);
        var normalDepthData = new Float4[count];
        var motionDepthData = new Float4[count];
        var zeroData = new Float4[count];

        // Two-surface scene with sharp geometric depth + normal step at x = 64:
        // Left (x < 64): warm terracotta surface at depth = 2.0, normal = (0, 0, 1)
        // Right (x >= 64): cool teal surface at depth = 5.0, normal = (-1, 0, 0)
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                int idx = y * (int)Size + x;
                bool left = x < Size / 2;
                normalDepthData[idx] = left
                    ? new Float4(0f, 0f, 1f, 2.0f)
                    : new Float4(-1f, 0f, 0f, 5.0f);
                motionDepthData[idx] = new Float4(0f, 0f, left ? 2.0f : 5.0f, 0f);
            }
        }

        using var currTex = CreateFloat4Tex(rw: false);
        using var histA = CreateFloat4Tex(rw: true);
        using var histB = CreateFloat4Tex(rw: true);
        using var momA = CreateFloat4Tex(rw: true);
        using var momB = CreateFloat4Tex(rw: true);
        using var motionTex = CreateFloat4Tex(rw: false);
        using var normalDepthTex = CreateFloat4Tex(rw: false);
        using var prevNormalDepthTex = CreateFloat4Tex(rw: false);
        using var pingTex = CreateFloat4Tex(rw: true);
        using var pongTex = CreateFloat4Tex(rw: true);

        using (var cmd = Graphics.GetCommandBuffer())
        {
            InitTex(cmd, currTex, zeroData);
            InitTex(cmd, histA, zeroData);
            InitTex(cmd, histB, zeroData);
            InitTex(cmd, momA, zeroData);
            InitTex(cmd, momB, zeroData);
            InitTex(cmd, motionTex, motionDepthData);
            InitTex(cmd, normalDepthTex, normalDepthData);
            InitTex(cmd, prevNormalDepthTex, normalDepthData);
            InitTex(cmd, pingTex, zeroData);
            InitTex(cmd, pongTex, zeroData);
            device.Execute(cmd, wait: true);
        }

        Float4[] noisyFrame0 = GenerateNoisyTwoRegionFrame(seed: 100);
        RayTracingDenoiserSettings settings = RayTracingDenoiserSettings.DefaultColor;
        settings.ATrousIterations = 3;

        GraphicsTexture histRead = histA;
        GraphicsTexture histWrite = histB;
        GraphicsTexture momRead = momA;
        GraphicsTexture momWrite = momB;

        // Accumulate 8 noisy 1spp frames temporally.
        for (int frame = 0; frame < 8; frame++)
        {
            Float4[] frameInput = frame == 0 ? noisyFrame0 : GenerateNoisyTwoRegionFrame(seed: 100 + frame * 97);
            settings.ResetHistory = frame == 0;
            using var cmd = Graphics.GetCommandBuffer();
            cmd.EncodeUpdateTexture2D(currTex, 0, 0, 0, Size, Size, MemoryMarshal.AsBytes(frameInput.AsSpan()));
            bool ok = denoiser.EncodeTemporalAccumulate(
                cmd, currTex, histRead, momRead, motionTex, normalDepthTex, prevNormalDepthTex,
                histWrite, momWrite, Size, Size, in settings);
            Assert.True(ok);
            device.Execute(cmd, wait: true);

            (histRead, histWrite) = (histWrite, histRead);
            (momRead, momWrite) = (momWrite, momRead);
        }

        Float4[] temporalFrame7 = ReadFloat4Array(device, histRead, readFloat4);

        // Run 3-pass SVGF A-Trous spatial wavelet filter.
        GraphicsTexture? filteredTex;
        using (var cmd = Graphics.GetCommandBuffer())
        {
            filteredTex = denoiser.EncodeATrousFilter(
                cmd, histRead, momRead, normalDepthTex, pingTex, pongTex, Size, Size, in settings);
            Assert.NotNull(filteredTex);
            device.Execute(cmd, wait: true);
        }
        Float4[] atrousOut = ReadFloat4Array(device, filteredTex!, readFloat4);

        // Frame 8: Simulate sudden disocclusion on the left region (depth jumps 2.0 -> 8.0, clean blue surface).
        // History must be rejected immediately with zero terracotta ghosting!
        var disoccNormalDepth = (Float4[])normalDepthData.Clone();
        var disoccMotionDepth = (Float4[])motionDepthData.Clone();
        var disoccColor = new Float4[count];
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                int idx = y * (int)Size + x;
                if (x < Size / 2)
                {
                    disoccNormalDepth[idx] = new Float4(0f, 1f, 0f, 8.0f);
                    disoccMotionDepth[idx] = new Float4(0f, 0f, 8.0f, 0f);
                    disoccColor[idx] = new Float4(0.15f, 0.35f, 0.92f, 1f);
                }
                else
                {
                    disoccColor[idx] = new Float4(0.18f, 0.68f, 0.52f, 1f);
                }
            }
        }
        settings.ResetHistory = false;
        using (var cmd = Graphics.GetCommandBuffer())
        {
            cmd.EncodeUpdateTexture2D(currTex, 0, 0, 0, Size, Size, MemoryMarshal.AsBytes(disoccColor.AsSpan()));
            cmd.EncodeUpdateTexture2D(motionTex, 0, 0, 0, Size, Size, MemoryMarshal.AsBytes(disoccMotionDepth.AsSpan()));
            cmd.EncodeUpdateTexture2D(normalDepthTex, 0, 0, 0, Size, Size, MemoryMarshal.AsBytes(disoccNormalDepth.AsSpan()));
            denoiser.EncodeTemporalAccumulate(
                cmd, currTex, histRead, momRead, motionTex, normalDepthTex, prevNormalDepthTex,
                histWrite, momWrite, Size, Size, in settings);
            device.Execute(cmd, wait: true);
        }
        Float4[] disoccOut = ReadFloat4Array(device, histWrite, readFloat4);
        Float4[] disoccMom = ReadFloat4Array(device, momWrite, readFloat4);

        // Penumbra-aware ShadowFilter test (noisy 1spp soft shadow penumbra on flat plane).
        var flatNd = new Float4[count];
        var shadowNoisy = new Float4[count];
        var aoNoisy = new Float4[count];
        var rng = new Random(42);
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                int idx = y * (int)Size + x;
                flatNd[idx] = new Float4(0f, 1f, 0f, 3.0f);
                // Smooth soft-shadow ramp across x in [40, 88] with 1spp binary Bernoulli sampling.
                float gtVis = Math.Clamp((x - 40f) / 48f, 0f, 1f);
                float sampleVis = rng.NextSingle() < gtVis ? 1f : 0f;
                shadowNoisy[idx] = new Float4(sampleVis, sampleVis < 0.5f ? 1.8f : 0f, 0f, 1f);

                float gtAo = (x >= 32 && x < 96 && y >= 32 && y < 96) ? 0.35f : 0.90f;
                float sampleAo = Math.Clamp(gtAo + (rng.NextSingle() - 0.5f) * 0.45f, 0f, 1f);
                aoNoisy[idx] = new Float4(sampleAo, sampleAo, sampleAo, 1f);
            }
        }

        RayTracingDenoiserSettings shadowSettings = RayTracingDenoiserSettings.DefaultShadow;
        RayTracingDenoiserSettings aoSettings = RayTracingDenoiserSettings.DefaultAo;
        using (var cmd = Graphics.GetCommandBuffer())
        {
            cmd.EncodeUpdateTexture2D(normalDepthTex, 0, 0, 0, Size, Size, MemoryMarshal.AsBytes(flatNd.AsSpan()));
            cmd.EncodeUpdateTexture2D(currTex, 0, 0, 0, Size, Size, MemoryMarshal.AsBytes(shadowNoisy.AsSpan()));
            Assert.True(denoiser.EncodeShadowFilter(cmd, currTex, normalDepthTex, pingTex, Size, Size, in shadowSettings, stepSize: 1));
            Assert.True(denoiser.EncodeShadowFilter(cmd, pingTex, normalDepthTex, pongTex, Size, Size, in shadowSettings, stepSize: 2));
            device.Execute(cmd, wait: true);
        }
        Float4[] shadowFiltered = ReadFloat4Array(device, pongTex, readFloat4);

        using (var cmd = Graphics.GetCommandBuffer())
        {
            cmd.EncodeUpdateTexture2D(currTex, 0, 0, 0, Size, Size, MemoryMarshal.AsBytes(aoNoisy.AsSpan()));
            Assert.True(denoiser.EncodeAoFilter(cmd, currTex, normalDepthTex, pingTex, Size, Size, in aoSettings, stepSize: 1));
            Assert.True(denoiser.EncodeAoFilter(cmd, pingTex, normalDepthTex, pongTex, Size, Size, in aoSettings, stepSize: 2));
            device.Execute(cmd, wait: true);
        }
        Float4[] aoFiltered = ReadFloat4Array(device, pongTex, readFloat4);

        return new DenoiserResult(
            noisyFrame0, temporalFrame7, atrousOut, disoccOut, disoccMom,
            shadowNoisy, shadowFiltered, aoNoisy, aoFiltered);
    }

    private void ValidateDenoiserMetrics(string label, in DenoiserResult res)
    {
        float noisyRmse = ComputeTwoRegionRmse(res.NoisyFrame0);
        float temporalRmse = ComputeTwoRegionRmse(res.TemporalFrame7);
        float svgfRmse = ComputeTwoRegionRmse(res.ATrous);
        float reductionPct = (1f - svgfRmse / noisyRmse) * 100f;

        // Edge sharpness: pixels immediately left (x=62) vs immediately right (x=66) of the depth/normal boundary.
        Float4 leftEdge = res.ATrous[64 * (int)Size + 62];
        Float4 rightEdge = res.ATrous[64 * (int)Size + 66];

        // Disocclusion check: left region (x=32, y=64) must immediately reflect new blue (0.15, 0.35, 0.92) & histLen == 1!
        Float4 disoccPx = res.DisoccludedFrame8[64 * (int)Size + 32];
        float disoccHistLen = res.DisoccludedMoments8[64 * (int)Size + 32].Z;

        // Shadow & AO RMSE reduction checks.
        float shadowRawRmse = ComputeShadowRampRmse(res.ShadowNoisy);
        float shadowFiltRmse = ComputeShadowRampRmse(res.ShadowFiltered);
        float aoRawRmse = ComputeAoBoxRmse(res.AoNoisy);
        float aoFiltRmse = ComputeAoBoxRmse(res.AoFiltered);

        _output.WriteLine(
            $"[{label}] SVGF RMSE: noisy={noisyRmse:F4} -> temporal={temporalRmse:F4} -> atrous={svgfRmse:F4} (reduction={reductionPct:F1}%) | " +
            $"Edge L=({leftEdge.X:F2},{leftEdge.Y:F2},{leftEdge.Z:F2}) R=({rightEdge.X:F2},{rightEdge.Y:F2},{rightEdge.Z:F2}) | " +
            $"Disocc=({disoccPx.X:F2},{disoccPx.Y:F2},{disoccPx.Z:F2}, len={disoccHistLen:F1}) | " +
            $"Shadow RMSE: {shadowRawRmse:F4}->{shadowFiltRmse:F4} | AO RMSE: {aoRawRmse:F4}->{aoFiltRmse:F4}");

        Assert.True(temporalRmse < noisyRmse * 0.55f, $"{label}: Temporal accumulation did not converge ({temporalRmse:F4} vs {noisyRmse:F4}).");
        Assert.True(svgfRmse < noisyRmse * 0.25f, $"{label}: SVGF did not achieve >=75% RMSE reduction ({reductionPct:F1}%).");
        Assert.True(leftEdge.X > 0.65f && leftEdge.Z < 0.30f, $"{label}: Left edge bled across depth/normal boundary: {leftEdge}");
        Assert.True(rightEdge.Y > 0.55f && rightEdge.X < 0.30f, $"{label}: Right edge bled across depth/normal boundary: {rightEdge}");
        Assert.True(disoccPx.Z > 0.85f && disoccPx.X < 0.25f, $"{label}: Disocclusion ghosting detected: {disoccPx}");
        Assert.InRange(disoccHistLen, 0.9f, 1.1f);
        Assert.True(shadowFiltRmse < shadowRawRmse * 0.45f, $"{label}: ShadowFilter RMSE did not drop enough ({shadowRawRmse:F4} -> {shadowFiltRmse:F4}).");
        Assert.True(aoFiltRmse < aoRawRmse * 0.50f, $"{label}: AoFilter RMSE did not drop enough ({aoRawRmse:F4} -> {aoFiltRmse:F4}).");
    }

    private static Float4[] GenerateNoisyTwoRegionFrame(int seed)
    {
        var rng = new Random(seed);
        var data = new Float4[Size * Size];
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                bool left = x < Size / 2;
                float gtR = left ? 0.82f : 0.18f;
                float gtG = left ? 0.28f : 0.68f;
                float gtB = left ? 0.16f : 0.52f;
                // Heavy zero-mean uniform Monte Carlo noise (+/- 0.38 per channel).
                float nr = (rng.NextSingle() * 2f - 1f) * 0.38f;
                float ng = (rng.NextSingle() * 2f - 1f) * 0.38f;
                float nb = (rng.NextSingle() * 2f - 1f) * 0.38f;
                data[y * (int)Size + x] = new Float4(
                    Math.Max(0f, gtR + nr),
                    Math.Max(0f, gtG + ng),
                    Math.Max(0f, gtB + nb),
                    1f);
            }
        }
        return data;
    }

    private static float ComputeTwoRegionRmse(Float4[] img)
    {
        double sq = 0;
        int n = 0;
        for (int y = 4; y < Size - 4; y++)
        {
            for (int x = 4; x < Size - 4; x++)
            {
                bool left = x < Size / 2;
                float gtR = left ? 0.82f : 0.18f;
                float gtG = left ? 0.28f : 0.68f;
                float gtB = left ? 0.16f : 0.52f;
                Float4 c = img[y * (int)Size + x];
                double dr = c.X - gtR, dg = c.Y - gtG, db = c.Z - gtB;
                sq += (dr * dr + dg * dg + db * db) / 3.0;
                n++;
            }
        }
        return (float)Math.Sqrt(sq / n);
    }

    private static float ComputeShadowRampRmse(Float4[] img)
    {
        double sq = 0;
        int n = 0;
        for (int y = 8; y < Size - 8; y++)
        {
            for (int x = 8; x < Size - 8; x++)
            {
                float gt = Math.Clamp((x - 40f) / 48f, 0f, 1f);
                double d = img[y * (int)Size + x].X - gt;
                sq += d * d;
                n++;
            }
        }
        return (float)Math.Sqrt(sq / n);
    }

    private static float ComputeAoBoxRmse(Float4[] img)
    {
        double sq = 0;
        int n = 0;
        for (int y = 8; y < Size - 8; y++)
        {
            for (int x = 8; x < Size - 8; x++)
            {
                if (Math.Abs(x - 32) <= 2 || Math.Abs(x - 96) <= 2 || Math.Abs(y - 32) <= 2 || Math.Abs(y - 96) <= 2)
                    continue;
                float gt = (x >= 32 && x < 96 && y >= 32 && y < 96) ? 0.35f : 0.90f;
                double d = img[y * (int)Size + x].X - gt;
                sq += d * d;
                n++;
            }
        }
        return (float)Math.Sqrt(sq / n);
    }

    private static double ComputeMeanRgbDiff(Float4[] a, Float4[] b)
    {
        double sum = 0;
        for (int i = 0; i < a.Length; i++)
            sum += Math.Abs(a[i].X - b[i].X) + Math.Abs(a[i].Y - b[i].Y) + Math.Abs(a[i].Z - b[i].Z);
        return sum / (a.Length * 3.0);
    }

    private static GraphicsTexture CreateFloat4Tex(bool rw) =>
        new(TextureType.Texture2D, TextureImageFormat.Float4, 1, enableRandomWrite: rw);

    private static void InitTex(CommandBuffer cmd, GraphicsTexture tex, Float4[] data)
    {
        cmd.EncodeCreateTexture(tex);
        cmd.EncodeAllocateTexture2D(tex, 0, Size, Size, 0, MemoryMarshal.AsBytes(data.AsSpan()));
    }

    private static Float4[] ReadFloat4Array(
        IGraphicsDevice device, GraphicsTexture tex, Func<IGraphicsDevice, GraphicsTexture, byte[]> readFloat4)
    {
        byte[] bytes = readFloat4(device, tex);
        var arr = new Float4[Size * Size];
        MemoryMarshal.Cast<byte, Float4>(bytes).CopyTo(arr);
        return arr;
    }

    private static byte[] Float4ToSrgbRgba(Float4[] img)
    {
        byte[] rgba = new byte[img.Length * 4];
        for (int i = 0; i < img.Length; i++)
        {
            rgba[i * 4 + 0] = (byte)Math.Clamp((int)(MathF.Pow(Math.Clamp(img[i].X, 0f, 1f), 1f / 2.2f) * 255f + 0.5f), 0, 255);
            rgba[i * 4 + 1] = (byte)Math.Clamp((int)(MathF.Pow(Math.Clamp(img[i].Y, 0f, 1f), 1f / 2.2f) * 255f + 0.5f), 0, 255);
            rgba[i * 4 + 2] = (byte)Math.Clamp((int)(MathF.Pow(Math.Clamp(img[i].Z, 0f, 1f), 1f / 2.2f) * 255f + 0.5f), 0, 255);
            rgba[i * 4 + 3] = 255;
        }
        return rgba;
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
        WriteBE(ihdr, 0, (uint)outW); WriteBE(ihdr, 4, (uint)outH);
        ihdr[8] = 8; ihdr[9] = 6;
        WriteChunk(ms, "IHDR", ihdr);
        byte[] compressed;
        using (var cms = new MemoryStream())
        {
            using (var z = new ZLibStream(cms, CompressionLevel.Optimal, leaveOpen: true))
                z.Write(raw, 0, raw.Length);
            compressed = cms.ToArray();
        }
        WriteChunk(ms, "IDAT", compressed);
        WriteChunk(ms, "IEND", Array.Empty<byte>());
        File.WriteAllBytes(path, ms.ToArray());
    }

    private static void WriteChunk(Stream s, string type, byte[] data)
    {
        byte[] len = new byte[4]; WriteBE(len, 0, (uint)data.Length); s.Write(len, 0, 4);
        byte[] tag = [(byte)type[0], (byte)type[1], (byte)type[2], (byte)type[3]]; s.Write(tag, 0, 4);
        if (data.Length > 0) s.Write(data, 0, data.Length);
        uint crc = 0xFFFF_FFFFu;
        crc = UpdateCrc(crc, tag);
        crc = UpdateCrc(crc, data);
        byte[] cb = new byte[4]; WriteBE(cb, 0, crc ^ 0xFFFF_FFFFu); s.Write(cb, 0, 4);
    }

    private static void WriteBE(byte[] dst, int o, uint v)
    {
        dst[o] = (byte)(v >> 24); dst[o + 1] = (byte)(v >> 16); dst[o + 2] = (byte)(v >> 8); dst[o + 3] = (byte)v;
    }

    private static uint UpdateCrc(uint crc, byte[] data)
    {
        for (int i = 0; i < data.Length; i++)
        {
            crc ^= data[i];
            for (int b = 0; b < 8; b++)
                crc = (crc & 1u) != 0 ? (crc >> 1) ^ 0xEDB8_8320u : (crc >> 1);
        }
        return crc;
    }
}
