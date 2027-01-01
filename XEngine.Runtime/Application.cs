// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;

using XEngine.Runtime.Platforms.iOS;

namespace XEngine.Runtime;

/// <summary>Platform of the process currently running XEngine.</summary>
public enum ApplicationRuntimePlatform
{
    Unknown = 0,
    Windows,
    Linux,
    MacOS,
    Android,
    iOS,
    HarmonyOS,
    Browser,
}

/// <summary>
/// Provides global application state flags and standard engine path roots.
///
/// The path members follow these conventions:
/// <list type="bullet">
/// <item><see cref="DataPath"/> - the directory of the running executable (standalone) or project
/// root (editor).</item>
/// <item><see cref="StreamingAssetsPath"/> - read-only assets shipped inside the app package. On
/// desktop this is <c>{DataPath}/Content</c>; on Android it maps to the APK's <c>assets/</c> VFS.</item>
    /// <item><see cref="PersistentDataPath"/> - a writable directory that survives app updates. Per-OS
    /// convention (Windows %LOCALAPPDATA%, macOS ~/Library/Application Support, iOS Documents,
    /// Linux ~/.local/share).</item>
/// <item><see cref="TemporaryCachePath"/> - a writable scratch directory the OS may evict. Used for
/// transient bundle downloads.</item>
/// </list>
/// </summary>
public static class Application
{
    private static ApplicationRuntimePlatform? _runtimePlatformOverride;

    /// <summary>
    /// Platform of the current runtime process. This deliberately reports the host platform, not
    /// the editor's selected build target; use it for runtime branching in player code.
    /// </summary>
    public static ApplicationRuntimePlatform RuntimePlatform =>
        _runtimePlatformOverride ?? DetectRuntimePlatform();

    /// <summary>Called by platform player hosts when their runtime cannot be identified by .NET.</summary>
    public static void ConfigureRuntimePlatform(ApplicationRuntimePlatform platform)
    {
        if (platform == ApplicationRuntimePlatform.Unknown)
            throw new ArgumentOutOfRangeException(nameof(platform));
        _runtimePlatformOverride = platform;
    }

    /// <summary>
    /// True when the game is actively running (play mode in editor, or standalone player).
    /// </summary>
    public static bool IsPlaying { get; set; }

    /// <summary>
    /// True only in a generated standalone player process. Unlike <see cref="IsPlaying"/> (also
    /// set by Game.Run in the editor launcher) this never flips inside editor tooling, so
    /// backend code can select player-only behavior (e.g. the Vulkan positive-viewport-height
    /// convention on Intel Arc / Maleoon) without touching the editor's presentation paths.
    /// </summary>
    public static bool IsPlayerBuild { get; set; }

    /// <summary>
    /// True when running inside the editor (false in standalone builds).
    /// </summary>
    public static bool IsEditor { get; set; }

    private static int _targetFrameRate;

    /// <summary>Raised when <see cref="TargetFrameRate"/> changes so platform hosts can update
    /// display-link or surface frame-rate hints immediately.</summary>
    internal static event Action<int>? TargetFrameRateChanged;

    /// <summary>
    /// Target player frame rate across desktop and mobile hosts (Android, HarmonyOS, iOS).
    /// Zero or negative (including <c>-1</c>) means platform default / unlimited.
    /// Ignored by the editor, including Play mode.
    /// </summary>
    public static int TargetFrameRate
    {
        get => _targetFrameRate;
        set
        {
            if (_targetFrameRate == value)
                return;
            _targetFrameRate = value;
            TargetFrameRateChanged?.Invoke(value);
        }
    }

    /// <summary>
    /// True when running without a window. The editor can create an offscreen device on demand.
    /// Use Graphics.IsHeadless to check whether GPU work is available.
    /// </summary>
    public static bool IsHeadless { get; set; }

    /// <summary>
    /// True when play mode is paused via the editor Pause toggle. Update/FixedUpdate/LateUpdate stop,
    /// but rendering continues. Distinct from <see cref="IsBackgroundPaused"/> (OS suspend/background).
    /// </summary>
    public static bool IsPaused { get; set; }

    /// <summary>
    /// True when the application is paused by the OS (minimized/backgrounded) or lost focus while
    /// <see cref="RunInBackground"/> is false. Changes dispatch <see cref="PauseChanged"/> and
    /// <see cref="MonoBehaviour.OnApplicationPause"/>.
    /// </summary>
    public static bool IsBackgroundPaused { get; private set; }

    /// <summary>
    /// True when the application window currently holds OS foreground focus.
    /// Changes dispatch <see cref="FocusChanged"/> and <see cref="MonoBehaviour.OnApplicationFocus"/>.
    /// </summary>
    public static bool IsFocused { get; private set; } = true;

    /// <summary>
    /// Whether the player keeps running gameplay when unfocused on desktop platforms.
    /// When false, losing focus pauses simulation and dispatches <see cref="MonoBehaviour.OnApplicationPause"/>.
    /// </summary>
    public static bool RunInBackground { get; set; } = true;

    /// <summary>Latest coarse memory usage level reported by the platform or memory monitor.</summary>
    public static ApplicationMemoryUsage MemoryUsage { get; private set; } = ApplicationMemoryUsage.Unknown;

    /// <summary>Exit code passed to <see cref="Quit(int)"/>.</summary>
    public static int ExitCode { get; private set; }

    /// <summary>
    /// When true, one frame of gameplay executes then IsPaused reasserts.
    /// Set by the editor Step button, consumed by the game loop.
    /// </summary>
    internal static bool StepRequested { get; set; }

    /// <summary>Whether gameplay should execute this frame (playing, not background-paused, and not editor-paused or stepping).</summary>
    public static bool ShouldRunGameplay => IsPlaying && !IsBackgroundPaused && (!IsPaused || StepRequested);

    /// <summary>
    /// True while gameplay code (Update/FixedUpdate) is executing.
    /// Used by the editor's input filtering to distinguish gameplay input from editor input.
    /// </summary>
    public static bool IsGameplayExecuting { get; set; }

    // ================================================================
    //  Application Lifecycle & Memory Events
    // ================================================================

    /// <summary>Raised when the application gains or loses foreground focus.</summary>
    public static event Action<bool>? FocusChanged;

    /// <summary>Raised when the application enters or leaves OS/background pause.</summary>
    public static event Action<bool>? PauseChanged;

    /// <summary>Raised when the OS reports critically low memory.</summary>
    public static event Action? LowMemory;

    /// <summary>Raised when coarse application memory usage transitions between tiers.</summary>
    public static event Action<ApplicationMemoryUsageChange>? MemoryUsageChanged;

    /// <summary>
    /// Raised before the application quits (or exits Play Mode in the editor). Subscribers return
    /// <c>false</c> to veto the quit request. All subscribers are invoked.
    /// </summary>
    public static event Func<bool>? WantsToQuit;

    /// <summary>Raised when the application is committing to quit, immediately before <see cref="MonoBehaviour.OnApplicationQuit"/> and scene unload.</summary>
    public static event Action? Quitting;

    private static bool s_quittingDispatched;
    private static bool s_windowMinimized;
    internal static Action<int>? QuitHandler;

    [OnAssemblyUnload]
    internal static void ClearLifecycleEvents()
    {
        FocusChanged = null;
        PauseChanged = null;
        LowMemory = null;
        MemoryUsageChanged = null;
        WantsToQuit = null;
        Quitting = null;
        s_quittingDispatched = false;
    }

    /// <summary>
    /// Resets per-play-session lifecycle flags (used when entering/exiting Editor Play Mode or between unit tests).
    /// </summary>
    internal static void ResetPlaySessionLifecycleState(bool resetFocusAndMemory = false)
    {
        s_quittingDispatched = false;
        IsBackgroundPaused = false;
        s_windowMinimized = false;
        ExitCode = 0;
        if (resetFocusAndMemory)
        {
            IsFocused = true;
            MemoryUsage = ApplicationMemoryUsage.Unknown;
        }
    }

    /// <summary>
    /// Requests that the running player quit (or exits Play Mode inside the editor).
    /// Consults <see cref="WantsToQuit"/> first; if any subscriber returns <c>false</c>, the request is canceled.
    /// </summary>
    public static void Quit(int exitCode = 0)
    {
        if (!TryRequestQuit())
            return;

        ExitCode = exitCode;
        if (QuitHandler is { } handler)
        {
            handler(exitCode);
            return;
        }

        if (IsHeadless && Game.HeadlessExitRequested is { } requestExit)
        {
            requestExit();
            return;
        }

        PlayerPrefs.SaveSilently();
        Window.Stop();
        Debug.Log("Is terminating...");
    }

    /// <summary>
    /// Evaluates <see cref="WantsToQuit"/> subscribers. Returns <c>true</c> if quitting may proceed,
    /// or <c>false</c> if any subscriber vetoed the request.
    /// </summary>
    public static bool TryRequestQuit()
    {
        Func<bool>? handlers = WantsToQuit;
        if (handlers == null)
            return true;

        bool allowed = true;
        Delegate[] list = handlers.GetInvocationList();
        for (int i = 0; i < list.Length; i++)
        {
            try
            {
                if (!((Func<bool>)list[i])())
                    allowed = false;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[Application] WantsToQuit handler threw: {ex.Message}\n{ex.StackTrace}");
            }
        }
        return allowed;
    }

    /// <summary>
    /// Platform/editor hook notifying the runtime that OS foreground focus changed.
    /// Dispatches <see cref="FocusChanged"/> and <see cref="MonoBehaviour.OnApplicationFocus"/>,
    /// and updates background pause when <see cref="RunInBackground"/> is <c>false</c>.
    /// </summary>
    public static void NotifyFocusChanged(bool hasFocus)
    {
        if (IsFocused == hasFocus)
            return;

        IsFocused = hasFocus;
        InvokeSafe(FocusChanged, hasFocus, nameof(FocusChanged));
        Resources.Scene.DispatchApplicationFocus(hasFocus);

        if (IsPlaying && !IsHeadless && !RunInBackground)
        {
            if (!hasFocus)
                NotifyPauseChanged(true);
            else if (!s_windowMinimized)
                NotifyPauseChanged(false);
        }
    }

    /// <summary>
    /// Platform/editor hook notifying the runtime that the window minimized/restored state changed.
    /// </summary>
    internal static void NotifyWindowMinimizedChanged(bool minimized)
    {
        if (s_windowMinimized == minimized)
            return;

        s_windowMinimized = minimized;
        if (!IsPlaying || IsHeadless)
            return;

        if (minimized)
            NotifyPauseChanged(true);
        else if (RunInBackground || IsFocused)
            NotifyPauseChanged(false);
    }

    /// <summary>
    /// Platform/editor hook notifying the runtime that OS/background pause state changed.
    /// Dispatches <see cref="PauseChanged"/> and <see cref="MonoBehaviour.OnApplicationPause"/>.
    /// </summary>
    public static void NotifyPauseChanged(bool pauseStatus)
    {
        if (IsBackgroundPaused == pauseStatus)
            return;

        IsBackgroundPaused = pauseStatus;
        InvokeSafe(PauseChanged, pauseStatus, nameof(PauseChanged));
        Resources.Scene.DispatchApplicationPause(pauseStatus);
    }

    /// <summary>
    /// Platform/monitor hook notifying the runtime of an OS low-memory warning.
    /// Dispatches <see cref="LowMemory"/>, <see cref="MonoBehaviour.OnLowMemory"/>, and escalates
    /// <see cref="MemoryUsage"/> to <see cref="ApplicationMemoryUsage.Critical"/> if lower.
    /// </summary>
    public static void NotifyLowMemory()
    {
        if (MemoryUsage != ApplicationMemoryUsage.Critical)
            NotifyMemoryUsageChanged(ApplicationMemoryUsage.Critical);

        InvokeSafe(LowMemory, nameof(LowMemory));
        Resources.Scene.DispatchLowMemory();
    }

    /// <summary>
    /// Platform/monitor hook notifying the runtime that coarse memory usage changed tiers.
    /// Dispatches <see cref="MemoryUsageChanged"/>.
    /// </summary>
    public static void NotifyMemoryUsageChanged(ApplicationMemoryUsage usage)
    {
        if (MemoryUsage == usage)
            return;

        MemoryUsage = usage;
        var change = new ApplicationMemoryUsageChange(usage);
        Action<ApplicationMemoryUsageChange>? handlers = MemoryUsageChanged;
        if (handlers == null)
            return;

        Delegate[] list = handlers.GetInvocationList();
        for (int i = 0; i < list.Length; i++)
        {
            try { ((Action<ApplicationMemoryUsageChange>)list[i])(change); }
            catch (Exception ex) { Debug.LogError($"[Application] MemoryUsageChanged handler threw: {ex.Message}\n{ex.StackTrace}"); }
        }
    }

    /// <summary>
    /// Dispatches <see cref="Quitting"/> and <see cref="MonoBehaviour.OnApplicationQuit"/> once per
    /// active run/play session, immediately before scene unload.
    /// </summary>
    public static void NotifyQuitting()
    {
        if (s_quittingDispatched)
            return;
        s_quittingDispatched = true;

        InvokeSafe(Quitting, nameof(Quitting));
        Resources.Scene.DispatchApplicationQuit();
        Networking.NetworkLifecycle.OnApplicationQuitting();
    }

    private static void InvokeSafe(Action? handlers, string eventName)
    {
        if (handlers == null) return;
        Delegate[] list = handlers.GetInvocationList();
        for (int i = 0; i < list.Length; i++)
        {
            try { ((Action)list[i])(); }
            catch (Exception ex) { Debug.LogError($"[Application] {eventName} handler threw: {ex.Message}\n{ex.StackTrace}"); }
        }
    }

    private static void InvokeSafe(Action<bool>? handlers, bool value, string eventName)
    {
        if (handlers == null) return;
        Delegate[] list = handlers.GetInvocationList();
        for (int i = 0; i < list.Length; i++)
        {
            try { ((Action<bool>)list[i])(value); }
            catch (Exception ex) { Debug.LogError($"[Application] {eventName} handler threw: {ex.Message}\n{ex.StackTrace}"); }
        }
    }

    // ================================================================
    //  Paths
    // ================================================================

    private static string? _dataPath;
    private static string? _streamingAssetsPath;
    private static string? _persistentDataPathOverride;
    private static string? _temporaryCachePathOverride;
    private static string? _noBackupDataPathOverride;
    private static string? _noBackupDataPath;
    private static string? _productName;
    private static string? _companyName;

    /// <summary>
    /// Directory containing the running executable (standalone) or project root (editor).
    /// Used by PlayerAssetBackend to locate assets relative to the executable.
    /// </summary>
    public static string DataPath
    {
        get => _dataPath ??= System.AppContext.BaseDirectory;
        set => _dataPath = value;
    }

    /// <summary>
    /// The product (game) name, used to derive per-app subdirectory names under
    /// <see cref="PersistentDataPath"/>. Set at player startup from exported GeneralSettings; defaults
    /// to "XEngine" when unset.
    /// </summary>
    public static string ProductName
    {
        get => _productName ??= "XEngine";
        set { _productName = value; _persistentDataPath = null; _temporaryCachePath = null; _noBackupDataPath = null; }
    }

    /// <summary>
    /// The company/developer name, used alongside <see cref="ProductName"/> for the persistent-data
    /// subdirectory on platforms that nest company/product (e.g. macOS). Set at player startup.
    /// </summary>
    public static string CompanyName
    {
        get => _companyName ??= "XEngine";
        set { _companyName = value; _persistentDataPath = null; _temporaryCachePath = null; _noBackupDataPath = null; }
    }

    /// <summary>
    /// Read-only assets shipped inside the app package. On desktop this is <c>{DataPath}/Content</c>;
    /// the build pipeline copies loose files / paks / bundles here. On Android it conceptually maps
    /// to the APK's <c>assets/</c> VFS (the Android host translates this path).
    /// </summary>
    public static string StreamingAssetsPath => _streamingAssetsPath ?? Path.Combine(DataPath, "Content");

    private static string? _persistentDataPath;
    /// <summary>
    /// A writable directory that survives app updates and is backed up by the OS. Per-OS convention:
    /// <list type="bullet">
    /// <item>Windows: <c>%LOCALAPPDATA%\{CompanyName}\{ProductName}</c></item>
    /// <item>macOS: <c>~/Library/Application Support/{CompanyName}/{ProductName}</c></item>
    /// <item>iOS: the app <c>Documents</c> folder</item>
    /// <item>Linux: <c>~/.local/share/{CompanyName}/{ProductName}</c></item>
    /// </list>
    /// Used for downloaded bundle updates (SandboxBundleStore) and per-player save data.
    /// </summary>
    public static string PersistentDataPath
    {
        get
        {
            if (_persistentDataPathOverride != null) return _persistentDataPathOverride;
            if (_persistentDataPath != null) return _persistentDataPath;
            _persistentDataPath = ResolvePersistentDataPath();
            try { Directory.CreateDirectory(_persistentDataPath); } catch { }
            return _persistentDataPath;
        }
    }

    private static string? _temporaryCachePath;
    /// <summary>
    /// A writable scratch directory the OS may evict under disk pressure. Used for transient bundle
    /// downloads and unpacking. Per-OS: Windows %TEMP%\{CompanyName}\{ProductName}, macOS
    /// ~/Library/Caches/{CompanyName}/{ProductName}, iOS Library/Caches, Linux
    /// ~/.cache/{CompanyName}/{ProductName}.
    /// </summary>
    public static string TemporaryCachePath
    {
        get
        {
            if (_temporaryCachePathOverride != null) return _temporaryCachePathOverride;
            if (_temporaryCachePath != null) return _temporaryCachePath;
            _temporaryCachePath = ResolveTemporaryCachePath();
            try { Directory.CreateDirectory(_temporaryCachePath); } catch { }
            return _temporaryCachePath;
        }
    }

    /// <summary>Persistent app-internal data excluded from cloud backup.</summary>
    public static string NoBackupDataPath
    {
        get
        {
            if (_noBackupDataPathOverride != null) return _noBackupDataPathOverride;
            if (_noBackupDataPath != null) return _noBackupDataPath;
            _noBackupDataPath = Path.Combine(PersistentDataPath, "NoBackup");
            try { Directory.CreateDirectory(_noBackupDataPath); } catch { }
            return _noBackupDataPath;
        }
    }

    /// <summary>Configures package and sandbox paths supplied by a platform host.</summary>
    public static void ConfigurePlatformPaths(
        string dataPath,
        string streamingAssetsPath,
        string persistentDataPath,
        string temporaryCachePath,
        string noBackupDataPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(streamingAssetsPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(persistentDataPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(temporaryCachePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(noBackupDataPath);

        DataPath = Path.GetFullPath(dataPath);
        _streamingAssetsPath = streamingAssetsPath;
        _persistentDataPathOverride = Path.GetFullPath(persistentDataPath);
        _temporaryCachePathOverride = Path.GetFullPath(temporaryCachePath);
        _noBackupDataPathOverride = Path.GetFullPath(noBackupDataPath);
        Directory.CreateDirectory(_persistentDataPathOverride);
        Directory.CreateDirectory(_temporaryCachePathOverride);
        Directory.CreateDirectory(_noBackupDataPathOverride);
    }

    /// <summary>Clears host-supplied path overrides. Tests restore the process-wide Application paths.</summary>
    internal static void ResetPlatformPathOverrides()
    {
        _dataPath = null;
        _streamingAssetsPath = null;
        _persistentDataPathOverride = null;
        _temporaryCachePathOverride = null;
        _noBackupDataPathOverride = null;
        _persistentDataPath = null;
        _temporaryCachePath = null;
        _noBackupDataPath = null;
    }

    /// <summary>
    /// The console (stdout) encoding the engine initialized with. Tests / headless hosts use this to
    /// force UTF-8 for log capture.
    /// </summary>
    public static System.Text.Encoding ConsoleEncoding => Console.OutputEncoding;

    // ----------------------------------------------------------------
    //  Per-OS path resolution
    // ----------------------------------------------------------------

    private static string ResolvePersistentDataPath()
    {
        string product = SanitizePathSegment(ProductName);
        string company = SanitizePathSegment(CompanyName);

        if (OperatingSystem.IsWindows())
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(localAppData, company, product);
        }
        // iOS must be classified before macOS: Catalyst reports IsMacOS() as well.
        if (OperatingSystem.IsIOS())
        {
            string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (string.IsNullOrEmpty(documents))
                documents = Path.Combine(DataPath, "Documents");
            return IosApplicationPaths.PersistentDataPath(documents);
        }
        if (OperatingSystem.IsMacOS() || OperatingSystem.IsMacCatalyst())
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, "Library", "Application Support", company, product);
        }
        if (RuntimeUtils.IsAndroid())
        {
            // Android: the host sets DataPath to the app's files dir; per the Android platform plan,
            // persistent data lives under {files}/{ProductName}. The native host should override
            // PersistentDataPath directly via a setter once a real Android VFS lands; this is the
            // desktop-test fallback.
            return Path.Combine(DataPath, product);
        }
        // Linux and other Unix-likes.
        if (OperatingSystem.IsLinux() || OperatingSystem.IsFreeBSD())
        {
            string xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            if (!string.IsNullOrEmpty(xdg)) return Path.Combine(xdg, company, product);
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, ".local", "share", company, product);
        }
        // Unknown platform fallback: next to the executable.
        return Path.Combine(DataPath, "PersistentData", product);
    }

    private static string ResolveTemporaryCachePath()
    {
        string product = SanitizePathSegment(ProductName);
        string company = SanitizePathSegment(CompanyName);

        if (OperatingSystem.IsWindows())
        {
            return Path.Combine(Path.GetTempPath(), company, product);
        }
        if (OperatingSystem.IsIOS())
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.Personal);
            if (string.IsNullOrEmpty(home))
                home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrEmpty(home))
                return Path.Combine(DataPath, "Library", "Caches");
            return IosApplicationPaths.TemporaryCachePath(Path.Combine(home, "Library", "Caches"));
        }
        if (OperatingSystem.IsMacOS() || OperatingSystem.IsMacCatalyst())
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, "Library", "Caches", company, product);
        }
        if (RuntimeUtils.IsAndroid())
        {
            return Path.Combine(DataPath, "cache", product);
        }
        if (OperatingSystem.IsLinux() || OperatingSystem.IsFreeBSD())
        {
            string xdg = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
            if (!string.IsNullOrEmpty(xdg)) return Path.Combine(xdg, company, product);
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, ".cache", company, product);
        }
        return Path.Combine(Path.GetTempPath(), company, product);
    }

    /// <summary>Strip characters illegal in path segments (used to build per-app subdirs from the
    /// user-supplied product/company names).</summary>
    private static string SanitizePathSegment(string name)
    {
        if (string.IsNullOrEmpty(name)) return "XEngine";
        foreach (char c in Path.GetInvalidPathChars())
            name = name.Replace(c.ToString(), "");
        return name;
    }

    private static ApplicationRuntimePlatform DetectRuntimePlatform()
    {
        if (OperatingSystem.IsBrowser()) return ApplicationRuntimePlatform.Browser;
        // iOS (and iOS-on-Mac Catalyst when reported as iOS) must be classified before macOS.
        // OperatingSystem.IsMacOS() is true for Catalyst; checking Mac first would mis-report iOS.
        if (OperatingSystem.IsIOS()) return ApplicationRuntimePlatform.iOS;
        if (RuntimeUtils.IsAndroid()) return ApplicationRuntimePlatform.Android;
        if (OperatingSystem.IsWindows()) return ApplicationRuntimePlatform.Windows;
        if (OperatingSystem.IsMacOS() || OperatingSystem.IsMacCatalyst()) return ApplicationRuntimePlatform.MacOS;
        if (OperatingSystem.IsLinux() || OperatingSystem.IsFreeBSD()) return ApplicationRuntimePlatform.Linux;
        return ApplicationRuntimePlatform.Unknown;
    }
}
