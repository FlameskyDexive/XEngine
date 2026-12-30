using System;
using System.Collections.Generic;

using XEngine.Editor.AssetBundles.PlatformVariants;
using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Editor.Build;
using XEngine.Editor.Build.Web;

namespace XEngine.Editor.Projects.Build;

public enum WebSubTarget
{
    Browser = 0,
    WeChat = 1,
    Douyin = 2,
    Alipay = 3,
    Baidu = 4,
    Taobao = 5,
    Kuaishou = 6,
    QQ = 7,
    WeChatMiniProgram = 8,
    XiaomiQuickGame = 9,
    OppoQuickGame = 10,
    VivoQuickGame = 11,
    HuaweiQuickGame = 12,
    HonorQuickGame = 13,
}

public enum WebGraphicsMode
{
    WebGL2Only = 0,
    WebGpuWithWebGL2Fallback = 1,
}

public enum WebAssetDeliveryMode
{
    SubpackageOnly = 0,
    HybridFirstSceneAndCdn = 1,
    RemoteCdn = 2,
    FourTierSubpackageAndCdn = 3,
}

public enum WebOutputMode
{
    ExportProject = 0,
    BuildAndPreview = 1,
}

public enum WebSplashFitMode
{
    Contain = 0,
    Cover = 1,
    FitWidth = 2,
    FitHeight = 3,
}

public enum WebTextureVariantMode
{
    SingleFormat = 0,
    MultiVariantCdn = 1,
}

public enum WebAstcBlockSize
{
    Block4x4 = 0,
    Block6x6 = 1,
    Block8x8 = 2,
}

/// <summary>Web / mini-game player settings. One pipeline; sub-targets pick the JS adapter.</summary>
public sealed class WebBuildProfile : PlatformBuildProfile
{
    public WebSubTarget SubTarget = WebSubTarget.Browser;

    /// <summary>
    /// Mono-WASM SIMD. Douyin publish always writes <c>false</c> regardless of this field
    /// (Douyin iOS containers reject SIMD).
    /// </summary>
    public bool WasmEnableSIMD = true;

    public string ApplicationId = "com.xengine.game";

    /// <summary>Optional BuildVariants folder for handheld browsers. Desktop
    /// browsers keep the default package. Mini-games use their own profile.</summary>
    public string MobileBinaryVariant = string.Empty;

    /// <summary>CSS selector or emscripten canvas target. Mini-game adapters assign Module.canvas.</summary>
    public string CanvasSelector = "#canvas";

    /// <summary>WeChat mini-game AppID. Defaults to WeChat's official mini-game tourist AppID for local DevTools testing.</summary>
    public string WeChatAppId = WebHostTemplates.WeChatGameTouristAppId;

    /// <summary>Douyin mini-game AppID. Defaults to <c>testAppId</c> for local DevTools testing.</summary>
    public string DouyinAppId = "testAppId";

    /// <summary>
    /// Optional generic AppID override for Alipay, Baidu, Taobao, Kuaishou, QQ, WeChat MiniProgram,
    /// and QuickGame targets. When empty, falls back to platform-specific AppID fields or defaults.
    /// </summary>
    public string PlatformAppId = string.Empty;

    /// <summary>Mini-game orientation written to <c>game.json</c> (<c>landscape</c> or <c>portrait</c>).</summary>
    public string DeviceOrientation = "landscape";

    /// <summary>Enables iOS high-performance mode in <c>game.json</c> for WeChat and Douyin.</summary>
    public bool EnableIOSHighPerformanceMode = true;

    /// <summary>Ships only <c>dotnet.native.wasm.br</c> in mini-game main package <c>wasm/</c> to stay well under the 4 MiB cap.</summary>
    public bool UseBrotliWasmOnly = true;

    /// <summary>Graphics backend preference. Douyin always enforces <see cref="WebGraphicsMode.WebGL2Only"/>.</summary>
    public WebGraphicsMode GraphicsMode = WebGraphicsMode.WebGL2Only;

    /// <summary>Controls whether packaged game assets stay in <c>cdn/</c> subpackage or split to <c>cdn-remote/</c>.</summary>
    public WebAssetDeliveryMode AssetDeliveryMode = WebAssetDeliveryMode.SubpackageOnly;

    /// <summary>Optional assembly names (without extension) deferred out of boot <c>dotnet*</c> into <c>dotnet-lazy*</c> subpackages.</summary>
    public List<string> DeferredCodeAssemblies = [];

    /// <summary>
    /// Optional logical asset/bundle path prefixes or filenames pinned to Layer 2 named local subpackages
    /// (<c>sub-a/</c>, <c>sub-b/</c>, …) when <see cref="AssetDeliveryMode"/> is <see cref="WebAssetDeliveryMode.FourTierSubpackageAndCdn"/>.
    /// </summary>
    public List<string> LocalSubpackageBundles = [];

    /// <summary>Optional HTTPS base URL where <c>cdn-remote/</c> assets are uploaded.</summary>
    public string CdnBaseUrl = string.Empty;

    /// <summary>Maximum texture dimension for Web / mini-game builds (clamps VRAM usage on iOS containers).</summary>
    public int MaxTextureSize = 1024;

    /// <summary>Target texture variant format for Web / mini-game builds.</summary>
    public TextureVariantFormat TextureFormat = TextureVariantFormat.Automatic;

    /// <summary>
    /// Controls whether Web/MiniGame textures ship as a single format (<see cref="WebTextureVariantMode.SingleFormat"/>)
    /// or emit ASTC + ETC2 + PNG fallback variants with <c>texture-variants.json</c> for runtime GPU negotiation.
    /// </summary>
    public WebTextureVariantMode TextureVariantMode = WebTextureVariantMode.SingleFormat;

    /// <summary>ASTC block footprint used when ASTC encoding is enabled for Web/MiniGame (defaults to 6x6 = 3.56 bpp).</summary>
    public WebAstcBlockSize AstcBlockSize = WebAstcBlockSize.Block6x6;

    /// <summary>Maximum device pixel ratio applied to the mini-game canvas (caps VRAM &amp; fill-rate on high-DPI phones).</summary>
    public float MaxDevicePixelRatio = 2.0f;

    /// <summary>Maximum concurrent mini-game SFX audio channels before LRU voice stealing activates.</summary>
    public int MaxAudioChannels = 10;

    /// <summary>Whether mini-game audio obeys the device hardware mute switch (iOS).</summary>
    public bool ObeyMuteSwitch = true;

    /// <summary>Emits clean-room <c>openDataContext/</c> scaffold on platforms that support OpenDataContext (WeChat/Douyin/Baidu/QQ).</summary>
    public bool EnableOpenDataContext = false;

    /// <summary>Optional external PEM certificate path for OEM QuickGame RPK signing (never commit private keys).</summary>
    public string QuickGameCertificatePath = string.Empty;

    /// <summary>Optional external PEM private key path for OEM QuickGame RPK signing (never commit private keys).</summary>
    public string QuickGamePrivateKeyPath = string.Empty;

    /// <summary>Mini-game <c>networkTimeout.downloadFile</c> (ms) written to <c>game.json</c>. Defaults to 300s for large remote bundles.</summary>
    public int DownloadTimeoutMs = MiniGamePlatformRegistry.DefaultMiniGameDownloadTimeoutMs;

    /// <summary>Local <c>USER_DATA_PATH</c> LRU disk cache quota in bytes (defaults to 150 MiB, leaving ~50 MiB headroom under 200 MiB container cap).</summary>
    public long MaxLocalCacheBytes = MiniGameCacheAndDownloaderTemplate.DefaultMaxLocalCacheBytes;

    /// <summary>Enables the zero-dependency WebGL2/WebGL1 first-screen splash renderer during mini-game cold start.</summary>
    public bool EnableFirstScreenSplash = true;

    /// <summary>Splash background hex color (e.g. <c>#10161E</c>).</summary>
    public string SplashBackgroundHex = "#10161E";

    /// <summary>Splash progress bar fill hex color (e.g. <c>#3DC5DE</c>).</summary>
    public string SplashProgressColorHex = "#3DC5DE";

    /// <summary>Optional project-relative or absolute path to a splash logo image (PNG/JPG).</summary>
    public string SplashLogoAssetPath = string.Empty;

    /// <summary>Optional project-relative or absolute path to a splash background image (PNG/JPG).</summary>
    public string SplashBackgroundAssetPath = string.Empty;

    /// <summary>Aspect-ratio fitting mode for <see cref="SplashBackgroundAssetPath"/>.</summary>
    public WebSplashFitMode SplashBackgroundFit = WebSplashFitMode.Cover;

    /// <summary>Output mode for Build vs Export Project only.</summary>
    public WebOutputMode OutputMode = WebOutputMode.BuildAndPreview;

    /// <summary>Declarative engine subsystem feature stripping options (Auto / Manual / Disabled).</summary>
    public WebFeatureStripOptions FeatureStrip = new();

    public override void OnGUI(Paper paper) => OnGUI(paper, null);

    public override void OnGUI(Paper paper, Action? onChanged)
    {
        Action persist = onChanged ?? EditorRegistries.SaveSettings;
        EditorGUI.SettingsRow(paper, "web_target", "Target", () =>
            Origami.EnumDropdown(paper, "web_target_v", SubTarget,
                value => { SubTarget = value; persist(); }).Show(), separator: false);
        EditorGUI.SettingsRow(paper, "web_output", "Output", () =>
            Origami.EnumDropdown(paper, "web_output_v", OutputMode,
                value => { OutputMode = value; persist(); }).Show());
        if (SubTarget == WebSubTarget.Browser)
            EditorGUI.SettingsRow(paper, "web_mobile_variant", "Mobile Binary Variant", () =>
                Origami.TextField(paper, "web_mobile_variant_v", MobileBinaryVariant,
                    value => { MobileBinaryVariant = value; persist(); }).Show());
        if (MiniGamePlatformRegistry.Get(SubTarget).AllowWebGpu)
            EditorGUI.SettingsRow(paper, "web_graphics", "Graphics Backend", () =>
                Origami.EnumDropdown(paper, "web_graphics_v", GraphicsMode, value =>
                {
                    GraphicsMode = value;
                    if (value == WebGraphicsMode.WebGpuWithWebGL2Fallback)
                        FeatureStrip.EnableWebGpu = true;
                    persist();
                }).Show());
    }

    public override Type GetPipelineType() => typeof(WebBuildPipeline);

    public override void ToDefault()
    {
        SubTarget = WebSubTarget.Browser;
        WasmEnableSIMD = true;
        ApplicationId = "com.xengine.game";
        MobileBinaryVariant = string.Empty;
        CanvasSelector = "#canvas";
        WeChatAppId = WebHostTemplates.WeChatGameTouristAppId;
        DouyinAppId = "testAppId";
        PlatformAppId = string.Empty;
        DeviceOrientation = "landscape";
        EnableIOSHighPerformanceMode = true;
        UseBrotliWasmOnly = true;
        GraphicsMode = WebGraphicsMode.WebGL2Only;
        AssetDeliveryMode = WebAssetDeliveryMode.SubpackageOnly;
        DeferredCodeAssemblies = [];
        LocalSubpackageBundles = [];
        CdnBaseUrl = string.Empty;
        MaxTextureSize = 1024;
        TextureFormat = TextureVariantFormat.Automatic;
        TextureVariantMode = WebTextureVariantMode.SingleFormat;
        AstcBlockSize = WebAstcBlockSize.Block6x6;
        MaxDevicePixelRatio = 2.0f;
        MaxAudioChannels = 10;
        ObeyMuteSwitch = true;
        EnableOpenDataContext = false;
        QuickGameCertificatePath = string.Empty;
        QuickGamePrivateKeyPath = string.Empty;
        DownloadTimeoutMs = MiniGamePlatformRegistry.DefaultMiniGameDownloadTimeoutMs;
        MaxLocalCacheBytes = MiniGameCacheAndDownloaderTemplate.DefaultMaxLocalCacheBytes;
        EnableFirstScreenSplash = true;
        SplashBackgroundHex = "#10161E";
        SplashProgressColorHex = "#3DC5DE";
        SplashLogoAssetPath = string.Empty;
        SplashBackgroundAssetPath = string.Empty;
        SplashBackgroundFit = WebSplashFitMode.Cover;
        OutputMode = WebOutputMode.BuildAndPreview;
        FeatureStrip = new WebFeatureStripOptions();
        ScriptingDefineSymbols = [];
    }

    internal string ResolveEffectiveAppId(MiniGamePlatformDescriptor descriptor)
    {
        if (!string.IsNullOrWhiteSpace(PlatformAppId))
            return PlatformAppId.Trim();
        return descriptor.SubTarget switch
        {
            WebSubTarget.WeChat => string.IsNullOrWhiteSpace(WeChatAppId) ? descriptor.DefaultAppId : WeChatAppId.Trim(),
            WebSubTarget.Douyin => string.IsNullOrWhiteSpace(DouyinAppId) ? descriptor.DefaultAppId : DouyinAppId.Trim(),
            _ => descriptor.DefaultAppId,
        };
    }

    public override void ModifyDefines(List<string> defines)
    {
        defines.Add("XENGINE_WEB");
        defines.Add("XENGINE_MOBILE");
        string symbol = MiniGamePlatformRegistry.Get(SubTarget).DefineSymbol;
        if (!string.IsNullOrEmpty(symbol))
            defines.Add(symbol);
    }
}
