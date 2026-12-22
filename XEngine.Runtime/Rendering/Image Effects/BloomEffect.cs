// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Runtime.Resources;
using XEngine.Vector;

using Material = XEngine.Runtime.Resources.Material;
using Shader = XEngine.Runtime.Resources.Shader;

namespace XEngine.Runtime.Rendering;

/// <summary>
/// Bloom effect using dual filtering (downsample + upsample) for fast, high-quality blur.
/// Much faster than separable Gaussian or Kawase ping-pong at equivalent quality.
/// E1.7 adds the Kino Bloom v2 controls jws2 relies on: quadratic soft knee on the max channel,
/// HDR prefilter clamp, diffusion-driven mip count, 13-tap anti-flicker downsample, tint and the
/// jws2 composite response curve.
/// </summary>
public sealed class BloomEffect : ImageEffect
{
    /// <summary>Bloom intensity multiplier.</summary>
    public float Intensity = 1f;

    /// <summary>Luminance threshold for bright pixel extraction.</summary>
    public float Threshold = 0.6f;

    /// <summary>Number of downsample iterations. More = wider bloom but more GPU cost. 4-8 is typical.</summary>
    public int Iterations = 4;

    /// <summary>Kino soft knee. 0 keeps the legacy hard luminance threshold.</summary>
    public float SoftKnee;

    /// <summary>Kino diffusion (1..10). 0 uses <see cref="Iterations"/>.</summary>
    public float Diffusion;

    /// <summary>Bloom tint applied at composite.</summary>
    public Color Tint = Color.White;

    /// <summary>Clamp applied to HDR input before thresholding (0 = no clamp).</summary>
    public float Clamp;

    /// <summary>Composite response exponent (1 = linear add, jws2 uses 0.8).</summary>
    public float CompositePower = 1f;

    /// <summary>Use the 13-tap Jimenez downsample (temporally stable, removes firefly flicker).</summary>
    public bool HighQualityDownsample;

    private Material _mat;
    // Reused across frames: RenderTextureKey stores the format array by reference (content-
    // compared), so the array is recreated when the format changes and never mutated in place.
    private readonly List<RenderTexture> _mipChain = new(8);
    private TextureImageFormat[] _formatArray = [];

    private const int PassThreshold = 0;
    private const int PassDownsample = 1;
    private const int PassUpsample = 2;
    private const int PassComposite = 3;
    private const int PassDownsample13 = 4;

    public override void OnRenderEffect(RenderContext context)
    {
        _mat ??= new Material(Shader.LoadDefault(DefaultShader.Bloom));

        int w = context.Width / 2;
        int h = context.Height / 2;
        var format = context.SceneColor.MainTexture.ImageFormat;
        if (_formatArray.Length == 0 || _formatArray[0] != format)
            _formatArray = [format];

        using var cmd = Graphics.GetCommandBuffer("Bloom");

        // Pass 0: Threshold extract bright pixels into half-res
        RenderTexture thresholdRT = RenderTexture.GetTemporaryRT(w, h, false, _formatArray);
        _mat.SetFloat("_Threshold", ResolvedThreshold());
        _mat.SetFloat("_SoftKnee", ResolvedSoftKnee());
        _mat.SetFloat("_BloomClamp", ResolvedClamp());
        cmd.Blit(context.SceneColor, thresholdRT, _mat, PassThreshold);

        // Downsample chain each iteration halves resolution
        List<RenderTexture> mipChain = _mipChain;
        mipChain.Clear();
        mipChain.Add(thresholdRT);

        RenderTexture current = thresholdRT;
        int iterations = ResolvedIterations(h);
        int downsamplePass = HighQualityDownsample ? PassDownsample13 : PassDownsample;
        for (int i = 0; i < iterations; i++)
        {
            w = System.Math.Max(1, w / 2);
            h = System.Math.Max(1, h / 2);

            RenderTexture downRT = RenderTexture.GetTemporaryRT(w, h, false, _formatArray);
            cmd.Blit(current, downRT, _mat, downsamplePass);
            mipChain.Add(downRT);
            current = downRT;
        }

        // Upsample chain walk back up, each iteration doubles resolution
        for (int i = mipChain.Count - 1; i > 0; i--)
        {
            RenderTexture src = mipChain[i];
            RenderTexture dst = mipChain[i - 1];

            cmd.Blit(src, dst, _mat, PassUpsample); // Pass 2: Upsample (overwrites dst)
        }

        // Pass 3: composite bloom over the scene into a fresh buffer and hand THAT forward
        // (Tonemapper's ReplaceSceneColor idiom). The previous tail blitted the composite back
        // into SceneColor — a redundant full-resolution round trip every frame.
        _mat.SetTexture("_BloomTex", mipChain[0].MainTexture);
        _mat.SetFloat("_Intensity", ResolvedIntensity());
        Color tint = ResolvedTint();
        _mat.SetVector("_BloomTint", new Float4(tint.R, tint.G, tint.B, ResolvedCompositePower()));
        bool hasDepth = context.SceneColor.InternalDepth != null;
        TextureImageFormat depthFormat = context.SceneColor.InternalDepth?.ImageFormat ?? TextureImageFormat.Depth24f;
        var composited = RenderTexture.GetTemporaryRT(context.Width, context.Height, hasDepth, _formatArray, depthFormat);
        if (hasDepth)
        {
            // Preserve depth so later passes drawn into the replacement still occlude correctly.
            cmd.SetRenderTargets(composited.frameBuffer, context.SceneColor.frameBuffer);
            cmd.BlitFramebuffer(
                0, 0, context.Width, context.Height,
                0, 0, context.Width, context.Height,
                ClearFlags.Depth, BlitFilter.Nearest);
        }
        cmd.Blit(context.SceneColor, composited, _mat, PassComposite);
        Graphics.Submit(cmd);

        // Release all mip chain RTs
        foreach (var rt in mipChain)
            RenderTexture.ReleaseTemporaryRT(rt);
        mipChain.Clear();

        context.ReplaceSceneColor(composited);
    }

    private BloomVolumeComponent? Volume => UseVolumeOverrides ? VolumeManager.Instance.Get<BloomVolumeComponent>() : null;

    internal float ResolvedIntensity()
        => Volume is { OverrideIntensity: true } vol ? vol.Intensity : Intensity;

    internal float ResolvedThreshold()
        => Volume is { OverrideThreshold: true } vol ? vol.Threshold : Threshold;

    internal float ResolvedSoftKnee()
        => MathF.Max(0f, Volume is { OverrideSoftKnee: true } vol ? vol.SoftKnee : SoftKnee);

    internal float ResolvedClamp()
        => MathF.Max(0f, Volume is { OverrideClamp: true } vol ? vol.Clamp : Clamp);

    internal Color ResolvedTint()
        => Volume is { OverrideTint: true } vol ? vol.Tint : Tint;

    internal float ResolvedCompositePower()
        => MathF.Max(0.01f, Volume is { OverrideCompositePower: true } vol ? vol.CompositePower : CompositePower);

    internal int ResolvedIterations()
        => Volume is { OverrideIterations: true } vol ? vol.Iterations : Iterations;

    /// <summary>Iteration count for a half-res prefilter target of <paramref name="halfHeight"/>
    /// pixels. Diffusion follows Kino Bloom: <c>log2(h) + diffusion - 8</c> mips.</summary>
    internal int ResolvedIterations(int halfHeight)
    {
        float diffusion = Volume is { OverrideDiffusion: true } vol ? vol.Diffusion : Diffusion;
        if (diffusion > 0f)
            return DiffusionToIterations(halfHeight, diffusion);
        return ResolvedIterations();
    }

    internal static int DiffusionToIterations(int halfHeight, float diffusion)
    {
        float logh = MathF.Log2(MathF.Max(1, halfHeight)) + Math.Clamp(diffusion, 1f, 10f) - 8f;
        return Math.Clamp((int)logh, 1, 8);
    }

    public override void OnDisable()
    {
        _mat?.Dispose();
        _mat = null;
    }
}
