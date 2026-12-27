// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Threading;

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
    XiaomiQuickGame = 10,
    OppoQuickGame = 11,
    VivoQuickGame = 12,
    HuaweiQuickGame = 13,
    HonorQuickGame = 14,
}

/// <summary>Snapshot of the mini-game local <c>USER_DATA_PATH</c> LRU asset cache.</summary>
public readonly record struct MiniGameCacheStats(long TotalBytes, long MaxBytes, int EntryCount);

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
    XTask<bool> TrimAssetCacheAsync(long targetFreeBytes = 0);
    MiniGameCacheStats GetCacheStats();
    XTask<bool> LoadSubpackageAsync(string subpackageName, CancellationToken cancellationToken = default);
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

    public XTask<bool> TrimAssetCacheAsync(long targetFreeBytes = 0)
    {
        string payload = targetFreeBytes > 0
            ? targetFreeBytes.ToString(CultureInfo.InvariantCulture)
            : string.Empty;
        bool ok = MiniGameHostBridge.DispatchCommand("cache.lru", payload);
        return XTask.FromResult(ok);
    }

    public MiniGameCacheStats GetCacheStats()
    {
        if (!MiniGameHostBridge.TryReadPackageFile("__xengine_cache_stats__", out byte[]? raw) ||
            raw == null ||
            raw.Length == 0)
        {
            return default;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(Encoding.UTF8.GetString(raw));
            JsonElement root = doc.RootElement;
            long total = root.TryGetProperty("totalBytes", out JsonElement tEl) && tEl.TryGetInt64(out long t) ? t : 0;
            long max = root.TryGetProperty("maxCacheBytes", out JsonElement mEl) && mEl.TryGetInt64(out long m) ? m : 0;
            int count = root.TryGetProperty("entryCount", out JsonElement cEl) && cEl.TryGetInt32(out int c) ? c : 0;
            return new MiniGameCacheStats(total, max, count);
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[MiniGamePlatform] Failed to parse cache stats: " + ex.Message);
            return default;
        }
    }

    public XTask<bool> LoadSubpackageAsync(string subpackageName, CancellationToken cancellationToken = default) =>
        MiniGameHostBridge.LoadSubpackageAsync(subpackageName, cancellationToken);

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
            MiniGameHostBridge.DispatchCommand("memory.trim", level.ToString(CultureInfo.InvariantCulture));
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[MiniGamePlatform] memory.trim dispatch failed: " + ex.Message);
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
#elif XENGINE_XIAOMI_QUICKGAME
        return MiniGamePlatformKind.XiaomiQuickGame;
#elif XENGINE_OPPO_QUICKGAME
        return MiniGamePlatformKind.OppoQuickGame;
#elif XENGINE_VIVO_QUICKGAME
        return MiniGamePlatformKind.VivoQuickGame;
#elif XENGINE_HUAWEI_QUICKGAME
        return MiniGamePlatformKind.HuaweiQuickGame;
#elif XENGINE_HONOR_QUICKGAME
        return MiniGamePlatformKind.HonorQuickGame;
#elif XENGINE_WEB
        return MiniGamePlatformKind.Browser;
#else
        return MiniGamePlatformKind.None;
#endif
    }
}
