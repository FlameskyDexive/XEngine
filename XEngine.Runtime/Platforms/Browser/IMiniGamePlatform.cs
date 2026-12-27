// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Async;
using XEngine.Runtime.AssetBundles;

namespace XEngine.Runtime.Platforms.Browser;

/// <summary>Runtime container identity for Web and MiniGame builds.</summary>
public enum MiniGamePlatformKind
{
    None = 0,
    Browser = 1,
    WeChat = 2,
    Douyin = 3,
    Alipay = 4,
    Baidu = 5,
    Taobao = 6,
    Kuaishou = 7,
    QQ = 8,
    WeChatMiniProgram = 9,
}

/// <summary>
/// Unified cross-container mini-game service for game scripts (WeChat, Douyin, and Browser fallback).
/// Exposes safe-area insets, memory-warning hooks with automatic unused-asset reclamation, haptics,
/// keep-screen-on, container update checks, and cached CDN cleanup without leaking <c>wx.*</c>/<c>tt.*</c>
/// specifics into gameplay code.
/// </summary>
public interface IMiniGamePlatform
{
    MiniGamePlatformKind PlatformKind { get; }
    WindowSafeAreaInsets SafeArea { get; }
    int MemoryWarningCount { get; }

    event Action<int>? OnMemoryWarning;

    bool VibrateShort(string intensity = "medium");
    bool VibrateLong();
    bool SetKeepScreenOn(bool enabled);
    bool CheckForUpdate();
    XTask<bool> ClearAssetCacheAsync();
    void TriggerMemoryCleanup(int level = 10);
}

/// <summary>Process-wide entry point for <see cref="IMiniGamePlatform"/>.</summary>
public static class MiniGamePlatform
{
    private static IMiniGamePlatform s_current = MiniGamePlatformService.Shared;

    public static IMiniGamePlatform Current => s_current;

    public static bool IsMiniGame =>
        s_current.PlatformKind is not (MiniGamePlatformKind.None or MiniGamePlatformKind.Browser);

    public static IDisposable ConfigureForTests(IMiniGamePlatform platform)
    {
        ArgumentNullException.ThrowIfNull(platform);
        IMiniGamePlatform previous = s_current;
        s_current = platform;
        return new Scope(previous);
    }

    private sealed class Scope(IMiniGamePlatform previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            s_current = previous;
        }
    }
}

/// <summary>Default <see cref="IMiniGamePlatform"/> backed by <see cref="MiniGameHostBridge"/>.</summary>
public sealed class MiniGamePlatformService : IMiniGamePlatform
{
    private MiniGamePlatformKind _platformKind;
    private int _memoryWarningCount;
    private bool _subscribed;

    public static MiniGamePlatformService Shared { get; } = new();

    public MiniGamePlatformService()
    {
        _platformKind = DetectCompileTimeKind();
        EnsureBridgeSubscription();
    }

    public MiniGamePlatformKind PlatformKind => _platformKind;

    public WindowSafeAreaInsets SafeArea => Window.SafeAreaInsets;

    public int MemoryWarningCount => _memoryWarningCount;

    public event Action<int>? OnMemoryWarning;

    public void ConfigurePlatformKind(MiniGamePlatformKind kind)
    {
        _platformKind = kind;
        EnsureBridgeSubscription();
    }

    public bool VibrateShort(string intensity = "medium")
    {
        string level = intensity is "heavy" or "medium" or "light" ? intensity : "medium";
        return MiniGameHostBridge.DispatchCommand("vibrate.short", level);
    }

    public bool VibrateLong() => MiniGameHostBridge.DispatchCommand("vibrate.long", string.Empty);

    public bool SetKeepScreenOn(bool enabled) =>
        MiniGameHostBridge.DispatchCommand("keepScreenOn", enabled ? "1" : "0");

    public bool CheckForUpdate() => MiniGameHostBridge.DispatchCommand("app.checkUpdate", string.Empty);

    public XTask<bool> ClearAssetCacheAsync()
    {
        bool ok = MiniGameHostBridge.DispatchCommand("cache.clear", string.Empty);
        return XTask.FromResult(ok);
    }

    public void TriggerMemoryCleanup(int level = 10)
    {
        _memoryWarningCount++;
        try
        {
            XAssets.UnloadAllUnusedAssets();
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[MiniGamePlatform] UnloadAllUnusedAssets failed during memory warning: " + ex.Message);
        }

        try
        {
            OnMemoryWarning?.Invoke(level);
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[MiniGamePlatform] OnMemoryWarning listener failed: " + ex.Message);
        }
    }

    internal void ResetForTests()
    {
        MiniGameHostBridge.MemoryWarning -= OnBridgeMemoryWarning;
        _platformKind = DetectCompileTimeKind();
        _memoryWarningCount = 0;
        OnMemoryWarning = null;
        _subscribed = false;
        EnsureBridgeSubscription();
    }

    private void EnsureBridgeSubscription()
    {
        if (_subscribed)
            return;
        MiniGameHostBridge.MemoryWarning += OnBridgeMemoryWarning;
        _subscribed = true;
    }

    private void OnBridgeMemoryWarning(int level) => TriggerMemoryCleanup(level);

    private static MiniGamePlatformKind DetectCompileTimeKind()
    {
#if XENGINE_WECHAT
        return MiniGamePlatformKind.WeChat;
#elif XENGINE_DOUYIN
        return MiniGamePlatformKind.Douyin;
#elif XENGINE_ALIPAY
        return MiniGamePlatformKind.Alipay;
#elif XENGINE_BAIDU
        return MiniGamePlatformKind.Baidu;
#elif XENGINE_TAOBAO
        return MiniGamePlatformKind.Taobao;
#elif XENGINE_KUAISHOU
        return MiniGamePlatformKind.Kuaishou;
#elif XENGINE_QQ
        return MiniGamePlatformKind.QQ;
#elif XENGINE_WECHAT_MINIPROGRAM
        return MiniGamePlatformKind.WeChatMiniProgram;
#elif XENGINE_WEB
        return MiniGamePlatformKind.Browser;
#else
        return MiniGamePlatformKind.None;
#endif
    }
}
