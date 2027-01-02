// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Threading;

namespace XEngine.Runtime.Rendering;

/// <summary>
/// Project working color space.
/// Linear shades in linear RGB and encodes sRGB on presentation; Gamma shades and blends directly
/// in encoded gamma space (matching Gamma-workflow 2D games).
/// </summary>
public enum ColorSpace
{
    Linear = 0,
    Gamma = 1,
}

/// <summary>
/// Global quality knobs for player and editor preview tiers.
/// Editor initializes a lighter default (smaller shadow atlas) via <see cref="ApplyEditorDefaults"/>.
/// Each tier may also override the render pipeline asset per
/// quality level; <see cref="StandardPipelineAssignment"/> resolves tier override → graphics
/// default whenever it changes.
/// </summary>
public static class QualitySettings
{
    private static int s_shadowAtlasSize = 4096;
    private static float s_shadowDistance = 100f;
    private static float s_lodBias = 1f;
    private static int s_maxShadowCascades = 4;
    private static bool s_shadowsEnabled = true;
    private static SoftShadowQuality s_softShadowQuality = SoftShadowQuality.Medium;
    private static bool s_imageEffectsEnabled = true;
    private static bool s_heavyImageEffectsEnabled = true;
    private static AntiAliasingMode s_antiAliasing = AntiAliasingMode.Disabled;
    private static ColorSpace s_colorSpace = ColorSpace.Linear;
    private static int s_vSyncCount = 1;
    private static AnisotropicFilteringMode s_anisotropicFiltering = AnisotropicFilteringMode.Enable;
    private static QualityTier s_tier = QualityTier.Full;
    private static long s_version;
    private static readonly StandardRenderPipelineAsset?[] s_pipelineOverrides = new StandardRenderPipelineAsset?[2];

    /// <summary>Raised when the effective pipeline override changes (assignment or tier switch).</summary>
    internal static event Action? PipelineOverrideChanged;

    public enum QualityTier
    {
        /// <summary>Editor Scene/Game preview: reduced atlas, optional feature skips later.</summary>
        Preview,
        /// <summary>Full player / play-mode quality.</summary>
        Full,
    }

    /// <summary>
    /// Project-wide post-process anti-aliasing. Cameras that explicitly contain an anti-aliasing
    /// effect keep that effect and are never overridden by this default.
    /// </summary>
    public enum AntiAliasingMode
    {
        Disabled,
        FXAA,
        SMAA,
    }

    /// <summary>
    /// Project-wide anisotropic texture filtering mode (Unity <c>AnisotropicFiltering</c> parity).
    /// </summary>
    public enum AnisotropicFilteringMode
    {
        /// <summary>Disable anisotropic filtering for all textures (effective anisotropy = 1).</summary>
        Disable = 0,
        /// <summary>Use each texture's authored <c>AnisoLevel</c>.</summary>
        Enable = 1,
        /// <summary>Promote every mipmapped linear texture to at least <see cref="ForcedAnisotropyLevel"/>.</summary>
        ForceEnable = 2,
    }

    /// <summary>Minimum anisotropy applied to mipmapped linear textures under <see cref="AnisotropicFilteringMode.ForceEnable"/>.</summary>
    public const int ForcedAnisotropyLevel = 8;

    /// <summary>Current quality tier (Preview vs Full).</summary>
    public static QualityTier Tier
    {
        get => s_tier;
        set
        {
            if (s_tier == value) return;
            s_tier = value;
            ApplyTierDefaults(value);
            Touch();
            PipelineOverrideChanged?.Invoke();
        }
    }

    /// <summary>Changes whenever a quality setting changes.</summary>
    public static long Version => Interlocked.Read(ref s_version);

    /// <summary>
    /// Preferred shadow atlas edge length (power-of-two). Applied when shadows next need an
    /// atlas, resizing the existing atlas when its effective size differs.
    /// Clamped to [512, 8192].
    /// </summary>
    public static int ShadowAtlasSize
    {
        get => s_shadowAtlasSize;
        set
        {
            int v = value;
            if (v < 512) v = 512;
            if (v > 8192) v = 8192;
            // Snap down to power of two.
            int pot = 512;
            while (pot * 2 <= v) pot *= 2;
            bool changed = s_shadowAtlasSize != pot;
            s_shadowAtlasSize = pot;
            ShadowAtlas.PreferredSize = s_shadowAtlasSize;
            if (changed)
                Touch();
        }
    }

    /// <summary>
    /// Maximum world-space distance covered by directional-light shadows. Individual lights may
    /// request a shorter range; the effective range is the smaller of the two values.
    /// </summary>
    public static float ShadowDistance
    {
        get => s_shadowDistance;
        set
        {
            float v = float.IsFinite(value) ? value : 100f;
            v = Math.Clamp(v, 1f, 1000f);
            if (MathF.Abs(s_shadowDistance - v) < 0.001f) return;
            s_shadowDistance = v;
            Touch();
        }
    }

    /// <summary>
    /// Scales the on-screen share of every <see cref="LODGroup"/> when it chooses a level. 1 uses
    /// the levels' own thresholds; below 1 the coarser levels take over closer to the camera, above
    /// 1 further away. Non-finite and non-positive values fall back to 1.
    /// </summary>
    public static float LodBias
    {
        get => s_lodBias;
        set
        {
            float v = float.IsFinite(value) && value > 0f ? value : 1f;
            if (MathF.Abs(s_lodBias - v) < 1e-6f) return;
            s_lodBias = v;
            Touch();
        }
    }

    /// <summary>Quality cap on directional-light cascade count; valid levels are 1, 2 and 4.</summary>
    public static int MaxShadowCascades
    {
        get => s_maxShadowCascades;
        set
        {
            int count = SnapShadowCascades(value);
            if (s_maxShadowCascades == count) return;
            s_maxShadowCascades = count;
            Touch();
        }
    }

    internal static int SnapShadowCascades(int count) => count <= 1 ? 1 : count <= 2 ? 2 : 4;

    /// <summary>
    /// Global soft-shadow PCF kernel (Low=4 taps, Medium=8, High=16). Does not replace per-light
    /// Hard/Soft; only the soft path reads this.
    /// </summary>
    public static SoftShadowQuality SoftShadowQuality
    {
        get => s_softShadowQuality;
        set
        {
            int raw = (int)value;
            if (raw < 0 || raw > 2)
                raw = 1;
            var next = (global::XEngine.Runtime.Rendering.SoftShadowQuality)raw;
            if (s_softShadowQuality == next) return;
            s_softShadowQuality = next;
            Touch();
        }
    }

    /// <summary>When false, pipelines should skip shadow atlas work even if lights cast shadows.</summary>
    public static bool ShadowsEnabled
    {
        get => s_shadowsEnabled;
        set
        {
            if (s_shadowsEnabled == value) return;
            s_shadowsEnabled = value;
            Touch();
        }
    }

    /// <summary>Whether image effects should execute for the current quality tier.</summary>
    public static bool ImageEffectsEnabled
    {
        get => s_imageEffectsEnabled;
        set
        {
            if (s_imageEffectsEnabled == value) return;
            s_imageEffectsEnabled = value;
            Touch();
        }
    }

    /// <summary>
    /// Whether heavy screen-space / realtime-GI effects (GTAO, SSR, SSGI, SurfaceCache GI, DoF,
    /// MotionBlur) execute. Disabled in <see cref="QualityTier.Preview"/> so the editor SceneView
    /// keeps lightweight color-pipeline post-FX (Tonemapping, ColorGrading LUT, Bloom) at high FPS.
    /// </summary>
    public static bool HeavyImageEffectsEnabled
    {
        get => s_heavyImageEffectsEnabled;
        set
        {
            if (s_heavyImageEffectsEnabled == value) return;
            s_heavyImageEffectsEnabled = value;
            Touch();
        }
    }

    /// <summary>
    /// Default anti-aliasing used when a camera has no explicit FXAA, SMAA, or TAA effect.
    /// </summary>
    public static AntiAliasingMode AntiAliasing
    {
        get => s_antiAliasing;
        set
        {
            if (s_antiAliasing == value) return;
            s_antiAliasing = value;
            Touch();
        }
    }

    /// <summary>
    /// Active project working color space (Linear or Gamma). Updates <see cref="GlobalUniforms"/>
    /// immediately so shaders and post-processing observe the change on the next draw.
    /// </summary>
    public static ColorSpace ColorSpace
    {
        get => s_colorSpace;
        set
        {
            if (s_colorSpace == value) return;
            s_colorSpace = value;
            GlobalUniforms.SetColorSpace(value);
            Touch();
        }
    }

    /// <summary>
    /// Number of vertical blanks between presents on desktop players: <c>0</c> disables VSync,
    /// <c>1</c> syncs every VBlank, <c>2</c> syncs every second VBlank. Clamped to <c>[0, 2]</c>.
    /// Mobile platforms remain compositor-synchronized and use <see cref="Application.TargetFrameRate"/>.
    /// </summary>
    public static int VSyncCount
    {
        get => s_vSyncCount;
        set
        {
            int clamped = Math.Clamp(value, 0, 2);
            if (s_vSyncCount == clamped) return;
            s_vSyncCount = clamped;
            if (!Application.IsEditor && Window.InternalWindow != null)
                Window.VSync = clamped > 0;
            Touch();
        }
    }

    /// <summary>
    /// Project-wide anisotropic texture filtering policy (Disable, per-texture Enable, or ForceEnable).
    /// </summary>
    public static AnisotropicFilteringMode AnisotropicFiltering
    {
        get => s_anisotropicFiltering;
        set
        {
            int raw = (int)value;
            if (raw < 0 || raw > 2)
                raw = (int)AnisotropicFilteringMode.Enable;
            var next = (AnisotropicFilteringMode)raw;
            if (s_anisotropicFiltering == next) return;
            s_anisotropicFiltering = next;
            Touch();
        }
    }

    /// <summary>
    /// Computes the effective hardware anisotropy for a texture sampler given its authored level,
    /// filter modes, backend defaults, and <see cref="AnisotropicFiltering"/>.
    /// </summary>
    public static int ResolveEffectiveAnisotropy(
        int authoredAniso,
        TextureMin min,
        TextureMag mag,
        int defaultTrilinearAniso,
        int maxSupportedAniso)
        => ResolveEffectiveAnisotropy(s_anisotropicFiltering, authoredAniso, min, mag, defaultTrilinearAniso, maxSupportedAniso);

    /// <summary>Pure overload of <see cref="ResolveEffectiveAnisotropy(int, TextureMin, TextureMag, int, int)"/> for explicit mode evaluation.</summary>
    public static int ResolveEffectiveAnisotropy(
        AnisotropicFilteringMode mode,
        int authoredAniso,
        TextureMin min,
        TextureMag mag,
        int defaultTrilinearAniso,
        int maxSupportedAniso)
    {
        if (mag != TextureMag.Linear || min is not (TextureMin.LinearMipmapNearest or TextureMin.LinearMipmapLinear))
            return 1;
        if (mode == AnisotropicFilteringMode.Disable)
            return 1;

        int maxCap = Math.Max(1, maxSupportedAniso);
        int requested = authoredAniso <= 0
            ? (min == TextureMin.LinearMipmapLinear ? Math.Max(1, defaultTrilinearAniso) : 1)
            : authoredAniso;
        if (mode == AnisotropicFilteringMode.ForceEnable)
            requested = Math.Max(requested, ForcedAnisotropyLevel);

        return Math.Clamp(requested, 1, maxCap);
    }

    /// <summary>Pipeline override of the current tier.</summary>
    public static StandardRenderPipelineAsset? PipelineOverride => PipelineOverrideFor(s_tier);

    /// <summary>Pipeline override of a specific tier; null falls back to the graphics default.</summary>
    public static StandardRenderPipelineAsset? PipelineOverrideFor(QualityTier tier)
        => s_pipelineOverrides[(int)tier];

    /// <summary>
    /// Set a tier's pipeline override (null = fall back to the graphics default). Re-resolves the
    /// active pipeline immediately when the current tier is affected.
    /// </summary>
    public static void SetPipelineOverride(QualityTier tier, StandardRenderPipelineAsset? asset)
    {
        int index = (int)tier;
        if (index < 0 || index >= s_pipelineOverrides.Length)
            return;
        if (ReferenceEquals(s_pipelineOverrides[index], asset))
            return;
        s_pipelineOverrides[index] = asset;
        Touch();
        if (tier == s_tier)
            PipelineOverrideChanged?.Invoke();
    }

    /// <summary>Editor startup: Preview tier + 2048 atlas + lightweight color post-FX (no GTAO/SSR/GI).</summary>
    public static void ApplyEditorDefaults()
    {
        Tier = QualityTier.Preview;
        ShadowAtlasSize = 2048;
        ShadowDistance = 100f;
        MaxShadowCascades = 4;
        ShadowsEnabled = true;
        SoftShadowQuality = global::XEngine.Runtime.Rendering.SoftShadowQuality.Medium;
        ImageEffectsEnabled = true;
        HeavyImageEffectsEnabled = false;
        AntiAliasing = AntiAliasingMode.Disabled;
    }

    /// <summary>Player / play-mode: Full tier + 4096 atlas on desktop, 2048 / 2 cascades on mobile, 1024 / 2 cascades on Web/MiniGame.</summary>
    public static void ApplyPlayerDefaults()
    {
        Tier = QualityTier.Full;
#if XENGINE_WEB
        ShadowAtlasSize = 1024;
        ShadowDistance = 60f;
        MaxShadowCascades = 2;
        ShadowsEnabled = true;
        SoftShadowQuality = global::XEngine.Runtime.Rendering.SoftShadowQuality.Low;
#elif XENGINE_MOBILE
        ShadowAtlasSize = 2048;
        ShadowDistance = 75f;
        MaxShadowCascades = 2;
        ShadowsEnabled = true;
        SoftShadowQuality = global::XEngine.Runtime.Rendering.SoftShadowQuality.Low;
#else
        if (OperatingSystem.IsAndroid() || OperatingSystem.IsIOS()
            || Application.RuntimePlatform == ApplicationRuntimePlatform.HarmonyOS)
        {
            ShadowAtlasSize = 2048;
            ShadowDistance = 75f;
            MaxShadowCascades = 2;
            ShadowsEnabled = true;
            SoftShadowQuality = global::XEngine.Runtime.Rendering.SoftShadowQuality.Low;
        }
        else
        {
            ShadowAtlasSize = 4096;
            ShadowDistance = 100f;
            MaxShadowCascades = 4;
            ShadowsEnabled = true;
            SoftShadowQuality = global::XEngine.Runtime.Rendering.SoftShadowQuality.Medium;
        }
#endif
        ImageEffectsEnabled = true;
        HeavyImageEffectsEnabled = true;
        AntiAliasing = AntiAliasingMode.Disabled;
    }

    private static void ApplyTierDefaults(QualityTier tier)
    {
        if (tier == QualityTier.Preview)
        {
            if (s_shadowAtlasSize > 2048)
                ShadowAtlasSize = 2048;
            ImageEffectsEnabled = true;
            HeavyImageEffectsEnabled = false;
        }
        else
        {
            if (s_shadowAtlasSize < 4096)
                ShadowAtlasSize = 4096;
            ImageEffectsEnabled = true;
            HeavyImageEffectsEnabled = true;
        }
    }

    private static void Touch() => Interlocked.Increment(ref s_version);
}
