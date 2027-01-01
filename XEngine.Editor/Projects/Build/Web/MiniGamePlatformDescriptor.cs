// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Editor.Projects.Build;

namespace XEngine.Editor.Build.Web;

/// <summary>High-level container family for Web and MiniGame targets.</summary>
internal enum MiniGameFamily
{
    Browser = 0,
    /// <summary>Super-app JS mini-game containers (WeChat, Douyin, Alipay, Baidu, Taobao, Kuaishou, QQ, MiniProgram).</summary>
    MiniGameContainer = 1,
    /// <summary>OEM quick-game RPK runtime containers (Xiaomi, OPPO, VIVO, Huawei, Honor).</summary>
    QuickGameRuntime = 2,
}

/// <summary>Platform manifest file schema generated for a mini-game export.</summary>
internal enum MiniGameManifestSchema
{
    None = 0,
    WeChatGameJson = 1,
    DouyinGameJson = 2,
    AlipayGameJson = 3,
    BaiduSwanJson = 4,
    TaobaoMiniJson = 5,
    WeChatMiniProgram = 6,
    QuickGameManifest = 7,
}

/// <summary>
/// Declarative capability and packaging specification for a Web / MiniGame / QuickGame target.
/// Keeps platform-specific limits, API namespaces, WASM constraints, and runtime workarounds in one
/// registry instead of scattering <c>if (isDouyin)</c> checks across packagers and templates.
/// </summary>
internal sealed record MiniGamePlatformDescriptor(
    WebSubTarget SubTarget,
    string Id,
    string OutputDirectoryName,
    string DisplayName,
    MiniGameFamily Family,
    MiniGameManifestSchema ManifestSchema,
    string GlobalApiName,
    string WasmApiName,
    string DefineSymbol,
    bool AllowSimd,
    bool AllowWasmExceptionHandling,
    bool AllowWebGpu,
    bool PreferBrotliWasmOnly,
    int MaxConcurrentDownloads,
    int DefaultDownloadTimeoutMs,
    long MainPackageLimitBytes,
    long TotalPackageLimitBytes,
    long SingleSubpackageBudgetBytes,
    bool RequiresSubpackageEntryJs,
    bool NeedsAndroidFirstTickDelay,
    bool NeedsIosCanvasSwapFix,
    bool SupportsOpenDataContext,
    string DefaultAppId,
    float DefaultMaxDpr = 2.0f,
    bool SupportsCompressedWebcil = false)
{
    internal bool IsMiniGame => Family != MiniGameFamily.Browser;

    internal bool ResolveEffectiveSimd(bool requestedSimd) => AllowSimd && requestedSimd;

    internal bool ResolveEffectiveWebGpu(bool requestedWebGpu) => AllowWebGpu && requestedWebGpu;
}

/// <summary>Central registry of supported Web, MiniGame, and QuickGame platform descriptors.</summary>
internal static class MiniGamePlatformRegistry
{
    internal const long DefaultMainPackageLimitBytes = 4L * 1024 * 1024;
    internal const long DefaultTotalPackageLimitBytes = 20L * 1024 * 1024;
    internal const long DefaultQuickGameTotalLimitBytes = 30L * 1024 * 1024;
    internal const long DefaultSingleSubpackageBudgetBytes = (7L * 1024 * 1024) / 2; // 3.5 MiB
    internal const int DefaultMiniGameDownloadTimeoutMs = 300_000;

    internal static readonly MiniGamePlatformDescriptor Browser = new(
        SubTarget: WebSubTarget.Browser,
        Id: "browser",
        OutputDirectoryName: "wwwroot",
        DisplayName: "Browser",
        Family: MiniGameFamily.Browser,
        ManifestSchema: MiniGameManifestSchema.None,
        GlobalApiName: string.Empty,
        WasmApiName: "WebAssembly",
        DefineSymbol: string.Empty,
        AllowSimd: true,
        AllowWasmExceptionHandling: true,
        AllowWebGpu: true,
        PreferBrotliWasmOnly: false,
        MaxConcurrentDownloads: 8,
        DefaultDownloadTimeoutMs: 60_000,
        MainPackageLimitBytes: long.MaxValue,
        TotalPackageLimitBytes: long.MaxValue,
        SingleSubpackageBudgetBytes: DefaultSingleSubpackageBudgetBytes,
        RequiresSubpackageEntryJs: false,
        NeedsAndroidFirstTickDelay: false,
        NeedsIosCanvasSwapFix: false,
        SupportsOpenDataContext: false,
        DefaultAppId: string.Empty);

    internal static readonly MiniGamePlatformDescriptor WeChat = new(
        SubTarget: WebSubTarget.WeChat,
        Id: "wechat",
        OutputDirectoryName: "wechat",
        DisplayName: "WeChat",
        Family: MiniGameFamily.MiniGameContainer,
        ManifestSchema: MiniGameManifestSchema.WeChatGameJson,
        GlobalApiName: "wx",
        WasmApiName: "WXWebAssembly",
        DefineSymbol: "XENGINE_WECHAT",
        AllowSimd: true,
        AllowWasmExceptionHandling: false,
        AllowWebGpu: true,
        PreferBrotliWasmOnly: false,
        MaxConcurrentDownloads: 6,
        DefaultDownloadTimeoutMs: DefaultMiniGameDownloadTimeoutMs,
        MainPackageLimitBytes: DefaultMainPackageLimitBytes,
        TotalPackageLimitBytes: DefaultTotalPackageLimitBytes,
        SingleSubpackageBudgetBytes: DefaultSingleSubpackageBudgetBytes,
        RequiresSubpackageEntryJs: true,
        NeedsAndroidFirstTickDelay: true,
        NeedsIosCanvasSwapFix: true,
        SupportsOpenDataContext: true,
        DefaultAppId: WebHostTemplates.WeChatGameTouristAppId,
        SupportsCompressedWebcil: true);

    internal static readonly MiniGamePlatformDescriptor Douyin = new(
        SubTarget: WebSubTarget.Douyin,
        Id: "douyin",
        OutputDirectoryName: "douyin",
        DisplayName: "Douyin",
        Family: MiniGameFamily.MiniGameContainer,
        ManifestSchema: MiniGameManifestSchema.DouyinGameJson,
        GlobalApiName: "tt",
        WasmApiName: "TTWebAssembly",
        DefineSymbol: "XENGINE_DOUYIN",
        AllowSimd: false,
        AllowWasmExceptionHandling: false,
        AllowWebGpu: false,
        PreferBrotliWasmOnly: true,
        MaxConcurrentDownloads: 4,
        DefaultDownloadTimeoutMs: DefaultMiniGameDownloadTimeoutMs,
        MainPackageLimitBytes: DefaultMainPackageLimitBytes,
        TotalPackageLimitBytes: DefaultTotalPackageLimitBytes,
        SingleSubpackageBudgetBytes: DefaultSingleSubpackageBudgetBytes,
        RequiresSubpackageEntryJs: true,
        NeedsAndroidFirstTickDelay: false,
        NeedsIosCanvasSwapFix: true,
        SupportsOpenDataContext: true,
        DefaultAppId: "testAppId",
        SupportsCompressedWebcil: true);

    internal static readonly MiniGamePlatformDescriptor Alipay = new(
        SubTarget: WebSubTarget.Alipay,
        Id: "alipay",
        OutputDirectoryName: "alipay",
        DisplayName: "Alipay",
        Family: MiniGameFamily.MiniGameContainer,
        ManifestSchema: MiniGameManifestSchema.AlipayGameJson,
        GlobalApiName: "my",
        WasmApiName: "MYWebAssembly",
        DefineSymbol: "XENGINE_ALIPAY",
        AllowSimd: false,
        AllowWasmExceptionHandling: false,
        AllowWebGpu: false,
        PreferBrotliWasmOnly: true,
        MaxConcurrentDownloads: 6,
        DefaultDownloadTimeoutMs: DefaultMiniGameDownloadTimeoutMs,
        MainPackageLimitBytes: DefaultMainPackageLimitBytes,
        TotalPackageLimitBytes: DefaultTotalPackageLimitBytes,
        SingleSubpackageBudgetBytes: DefaultSingleSubpackageBudgetBytes,
        RequiresSubpackageEntryJs: true,
        NeedsAndroidFirstTickDelay: false,
        NeedsIosCanvasSwapFix: false,
        SupportsOpenDataContext: false,
        DefaultAppId: "testAlipayAppId");

    internal static readonly MiniGamePlatformDescriptor Baidu = new(
        SubTarget: WebSubTarget.Baidu,
        Id: "baidu",
        OutputDirectoryName: "baidu",
        DisplayName: "Baidu",
        Family: MiniGameFamily.MiniGameContainer,
        ManifestSchema: MiniGameManifestSchema.BaiduSwanJson,
        GlobalApiName: "swan",
        WasmApiName: "SWANWebAssembly",
        DefineSymbol: "XENGINE_BAIDU",
        AllowSimd: false,
        AllowWasmExceptionHandling: false,
        AllowWebGpu: false,
        PreferBrotliWasmOnly: true,
        MaxConcurrentDownloads: 6,
        DefaultDownloadTimeoutMs: DefaultMiniGameDownloadTimeoutMs,
        MainPackageLimitBytes: DefaultMainPackageLimitBytes,
        TotalPackageLimitBytes: DefaultTotalPackageLimitBytes,
        SingleSubpackageBudgetBytes: DefaultSingleSubpackageBudgetBytes,
        RequiresSubpackageEntryJs: true,
        NeedsAndroidFirstTickDelay: false,
        NeedsIosCanvasSwapFix: true,
        SupportsOpenDataContext: true,
        DefaultAppId: "testBaiduAppId");

    internal static readonly MiniGamePlatformDescriptor Taobao = new(
        SubTarget: WebSubTarget.Taobao,
        Id: "taobao",
        OutputDirectoryName: "taobao",
        DisplayName: "Taobao",
        Family: MiniGameFamily.MiniGameContainer,
        ManifestSchema: MiniGameManifestSchema.TaobaoMiniJson,
        GlobalApiName: "my",
        WasmApiName: "MYWebAssembly",
        DefineSymbol: "XENGINE_TAOBAO",
        AllowSimd: false,
        AllowWasmExceptionHandling: false,
        AllowWebGpu: false,
        PreferBrotliWasmOnly: true,
        MaxConcurrentDownloads: 6,
        DefaultDownloadTimeoutMs: DefaultMiniGameDownloadTimeoutMs,
        MainPackageLimitBytes: DefaultMainPackageLimitBytes,
        TotalPackageLimitBytes: DefaultTotalPackageLimitBytes,
        SingleSubpackageBudgetBytes: DefaultSingleSubpackageBudgetBytes,
        RequiresSubpackageEntryJs: true,
        NeedsAndroidFirstTickDelay: false,
        NeedsIosCanvasSwapFix: true,
        SupportsOpenDataContext: false,
        DefaultAppId: "testTaobaoAppId");

    internal static readonly MiniGamePlatformDescriptor Kuaishou = new(
        SubTarget: WebSubTarget.Kuaishou,
        Id: "kuaishou",
        OutputDirectoryName: "kuaishou",
        DisplayName: "Kuaishou",
        Family: MiniGameFamily.MiniGameContainer,
        ManifestSchema: MiniGameManifestSchema.WeChatGameJson,
        GlobalApiName: "ks",
        WasmApiName: "KSWebAssembly",
        DefineSymbol: "XENGINE_KUAISHOU",
        AllowSimd: false,
        AllowWasmExceptionHandling: false,
        AllowWebGpu: false,
        PreferBrotliWasmOnly: true,
        MaxConcurrentDownloads: 5,
        DefaultDownloadTimeoutMs: DefaultMiniGameDownloadTimeoutMs,
        MainPackageLimitBytes: DefaultMainPackageLimitBytes,
        TotalPackageLimitBytes: DefaultTotalPackageLimitBytes,
        SingleSubpackageBudgetBytes: DefaultSingleSubpackageBudgetBytes,
        RequiresSubpackageEntryJs: true,
        NeedsAndroidFirstTickDelay: false,
        NeedsIosCanvasSwapFix: true,
        SupportsOpenDataContext: false,
        DefaultAppId: "testKuaishouAppId");

    internal static readonly MiniGamePlatformDescriptor QQ = new(
        SubTarget: WebSubTarget.QQ,
        Id: "qq",
        OutputDirectoryName: "qq",
        DisplayName: "QQ",
        Family: MiniGameFamily.MiniGameContainer,
        ManifestSchema: MiniGameManifestSchema.WeChatGameJson,
        GlobalApiName: "qq",
        WasmApiName: "QQWebAssembly",
        DefineSymbol: "XENGINE_QQ",
        AllowSimd: true,
        AllowWasmExceptionHandling: false,
        AllowWebGpu: false,
        PreferBrotliWasmOnly: false,
        MaxConcurrentDownloads: 6,
        DefaultDownloadTimeoutMs: DefaultMiniGameDownloadTimeoutMs,
        MainPackageLimitBytes: DefaultMainPackageLimitBytes,
        TotalPackageLimitBytes: DefaultTotalPackageLimitBytes,
        SingleSubpackageBudgetBytes: DefaultSingleSubpackageBudgetBytes,
        RequiresSubpackageEntryJs: true,
        NeedsAndroidFirstTickDelay: false,
        NeedsIosCanvasSwapFix: true,
        SupportsOpenDataContext: true,
        DefaultAppId: "testQQAppId",
        SupportsCompressedWebcil: true);

    internal static readonly MiniGamePlatformDescriptor WeChatMiniProgram = new(
        SubTarget: WebSubTarget.WeChatMiniProgram,
        Id: "wechat-miniprogram",
        OutputDirectoryName: "wechat-miniprogram",
        DisplayName: "WeChatMiniProgram",
        Family: MiniGameFamily.MiniGameContainer,
        ManifestSchema: MiniGameManifestSchema.WeChatMiniProgram,
        GlobalApiName: "wx",
        WasmApiName: "WXWebAssembly",
        DefineSymbol: "XENGINE_WECHAT_MINIPROGRAM",
        AllowSimd: true,
        AllowWasmExceptionHandling: false,
        AllowWebGpu: false,
        PreferBrotliWasmOnly: true,
        MaxConcurrentDownloads: 6,
        DefaultDownloadTimeoutMs: DefaultMiniGameDownloadTimeoutMs,
        MainPackageLimitBytes: DefaultMainPackageLimitBytes,
        TotalPackageLimitBytes: DefaultTotalPackageLimitBytes,
        SingleSubpackageBudgetBytes: DefaultSingleSubpackageBudgetBytes,
        RequiresSubpackageEntryJs: true,
        NeedsAndroidFirstTickDelay: false,
        NeedsIosCanvasSwapFix: false,
        SupportsOpenDataContext: false,
        DefaultAppId: "touristappid",
        SupportsCompressedWebcil: true);

    internal static readonly MiniGamePlatformDescriptor XiaomiQuickGame = new(
        SubTarget: WebSubTarget.XiaomiQuickGame,
        Id: "xiaomi",
        OutputDirectoryName: "xiaomi",
        DisplayName: "XiaomiQuickGame",
        Family: MiniGameFamily.QuickGameRuntime,
        ManifestSchema: MiniGameManifestSchema.QuickGameManifest,
        GlobalApiName: "qg",
        WasmApiName: "WebAssembly",
        DefineSymbol: "XENGINE_XIAOMI_QUICKGAME",
        AllowSimd: false,
        AllowWasmExceptionHandling: false,
        AllowWebGpu: false,
        PreferBrotliWasmOnly: true,
        MaxConcurrentDownloads: 6,
        DefaultDownloadTimeoutMs: DefaultMiniGameDownloadTimeoutMs,
        MainPackageLimitBytes: DefaultMainPackageLimitBytes,
        TotalPackageLimitBytes: DefaultQuickGameTotalLimitBytes,
        SingleSubpackageBudgetBytes: DefaultSingleSubpackageBudgetBytes,
        RequiresSubpackageEntryJs: false,
        NeedsAndroidFirstTickDelay: false,
        NeedsIosCanvasSwapFix: false,
        SupportsOpenDataContext: false,
        DefaultAppId: "com.xengine.xiaomi.quickgame");

    internal static readonly MiniGamePlatformDescriptor OppoQuickGame = new(
        SubTarget: WebSubTarget.OppoQuickGame,
        Id: "oppo",
        OutputDirectoryName: "oppo",
        DisplayName: "OppoQuickGame",
        Family: MiniGameFamily.QuickGameRuntime,
        ManifestSchema: MiniGameManifestSchema.QuickGameManifest,
        GlobalApiName: "qg",
        WasmApiName: "WebAssembly",
        DefineSymbol: "XENGINE_OPPO_QUICKGAME",
        AllowSimd: false,
        AllowWasmExceptionHandling: false,
        AllowWebGpu: false,
        PreferBrotliWasmOnly: true,
        MaxConcurrentDownloads: 6,
        DefaultDownloadTimeoutMs: DefaultMiniGameDownloadTimeoutMs,
        MainPackageLimitBytes: DefaultMainPackageLimitBytes,
        TotalPackageLimitBytes: DefaultQuickGameTotalLimitBytes,
        SingleSubpackageBudgetBytes: DefaultSingleSubpackageBudgetBytes,
        RequiresSubpackageEntryJs: false,
        NeedsAndroidFirstTickDelay: false,
        NeedsIosCanvasSwapFix: false,
        SupportsOpenDataContext: false,
        DefaultAppId: "com.xengine.oppo.quickgame");

    internal static readonly MiniGamePlatformDescriptor VivoQuickGame = new(
        SubTarget: WebSubTarget.VivoQuickGame,
        Id: "vivo",
        OutputDirectoryName: "vivo",
        DisplayName: "VivoQuickGame",
        Family: MiniGameFamily.QuickGameRuntime,
        ManifestSchema: MiniGameManifestSchema.QuickGameManifest,
        GlobalApiName: "qg",
        WasmApiName: "WebAssembly",
        DefineSymbol: "XENGINE_VIVO_QUICKGAME",
        AllowSimd: false,
        AllowWasmExceptionHandling: false,
        AllowWebGpu: false,
        PreferBrotliWasmOnly: true,
        MaxConcurrentDownloads: 6,
        DefaultDownloadTimeoutMs: DefaultMiniGameDownloadTimeoutMs,
        MainPackageLimitBytes: DefaultMainPackageLimitBytes,
        TotalPackageLimitBytes: DefaultQuickGameTotalLimitBytes,
        SingleSubpackageBudgetBytes: DefaultSingleSubpackageBudgetBytes,
        RequiresSubpackageEntryJs: false,
        NeedsAndroidFirstTickDelay: false,
        NeedsIosCanvasSwapFix: false,
        SupportsOpenDataContext: false,
        DefaultAppId: "com.xengine.vivo.quickgame");

    internal static readonly MiniGamePlatformDescriptor HuaweiQuickGame = new(
        SubTarget: WebSubTarget.HuaweiQuickGame,
        Id: "huawei",
        OutputDirectoryName: "huawei",
        DisplayName: "HuaweiQuickGame",
        Family: MiniGameFamily.QuickGameRuntime,
        ManifestSchema: MiniGameManifestSchema.QuickGameManifest,
        GlobalApiName: "qg",
        WasmApiName: "WebAssembly",
        DefineSymbol: "XENGINE_HUAWEI_QUICKGAME",
        AllowSimd: false,
        AllowWasmExceptionHandling: false,
        AllowWebGpu: false,
        PreferBrotliWasmOnly: true,
        MaxConcurrentDownloads: 6,
        DefaultDownloadTimeoutMs: DefaultMiniGameDownloadTimeoutMs,
        MainPackageLimitBytes: DefaultMainPackageLimitBytes,
        TotalPackageLimitBytes: DefaultQuickGameTotalLimitBytes,
        SingleSubpackageBudgetBytes: DefaultSingleSubpackageBudgetBytes,
        RequiresSubpackageEntryJs: false,
        NeedsAndroidFirstTickDelay: false,
        NeedsIosCanvasSwapFix: false,
        SupportsOpenDataContext: false,
        DefaultAppId: "com.xengine.huawei.quickgame");

    internal static readonly MiniGamePlatformDescriptor HonorQuickGame = new(
        SubTarget: WebSubTarget.HonorQuickGame,
        Id: "honor",
        OutputDirectoryName: "honor",
        DisplayName: "HonorQuickGame",
        Family: MiniGameFamily.QuickGameRuntime,
        ManifestSchema: MiniGameManifestSchema.QuickGameManifest,
        GlobalApiName: "qg",
        WasmApiName: "WebAssembly",
        DefineSymbol: "XENGINE_HONOR_QUICKGAME",
        AllowSimd: false,
        AllowWasmExceptionHandling: false,
        AllowWebGpu: false,
        PreferBrotliWasmOnly: true,
        MaxConcurrentDownloads: 6,
        DefaultDownloadTimeoutMs: DefaultMiniGameDownloadTimeoutMs,
        MainPackageLimitBytes: DefaultMainPackageLimitBytes,
        TotalPackageLimitBytes: DefaultQuickGameTotalLimitBytes,
        SingleSubpackageBudgetBytes: DefaultSingleSubpackageBudgetBytes,
        RequiresSubpackageEntryJs: false,
        NeedsAndroidFirstTickDelay: false,
        NeedsIosCanvasSwapFix: false,
        SupportsOpenDataContext: false,
        DefaultAppId: "com.xengine.honor.quickgame");

    private static readonly MiniGamePlatformDescriptor[] s_all =
    [
        Browser,
        WeChat,
        Douyin,
        Alipay,
        Baidu,
        Taobao,
        Kuaishou,
        QQ,
        WeChatMiniProgram,
        XiaomiQuickGame,
        OppoQuickGame,
        VivoQuickGame,
        HuaweiQuickGame,
        HonorQuickGame,
    ];

    private static readonly MiniGamePlatformDescriptor[] s_miniGames =
    [
        WeChat,
        Douyin,
        Alipay,
        Baidu,
        Taobao,
        Kuaishou,
        QQ,
        WeChatMiniProgram,
        XiaomiQuickGame,
        OppoQuickGame,
        VivoQuickGame,
        HuaweiQuickGame,
        HonorQuickGame,
    ];

    internal static IReadOnlyList<MiniGamePlatformDescriptor> All => s_all;

    internal static IReadOnlyList<MiniGamePlatformDescriptor> AllMiniGamePlatforms => s_miniGames;

    internal static MiniGamePlatformDescriptor Get(WebSubTarget subTarget) => subTarget switch
    {
        WebSubTarget.WeChat => WeChat,
        WebSubTarget.Douyin => Douyin,
        WebSubTarget.Alipay => Alipay,
        WebSubTarget.Baidu => Baidu,
        WebSubTarget.Taobao => Taobao,
        WebSubTarget.Kuaishou => Kuaishou,
        WebSubTarget.QQ => QQ,
        WebSubTarget.WeChatMiniProgram => WeChatMiniProgram,
        WebSubTarget.XiaomiQuickGame => XiaomiQuickGame,
        WebSubTarget.OppoQuickGame => OppoQuickGame,
        WebSubTarget.VivoQuickGame => VivoQuickGame,
        WebSubTarget.HuaweiQuickGame => HuaweiQuickGame,
        WebSubTarget.HonorQuickGame => HonorQuickGame,
        _ => Browser,
    };

    internal static MiniGamePlatformDescriptor Get(MiniGamePlatformKind platform) => platform switch
    {
        MiniGamePlatformKind.Douyin => Douyin,
        _ => WeChat,
    };

    internal static bool TryParse(string? token, out MiniGamePlatformDescriptor descriptor)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            descriptor = Browser;
            return false;
        }

        switch (token.Trim().ToLowerInvariant())
        {
            case "browser":
            case "web":
                descriptor = Browser;
                return true;
            case "wechat":
            case "wx":
            case "wechatgame":
                descriptor = WeChat;
                return true;
            case "douyin":
            case "tt":
            case "bytedance":
                descriptor = Douyin;
                return true;
            case "alipay":
            case "my":
            case "alipay-mini-game":
                descriptor = Alipay;
                return true;
            case "baidu":
            case "swan":
            case "baidu-mini-game":
                descriptor = Baidu;
                return true;
            case "taobao":
            case "tb":
            case "taobao-mini-game":
                descriptor = Taobao;
                return true;
            case "kuaishou":
            case "ks":
            case "kuaishou-mini-game":
                descriptor = Kuaishou;
                return true;
            case "qq":
            case "qq-mini-game":
                descriptor = QQ;
                return true;
            case "wechat-miniprogram":
            case "wechatprogram":
            case "wxmp":
            case "miniprogram":
                descriptor = WeChatMiniProgram;
                return true;
            case "xiaomi":
            case "mi":
            case "xiaomi-quick-game":
            case "xiaomi-quickgame":
                descriptor = XiaomiQuickGame;
                return true;
            case "oppo":
            case "oppo-quick-game":
            case "oppo-quickgame":
                descriptor = OppoQuickGame;
                return true;
            case "vivo":
            case "vivo-quick-game":
            case "vivo-quickgame":
                descriptor = VivoQuickGame;
                return true;
            case "huawei":
            case "hw":
            case "huawei-quick-game":
            case "huawei-quickgame":
                descriptor = HuaweiQuickGame;
                return true;
            case "honor":
            case "honor-quick-game":
            case "honor-quickgame":
                descriptor = HonorQuickGame;
                return true;
            default:
                descriptor = Browser;
                return false;
        }
    }
}
