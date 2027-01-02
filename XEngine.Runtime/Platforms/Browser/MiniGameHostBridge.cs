// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;

using XEngine.Async;

namespace XEngine.Runtime.Platforms.Browser;

/// <summary>Result of an asynchronous mini-game host download (CDN / subpackage / wx.downloadFile / tt.downloadFile).</summary>
public readonly record struct MiniGameDownloadResult(bool Success, int StatusCode, byte[]? Data);

/// <summary>
/// Native C &lt;-&gt; C# host bridge for WeChat and Douyin mini-games.
/// Uses <c>xengine_minigame_host.c</c> + <see cref="UnmanagedCallersOnlyAttribute"/> callbacks on
/// <c>XENGINE_WEB</c> so frame ticks, touch events, lifecycle, memory warnings, sync package reads,
/// and async CDN downloads never depend on JSExport / <c>getAssemblyExports</c>.
/// </summary>
public static unsafe class MiniGameHostBridge
{
    private static int s_nextRequestId;
    private static readonly ConcurrentDictionary<int, AutoResetXTaskCompletionSource<MiniGameDownloadResult>> s_pendingDownloads = new();

    private static Action<float>? s_onTick;
    private static Action<int, int>? s_onResize;
    private static Action<bool>? s_onVisibility;
    private static Action<int, int, int, int, int, int>? s_onSafeArea;
    private static Action<string, bool>? s_onImeInput;

    // Test / desktop host override delegates.
    private static Func<string, string, bool>? s_commandHandlerOverride;
    private static Func<string, byte[]?>? s_packageReadOverride;
    private static Func<int, string, string, bool>? s_downloadStarterOverride;
    private static Func<string, Dictionary<string, string>?>? s_readAllStorageOverride;
    private static Func<string, CancellationToken, XTask<bool>>? s_subpackageLoaderOverride;

    /// <summary>Raised when the mini-game container fires <c>onMemoryWarning</c>.</summary>
    public static event Action<int>? MemoryWarning;

    /// <summary>Raised when the mini-game soft keyboard emits input or confirmation.</summary>
    public static event Action<string, bool>? ImeInputReceived;

    /// <summary>True once native or managed host callbacks have been bound.</summary>
    public static bool IsBound { get; private set; }

    /// <summary>Number of memory warning notifications received in this session.</summary>
    public static int MemoryWarningCount { get; private set; }

    public static void BindCallbacks(
        Action<float> onTick,
        Action<int, int> onResize,
        Action<bool> onVisibility,
        Action<int, int, int, int, int, int>? onSafeArea = null,
        Action<string, bool>? onImeInput = null)
    {
        s_onTick = onTick ?? throw new ArgumentNullException(nameof(onTick));
        s_onResize = onResize ?? throw new ArgumentNullException(nameof(onResize));
        s_onVisibility = onVisibility ?? throw new ArgumentNullException(nameof(onVisibility));
        s_onSafeArea = onSafeArea;
        s_onImeInput = onImeInput;

#if XENGINE_WEB
        Native.RegisterCallbacks(
            (nint)(delegate* unmanaged<double, void>)&OnNativeTick,
            (nint)(delegate* unmanaged<int, int, float, float, float, float, int, float, int, void>)&OnNativePointer,
            (nint)(delegate* unmanaged<float, float, float, float, float, void>)&OnNativeWheel,
            (nint)(delegate* unmanaged<int, int, void>)&OnNativeResize,
            (nint)(delegate* unmanaged<int, void>)&OnNativeVisibility,
            (nint)(delegate* unmanaged<int, void>)&OnNativeMemoryWarning,
            (nint)(delegate* unmanaged<int, int, int, int, int, int, void>)&OnNativeSafeArea,
            (nint)(delegate* unmanaged<int, int, byte*, int, void>)&OnNativeDownloadComplete,
            (nint)(delegate* unmanaged<byte*, int, int, void>)&OnNativeImeInput);
#endif
        IsBound = true;
    }

    /// <summary>Dispatches an outbound host command (audio, storage, vibrate, keyboard, etc.) to JS.</summary>
    public static bool DispatchCommand(string kind, string payload = "")
    {
        if (string.IsNullOrWhiteSpace(kind))
            return false;
        if (s_commandHandlerOverride != null)
            return s_commandHandlerOverride(kind, payload ?? string.Empty);

#if XENGINE_WEB
        byte[] kindBytes = Encoding.UTF8.GetBytes(kind + '\0');
        byte[] payloadBytes = Encoding.UTF8.GetBytes((payload ?? string.Empty) + '\0');
        fixed (byte* kPtr = kindBytes)
        fixed (byte* pPtr = payloadBytes)
            return Native.DispatchCommand(kPtr, pPtr) != 0;
#else
        return false;
#endif
    }

    /// <summary>Reads a package-relative file synchronously from the mini-game code/subpackage filesystem.</summary>
    public static bool TryReadPackageFile(string relativePath, out byte[]? data)
    {
        data = null;
        if (string.IsNullOrWhiteSpace(relativePath))
            return false;
        string normalized = relativePath.Replace('\\', '/').TrimStart('/');
        if (normalized.Contains("://", StringComparison.Ordinal))
            return false;

        if (s_packageReadOverride != null)
        {
            data = s_packageReadOverride(normalized);
            return data != null;
        }

#if XENGINE_WEB
        byte[] pathBytes = Encoding.UTF8.GetBytes(normalized + '\0');
        int length = -1;
        nint ptr;
        fixed (byte* pathPtr = pathBytes)
            ptr = Native.ReadPackageFile(pathPtr, &length);

        if (length < 0)
            return false;
        if (length == 0)
        {
            if (ptr != nint.Zero)
                Native.Free(ptr);
            data = Array.Empty<byte>();
            return true;
        }
        if (ptr == nint.Zero)
            return false;

        try
        {
            var managed = new byte[length];
            Marshal.Copy(ptr, managed, 0, length);
            data = managed;
            return true;
        }
        finally
        {
            Native.Free(ptr);
        }
#else
        return false;
#endif
    }

    /// <summary>Reads all persisted string key/value entries matching <paramref name="prefix"/> from mini-game local storage.</summary>
    public static bool TryReadAllStorage(string prefix, out Dictionary<string, string>? entries)
    {
        entries = null;
        string safePrefix = prefix ?? string.Empty;

        if (s_readAllStorageOverride != null)
        {
            entries = s_readAllStorageOverride(safePrefix);
            return entries != null;
        }

#if XENGINE_WEB
        byte[] prefixBytes = Encoding.UTF8.GetBytes(safePrefix + '\0');
        int length = -1;
        nint ptr;
        fixed (byte* pPtr = prefixBytes)
            ptr = Native.ReadStorageAll(pPtr, &length);

        if (length < 0)
            return false;
        if (length == 0)
        {
            if (ptr != nint.Zero)
                Native.Free(ptr);
            entries = new Dictionary<string, string>(StringComparer.Ordinal);
            return true;
        }
        if (ptr == nint.Zero)
            return false;

        try
        {
            var managed = new byte[length];
            Marshal.Copy(ptr, managed, 0, length);
            using JsonDocument doc = JsonDocument.Parse(managed);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return false;
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.String)
                    result[prop.Name] = prop.Value.GetString() ?? string.Empty;
            }
            entries = result;
            return true;
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[MiniGame] Failed to parse local storage snapshot: " + ex.Message);
            return false;
        }
        finally
        {
            Native.Free(ptr);
        }
#else
        return false;
#endif
    }

    /// <summary>Starts an asynchronous host download (wx.downloadFile / tt.downloadFile with USER_DATA_PATH cache).</summary>
    public static XTask<MiniGameDownloadResult> DownloadAsync(string url, string cacheKey = "")
    {
        if (string.IsNullOrWhiteSpace(url))
            return XTask.FromResult(new MiniGameDownloadResult(false, 0, null));

        int requestId = Interlocked.Increment(ref s_nextRequestId);
        AutoResetXTaskCompletionSource<MiniGameDownloadResult> tcs = AutoResetXTaskCompletionSource<MiniGameDownloadResult>.Create();
        s_pendingDownloads[requestId] = tcs;

        bool started;
        if (s_downloadStarterOverride != null)
        {
            started = s_downloadStarterOverride(requestId, url, cacheKey ?? string.Empty);
        }
        else
        {
#if XENGINE_WEB
            byte[] urlBytes = Encoding.UTF8.GetBytes(url + '\0');
            byte[] keyBytes = Encoding.UTF8.GetBytes((cacheKey ?? string.Empty) + '\0');
            fixed (byte* uPtr = urlBytes)
            fixed (byte* kPtr = keyBytes)
                started = Native.StartDownload(requestId, uPtr, kPtr) != 0;
#else
            started = false;
#endif
        }

        if (!started && s_pendingDownloads.TryRemove(requestId, out var pending))
        {
            pending.TrySetResult(new MiniGameDownloadResult(false, 0, null));
        }

        return tcs.Task;
    }

    /// <summary>
    /// Loads a named mini-game subpackage on demand (e.g. <c>sub-a</c> or deferred code subpackage
    /// <c>dotnet-lazy</c>) through the native host bridge.
    /// </summary>
    public static XTask<bool> LoadSubpackageAsync(
        string subpackageName,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(subpackageName))
            return XTask.FromResult(false);
        string trimmed = subpackageName.Trim().Trim('/');
        if (trimmed.Length == 0)
            return XTask.FromResult(false);

        if (s_subpackageLoaderOverride != null)
            return s_subpackageLoaderOverride(trimmed, cancellationToken);

        return MiniGameHostBridgeAsync.AwaitDownloadSuccessAsync(DownloadAsync("subpackage://" + trimmed, string.Empty));
    }

    // ─────────────────────── Managed entry points (invoked by native or tests) ───────────────────────

    internal static void HandleTick(double dtMs)
    {
        float dt = dtMs > 0.0 ? (float)Math.Clamp(dtMs / 1000.0, 0.0, 0.25) : 1f / 60f;
        s_onTick?.Invoke(dt);
    }

    internal static void HandlePointer(
        int kind,
        int pointerId,
        float cssX,
        float cssY,
        float cssW,
        float cssH,
        int buttons,
        float pressure,
        bool isTouch)
    {
        BrowserInputRuntime.NoteUserGesture();
        BrowserInputRuntime.Handler.HandlePointer(kind, pointerId, cssX, cssY, cssW, cssH, buttons, pressure, isTouch);
    }

    internal static void HandleWheel(float cssX, float cssY, float cssW, float cssH, float deltaY) =>
        BrowserInputRuntime.Handler.HandleWheel(cssX, cssY, cssW, cssH, deltaY);

    internal static void HandleResize(int width, int height) =>
        s_onResize?.Invoke(width, height);

    internal static void HandleVisibility(bool visible) =>
        s_onVisibility?.Invoke(visible);

    internal static void HandleSafeArea(int left, int top, int right, int bottom, int viewW, int viewH) =>
        s_onSafeArea?.Invoke(left, top, right, bottom, viewW, viewH);

    internal static void HandleMemoryWarning(int level)
    {
        MemoryWarningCount++;
        try
        {
            MemoryWarning?.Invoke(level);
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[MiniGame] MemoryWarning listener failed: " + ex.Message);
        }

        try
        {
            Application.NotifyLowMemory();
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[MiniGame] NotifyLowMemory failed: " + ex.Message);
        }

        // Proactively reclaim managed heap under iOS mini-game OOM pressure without full stop-the-world compaction.
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false);
    }

    internal static void HandleDownloadComplete(int requestId, int statusCode, byte[]? data)
    {
        if (!s_pendingDownloads.TryRemove(requestId, out var tcs))
            return;
        bool ok = statusCode is >= 200 and < 300 && data != null;
        tcs.TrySetResult(new MiniGameDownloadResult(ok, statusCode, data));
    }

    internal static void HandleImeInput(string text, bool confirmed)
    {
        s_onImeInput?.Invoke(text, confirmed);
        ImeInputReceived?.Invoke(text, confirmed);
    }

    internal static void ConfigureTestHooks(
        Func<string, string, bool>? commandHandler = null,
        Func<string, byte[]?>? packageRead = null,
        Func<int, string, string, bool>? downloadStarter = null,
        Func<string, Dictionary<string, string>?>? readAllStorage = null,
        Func<string, CancellationToken, XTask<bool>>? subpackageLoader = null)
    {
        s_commandHandlerOverride = commandHandler;
        s_packageReadOverride = packageRead;
        s_downloadStarterOverride = downloadStarter;
        s_readAllStorageOverride = readAllStorage;
        s_subpackageLoaderOverride = subpackageLoader;
    }

    internal static void ResetForTests()
    {
        s_onTick = null;
        s_onResize = null;
        s_onVisibility = null;
        s_onSafeArea = null;
        s_onImeInput = null;
        s_commandHandlerOverride = null;
        s_packageReadOverride = null;
        s_downloadStarterOverride = null;
        s_readAllStorageOverride = null;
        s_subpackageLoaderOverride = null;
        MemoryWarning = null;
        ImeInputReceived = null;
        MemoryWarningCount = 0;
        IsBound = false;
        s_pendingDownloads.Clear();
    }

#if XENGINE_WEB
    [UnmanagedCallersOnly]
    private static void OnNativeTick(double dtMs)
    {
        try { HandleTick(dtMs); }
        catch (Exception ex) { Debug.LogError("[MiniGame] Tick error: " + ex); }
    }

    [UnmanagedCallersOnly]
    private static void OnNativePointer(int kind, int pointerId, float cssX, float cssY, float cssW, float cssH, int buttons, float pressure, int isTouch)
    {
        try { HandlePointer(kind, pointerId, cssX, cssY, cssW, cssH, buttons, pressure, isTouch != 0); }
        catch (Exception ex) { Debug.LogError("[MiniGame] Pointer error: " + ex); }
    }

    [UnmanagedCallersOnly]
    private static void OnNativeWheel(float cssX, float cssY, float cssW, float cssH, float deltaY)
    {
        try { HandleWheel(cssX, cssY, cssW, cssH, deltaY); }
        catch (Exception ex) { Debug.LogError("[MiniGame] Wheel error: " + ex); }
    }

    [UnmanagedCallersOnly]
    private static void OnNativeResize(int width, int height)
    {
        try { HandleResize(width, height); }
        catch (Exception ex) { Debug.LogError("[MiniGame] Resize error: " + ex); }
    }

    [UnmanagedCallersOnly]
    private static void OnNativeVisibility(int visible)
    {
        try { HandleVisibility(visible != 0); }
        catch (Exception ex) { Debug.LogError("[MiniGame] Visibility error: " + ex); }
    }

    [UnmanagedCallersOnly]
    private static void OnNativeMemoryWarning(int level)
    {
        try { HandleMemoryWarning(level); }
        catch (Exception ex) { Debug.LogError("[MiniGame] MemoryWarning error: " + ex); }
    }

    [UnmanagedCallersOnly]
    private static void OnNativeSafeArea(int left, int top, int right, int bottom, int viewW, int viewH)
    {
        try { HandleSafeArea(left, top, right, bottom, viewW, viewH); }
        catch (Exception ex) { Debug.LogError("[MiniGame] SafeArea error: " + ex); }
    }

    [UnmanagedCallersOnly]
    private static void OnNativeDownloadComplete(int requestId, int statusCode, byte* data, int length)
    {
        try
        {
            byte[]? copy = null;
            if (data != null && length > 0)
            {
                copy = new byte[length];
                Marshal.Copy((nint)data, copy, 0, length);
            }
            else if (statusCode is >= 200 and < 300 && length == 0)
            {
                copy = Array.Empty<byte>();
            }
            HandleDownloadComplete(requestId, statusCode, copy);
        }
        catch (Exception ex)
        {
            Debug.LogError("[MiniGame] DownloadComplete error: " + ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnNativeImeInput(byte* utf8, int length, int confirmed)
    {
        try
        {
            string text = (utf8 != null && length > 0)
                ? Encoding.UTF8.GetString(utf8, length)
                : string.Empty;
            HandleImeInput(text, confirmed != 0);
        }
        catch (Exception ex)
        {
            Debug.LogError("[MiniGame] ImeInput error: " + ex);
        }
    }

    private static class Native
    {
        private const string Lib = "xengine_minigame_host";

        [DllImport(Lib, EntryPoint = "xengine_host_register_callbacks")]
        public static extern void RegisterCallbacks(
            nint onTick,
            nint onPointer,
            nint onWheel,
            nint onResize,
            nint onVisibility,
            nint onMemoryWarning,
            nint onSafeArea,
            nint onDownloadComplete,
            nint onImeInput);

        [DllImport(Lib, EntryPoint = "xengine_host_dispatch_command")]
        public static extern int DispatchCommand(byte* kindUtf8, byte* payloadUtf8);

        [DllImport(Lib, EntryPoint = "xengine_host_read_package_file")]
        public static extern nint ReadPackageFile(byte* relPathUtf8, int* outLength);

        [DllImport(Lib, EntryPoint = "xengine_host_read_storage_all")]
        public static extern nint ReadStorageAll(byte* prefixUtf8, int* outLength);

        [DllImport(Lib, EntryPoint = "xengine_host_start_download")]
        public static extern int StartDownload(int requestId, byte* urlUtf8, byte* cacheKeyUtf8);

        [DllImport(Lib, EntryPoint = "xengine_host_free")]
        public static extern void Free(nint ptr);
    }
#endif
}

internal static class MiniGameHostBridgeAsync
{
    internal static async XTask<bool> AwaitDownloadSuccessAsync(XTask<MiniGameDownloadResult> task)
    {
        MiniGameDownloadResult result = await task;
        return result.Success;
    }
}
