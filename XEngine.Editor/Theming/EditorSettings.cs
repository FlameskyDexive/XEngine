using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

using XEngine.Editor.Core;
using XEngine.Runtime;

namespace XEngine.Editor.Theming;

/// <summary>
/// Global editor settings. Saved to AppData/XEngine/EditorSettings.json.
/// Persists across projects. Chrome is a locked Unity Dark look; this file stores
/// preferences, shortcuts, and window placement.
/// </summary>
public class EditorSettings
{
    private static EditorSettings? _instance;
    public static EditorSettings Instance => _instance ??= Load();

    private static readonly string _filePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "XEngine", "EditorSettings.json");

    // Preferences
    public string DefaultProjectsPath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "XEngineProjects");
    public string Locale { get; set; } = "en";
    public bool AutoSaveLayout { get; set; } = true;
    public bool ReimportOnFocusOnly { get; set; } = true;
    public int ThumbnailSize { get; set; } = 32;
    /// <summary>Unity-compatible Hierarchy icon mode, stored by enum name for forward compatibility.</summary>
    public string HierarchyGameObjectIconMode { get; set; } = "ComponentsAndGizmos";

    /// <summary>Editor on-demand rendering: present only when a dirty reason (input, scene,
    /// selection, camera, asset import, or focused Scene View Always Refresh) invalidates the frame.
    /// On (default) matches Unity 7 idle behavior so idle Edit Mode uses ~0% CPU/GPU.</summary>
    public bool OnDemandRendering { get; set; } = true;

    /// <summary>Schema version for one-time migration of legacy <c>EditorSettings.json</c> files
    /// written before <see cref="OnDemandRendering"/> defaulted to <c>true</c>. Explicit user
    /// toggles saved under version 1+ are preserved permanently.</summary>
    public int? OnDemandRenderingVersion { get; set; }

    /// <summary>Per-frame time budget in ms for asset work slices: the frame-sliced project-open
    /// import pass and the watcher's file-change batch each process assets until the budget is
    /// spent and continue next frame, so a big import never freezes the editor window.</summary>
    public int AssetWorkSliceBudgetMs { get; set; } = 12;

    /// <summary>Editor interface scale multiplier on top of the OS DPI content scale
    /// (applied to <see cref="EditorTheme.UserScale"/>). 1 = only OS DPI scaling.</summary>
    public float UiScale { get; set; } = 1f;

    public string AndroidToolchainUnitySourceRoot { get; set; } =
        @"F:\Unity\Unity2022.3.62f2_DS_20251014_Full\Editor\Data\PlaybackEngines\AndroidPlayer";

    public string AndroidToolchainCacheRoot { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "XEngine", "AndroidToolchains");

    public string AndroidToolchainResolvedPath { get; set; } = string.Empty;

    public string AndroidDotNetRoot { get; set; } = string.Empty;

    /// <summary>
    /// Optional .NET 11 SDK root used only by the Android NativeAOT player publish.
    /// Empty falls back to a machine-wide .NET 11 SDK, then the locked Android toolchain SDK.
    /// </summary>
    public string AndroidNativeAotDotNetRoot { get; set; } = string.Empty;

    public string AndroidJavaSdkRoot { get; set; } = string.Empty;

    public string AndroidSdkRoot { get; set; } = string.Empty;

    public string AndroidNdkRoot { get; set; } = string.Empty;

    public string AndroidBundletoolPath { get; set; } = string.Empty;

    public string AndroidToolchainLockPath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "XEngine", "AndroidToolchains", "android-toolchain-lock.json");

    public string HarmonyOSSdkBundleSourcePath { get; set; } = string.Empty;

    public string HarmonyOSOfficialSdkRoot { get; set; } = string.Empty;

    public string HarmonyOSLastResolvedLockPath { get; set; } = string.Empty;

    /// <summary>User-selected root for managed platform SDK downloads (launcher Settings →
    /// General). Empty = the per-user default under %LOCALAPPDATA%. Big toolchains — Android
    /// JDK/SDK/NDK, the OpenHarmony SDK and its resumable download staging — land here, so users
    /// short on system-drive space can point them at another drive. Existing installs are not
    /// migrated.</summary>
    public string PlatformSdkCacheRoot { get; set; } = string.Empty;

    /// <summary>Preferred graphics backend name ("auto", "metal", "opengl", "vulkan", "d3d12", "null").
    /// Applied on next editor restart. "auto" selects Metal on macOS and Vulkan on other desktop hosts.
    /// Stored as a string so unknown/future values deserialize gracefully.</summary>
    public string PreferredGraphicsBackend { get; set; } = "auto";

    /// <summary>Which application opens source files ("auto", "system", "vscode", "rider", "vs",
    /// "custom"). Stored as a string so unknown/future values deserialize gracefully.</summary>
    public string ExternalCodeEditor { get; set; } = "auto";

    /// <summary>Executable used when <see cref="ExternalCodeEditor"/> is "custom".</summary>
    public string ExternalCodeEditorCustomPath { get; set; } = "";

    /// <summary>Argument template for the custom editor; {file} {line} {column} are substituted.</summary>
    public string ExternalCodeEditorCustomArgs { get; set; } = "\"{file}\"";

    public int WindowX { get; set; } = -1;

    public int WindowY { get; set; } = -1;

    public int WindowWidth { get; set; } = 1280;

    public int WindowHeight { get; set; } = 800;

    public bool WindowMaximized { get; set; } = false;

    // Shortcuts only user-overridden bindings are stored
    public Dictionary<string, ShortcutBinding> ShortcutOverrides { get; set; } = new();

    /// <summary>Ignore editor shortcuts while a Game view is focused during Play mode.</summary>
    public bool IgnoreShortcutsWhenGameViewFocused { get; set; }

    // IDs of interactive guides/tutorials the user has already completed or skipped.
    public List<string> SeenGuides { get; set; } = new();

    /// <summary>Last Model/Prefab GUID dropped onto the Inspector animation preview (Unity last-used avatar).</summary>
    public string LastAnimationPreviewAvatarGuid { get; set; } = "";

    /// <summary>Animator window left-sidebar width (M27, persisted across sessions).</summary>
    public float AnimatorSidebarWidth { get; set; } = 153f;
    public bool AnimatorSidebarCollapsed { get; set; }

    /// <summary>Animator window bottom-inspector height (M27, persisted across sessions).</summary>
    public float AnimatorInspectorHeight { get; set; } = 140f;

    // Bug Reporter (Help/Report a Bug). The SMTP account sends reports to the engine
    // author's mailbox. Defaults target Outlook/live.com STARTTLS; System.Net.Mail only
    // supports explicit TLS, so use port 587 (not 465). Store an app password, not the
    // account's main password — this file is plain JSON in AppData.
    public string BugReportSmtpHost { get; set; } = "smtp-mail.outlook.com";
    public int BugReportSmtpPort { get; set; } = 587;
    public bool BugReportSmtpEnableSsl { get; set; } = true;
    public string BugReportSmtpUserName { get; set; } = "";
    /// <summary>App password / authorization token for the SMTP account (stored locally, never committed).</summary>
    public string BugReportSmtpPassword { get; set; } = "";
    /// <summary>Sender address; empty falls back to the SMTP user name.</summary>
    public string BugReportFromAddress { get; set; } = "";
    public string BugReportToAddress { get; set; } = "flamesky@live.com";
    /// <summary>Reporter's reply-to address, remembered from the last sent report.</summary>
    public string BugReportUserEmail { get; set; } = "";
    /// <summary>Optional Sentry / GlitchTip / Bugsink public write-only DSN for one-click online crash upload.</summary>
    public string BugReportCrashDsn { get; set; } = "";
    /// <summary>GitHub repository slug used for pre-filled bug/crash issue links.</summary>
    public string BugReportGitHubRepo { get; set; } = "FlameskyDexive/XEngine";
    /// <summary>Legacy setting retained for JSON compatibility. Crash reports no longer auto-open on startup; they surface via the top-right red-dot indicator.</summary>
    public bool CrashAutoOpenReporter { get; set; } = false;
    /// <summary>Redact local user home directory paths before exporting or uploading reports.</summary>
    public bool CrashRedactUserPaths { get; set; } = true;
    /// <summary>Include the trailing Editor.log snapshot in crash &amp; bug diagnostic bundles.</summary>
    public bool CrashIncludeEditorLogTail { get; set; } = true;

    /// <summary>Animation window property-list width (M28).</summary>
    public float AnimationSidebarWidth { get; set; } = 250f;

    /// <summary>Automatically save Prefab Stage edits after a short debounce interval.</summary>
    public bool PrefabStageAutoSave { get; set; } = false;

    /// <summary>When the Animation window shows curves, fraction of the sheet given to the dopesheet strip (M28).</summary>
    public float AnimationCurveSplit { get; set; } = 0.35f;

    /// <summary>Global Animation window preference, matching Unity's initially hidden Samples group.</summary>
    public bool AnimationShowSampleRate { get; set; }

    private bool _animationEnableQueryBuilder = true;
    public bool AnimationEnableQueryBuilder
    {
        get => _animationEnableQueryBuilder;
        set { if (_animationEnableQueryBuilder == value) return; _animationEnableQueryBuilder = value; AnimationQueryBuilderRevision++; }
    }
    [System.Text.Json.Serialization.JsonIgnore]
    internal int AnimationQueryBuilderRevision { get; private set; }

    private bool _animationShowReadOnlyProperties;
    /// <summary>Global Animation preference; showing imported curves never makes them editable.</summary>
    public bool AnimationShowReadOnlyProperties
    {
        get => _animationShowReadOnlyProperties;
        set
        {
            if (_animationShowReadOnlyProperties == value) return;
            _animationShowReadOnlyProperties = value; AnimationReadOnlyVisibilityRevision++;
        }
    }
    [System.Text.Json.Serialization.JsonIgnore]
    internal int AnimationReadOnlyVisibilityRevision { get; private set; }

    private XEngine.Editor.AnimationEditor.AnimationTimeFormat _animationTimeFormat;
    public XEngine.Editor.AnimationEditor.AnimationTimeFormat AnimationTimeFormat
    {
        get => _animationTimeFormat;
        set
        {
            if (_animationTimeFormat == value) return;
            _animationTimeFormat = value; AnimationTimeFormatRevision++;
        }
    }
    [System.Text.Json.Serialization.JsonIgnore]
    internal int AnimationTimeFormatRevision { get; private set; }

    // Theme & Typography
    public EditorThemeMode ThemeMode { get; set; } = EditorThemeMode.Dark;
    /// <summary>Pixel-grid analytical coverage rasterization for small UI sizes (&lt;= 28 physical px)
    /// vs pure SDF. PixelGrid matches Unity 7 Beta / native FreeType sharpness.</summary>
    public bool PixelGridFontRasterization { get; set; } = true;
    /// <summary>Show compact FPS / frame-time readout at the right end of the bottom status bar.</summary>
    public bool ShowStatusBarPerf { get; set; } = true;
    public EditorThemeData Theme { get; set; } = EditorThemeData.CreateDefault();

    // Added after the original theme schema. Null means this file predates the explicit policy;
    // ApplyTheme then derives a policy from the legacy effect fields without changing them.
    public EditorPerformanceSettings? Performance { get; set; }

    public EditorPerformanceSettings EffectivePerformance =>
        Performance ?? EditorPerformanceSettings.FromLegacy(Theme);

    public EditorPerformanceSettings EnsurePerformance()
        => Performance ??= EditorPerformanceSettings.FromLegacy(Theme);

    /// <summary>Apply Unity 7.0 Beta Dark/Light chrome tokens to Origami and native Win32 caption.</summary>
    public void ApplyTheme()
    {
        Theme = EditorThemeData.CreateDefault();
        EditorTheme.Mode = ThemeMode;

        // User interface scale rides on top of the locked chrome density and applies live
        // (PreparePaperFrame re-reads EditorTheme.UserScale every render frame).
        EditorTheme.UserScale = Math.Clamp(UiScale, 0.75f, 2f);

        EditorPerformanceSettings performance = EffectivePerformance;
        performance.BackdropBlurMode = BackdropBlurMode.Off;
        performance.AnimatedBackground = false;
        performance.DropShadows = false;

        bool light = ThemeMode == EditorThemeMode.Light;
        EditorTheme.PerformanceProfile = performance.Profile;
        EditorTheme.BackdropBlurMode = BackdropBlurMode.Off;
        EditorTheme.BlurAmount = 0f;
        EditorTheme.DropShadows = false;
        EditorTheme.AccentGlow = false;
        EditorTheme.AntiAliasing = performance.UiAntialiasing;
        EditorTheme.AnimatedBackground = false;
        EditorTheme.BackgroundSpeed = 1f;
        EditorTheme.BackgroundStyle = EditorBackgroundStyle.Color;
        EditorTheme.BackgroundColorA = ColorRamp.ParseHex(light ? "#D7D7D7" : "#323232");
        EditorTheme.BackgroundColorB = ColorRamp.ParseHex(light ? "#D7D7D7" : "#323232");
        EditorTheme.BgShowGradients = false;
        EditorTheme.BgShowStars = false;
        EditorTheme.BgShowComets = false;
        EditorTheme.BackgroundVoidColor = ColorRamp.ParseHex(light ? "#EBEBEB" : "#141414");

        EditorTheme.SyncOrigami(0f);
        if (Window.InternalWindow != null)
            EditorWindowChrome.ApplyCaption(Window.InternalWindow, light);
        EditorApplication.Instance?.ApplyFontRenderMode(PixelGridFontRasterization);
    }

    public virtual void Save()
    {
        try
        {
            OnDemandRenderingVersion ??= 1;
            string dir = Path.GetDirectoryName(_filePath)!;
            Directory.CreateDirectory(dir);
            var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_filePath, json);
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"Failed to save editor settings: {ex.Message}");
        }
    }

    private static EditorSettings Load()
    {
        try
        {
            if (File.Exists(_filePath))
            {
                var json = File.ReadAllText(_filePath);
                var settings = JsonSerializer.Deserialize<EditorSettings>(json);
                if (settings != null)
                {
                    if (settings.OnDemandRenderingVersion is null)
                    {
                        settings.OnDemandRendering = true;
                        settings.OnDemandRenderingVersion = 1;
                    }
                    settings.Theme.InitRamps();
                    settings.ApplyTheme();
                    HierarchyGameObjectIconModeState.LoadFrom(settings);
                    return settings;
                }
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"Failed to load editor settings: {ex.Message}");
        }

        var def = new EditorSettings { OnDemandRenderingVersion = 1 };
        def.ApplyTheme();
        HierarchyGameObjectIconModeState.LoadFrom(def);
        return def;
    }

    public void ResetTheme()
    {
        Theme = EditorThemeData.CreateDefault();
        Performance = EditorPerformanceSettings.CreateDefault();
        ApplyTheme();
        Save();
    }
}
