// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Text.Json;

using XEngine.Editor.Projects.Build;

namespace XEngine.Editor.Build.Web;

/// <summary>Generated <c>net11.0</c> + <c>browser-wasm</c> host sources and JS adapters.</summary>
internal static class WebManagedPlayerSource
{
    internal static string CreatePlayer(WebPlayerProjectOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        string label = JsonSerializer.Serialize(options.ApplicationLabel);
        string selector = JsonSerializer.Serialize(options.CanvasSelector);
        string defaultSceneGuid = options.DefaultSceneGuid.ToString("D");
        string packagingMode = options.PackagingMode.ToString();
        MiniGamePlatformDescriptor descriptor = MiniGamePlatformRegistry.Get(options.SubTarget);
        string audioKind = options.SubTarget == WebSubTarget.Browser ? "webaudio" : "inner";
        bool includeWebGpu = descriptor.AllowWebGpu && (options.Features?.EnableWebGpu ?? true);
        string preferredBackend = includeWebGpu
            ? "GraphicsBackend.Auto"
            : "GraphicsBackend.WebGL2";
        string allowWebGpu = includeWebGpu ? "true" : "false";
        string platformKind = options.SubTarget switch
        {
            WebSubTarget.WeChat => "MiniGamePlatformKind.WeChat",
            WebSubTarget.Douyin => "MiniGamePlatformKind.Douyin",
            WebSubTarget.Alipay => "MiniGamePlatformKind.Alipay",
            WebSubTarget.Baidu => "MiniGamePlatformKind.Baidu",
            WebSubTarget.Taobao => "MiniGamePlatformKind.Taobao",
            WebSubTarget.Kuaishou => "MiniGamePlatformKind.Kuaishou",
            WebSubTarget.QQ => "MiniGamePlatformKind.QQ",
            WebSubTarget.WeChatMiniProgram => "MiniGamePlatformKind.WeChatMiniProgram",
            WebSubTarget.XiaomiQuickGame => "MiniGamePlatformKind.XiaomiQuickGame",
            WebSubTarget.OppoQuickGame => "MiniGamePlatformKind.OppoQuickGame",
            WebSubTarget.VivoQuickGame => "MiniGamePlatformKind.VivoQuickGame",
            WebSubTarget.HuaweiQuickGame => "MiniGamePlatformKind.HuaweiQuickGame",
            WebSubTarget.HonorQuickGame => "MiniGamePlatformKind.HonorQuickGame",
            _ => "MiniGamePlatformKind.Browser",
        };
        string packageInstall = options.SubTarget == WebSubTarget.Browser
            ? $"MiniGamePlatformService.Shared.ConfigurePlatformKind({platformKind});\n                    "
            : $"MiniGamePlatformService.Shared.ConfigurePlatformKind({platformKind});\n                    MiniGamePlayerPrefsStore.Install();\n                    BrowserAssetHost.InstallPackage();\n                    ";
        bool miniGame = options.SubTarget != WebSubTarget.Browser;
        string mountBrowserPackage = miniGame ? string.Empty : $$"""
                    if (BrowserAssetHost.Package != null)
                        BrowserAssetHost.BindPlayerIfConfigured(
                            AssetPackagingMode.{{packagingMode}},
                            new Guid("{{defaultSceneGuid}}"));
            """;
        string jsHostUsings = miniGame
            ? """
            using System.Reflection;
            using System.Runtime.InteropServices;

            """
            : string.Empty;
        string miniGameLabel = descriptor.DisplayName;
        string forceRegisterCall = miniGame
            ? $"Console.WriteLine(\"[XEngine] {miniGameLabel} C# Main\");\n                    ForceJsExportRegister();\n                    SelfHostFromMain();\n                    "
            : string.Empty;
        string forceRegisterMethods = miniGame
            ? $$"""
                [JSImport("log", "xengine")]
                private static partial void HostLog(string message);

                private static void ForceJsExportRegister()
                {
                    void Trace(string message)
                    {
                        string line = "[XEngine] {{miniGameLabel}} C# " + message;
                        Console.WriteLine(line);
                        try { HostLog(message); } catch { }
                    }

                    try
                    {
                        Trace("arch=" + RuntimeInformation.OSArchitecture + " wasm=" + (RuntimeInformation.OSArchitecture == Architecture.Wasm));
                        Type? type = typeof(BrowserPlayer).Assembly.GetType("System.Runtime.InteropServices.JavaScript.__GeneratedInitializer");
                        Trace("initType=" + (type != null ? type.FullName : "null"));
                        MethodInfo? register = type?.GetMethod("__Register_", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                        Trace("register=" + (register != null ? "ok" : "null"));
                        register?.Invoke(null, null);
                        Trace("register-invoked");
                    }
                    catch (Exception ex)
                    {
                        Exception inner = ex.InnerException ?? ex;
                        Trace("register-fail " + inner.GetType().Name + ": " + inner.Message);
                    }
                }

                private static void SelfHostFromMain()
                {
                    try
                    {
                        Console.WriteLine("[XEngine] MiniGame C# host attach");
                        s_host!.BindMiniGameHostBridge();
                        s_host.AttachDefaultCanvas(preferWebGpu: {{allowWebGpu}} &&
                            Environment.GetEnvironmentVariable("XENGINE_WEBGPU_READY") == "1", loadGame: true);
                        var attach = s_host.LastCanvasAttach;
                        Console.WriteLine("[XEngine] MiniGame C# canvas " + attach.Width + "x" + attach.Height + " via " + attach.Source);
                        s_host.Resume();
                        Console.WriteLine("[XEngine] MiniGame C# host ready");
                    }
                    catch (Exception ex)
                    {
                        Exception inner = ex.InnerException ?? ex;
                        Console.WriteLine("[XEngine] MiniGame C# host fail " + inner.GetType().Name + ": " + inner.Message);
                    }
                }

            """
            : string.Empty;
        return $$"""
            using System;
            using System.Globalization;
            using System.Runtime.InteropServices.JavaScript;
            {{jsHostUsings}}
            using XEngine.Async;
            using XEngine.Runtime;
            using XEngine.Runtime.AssetStreaming;
            using XEngine.Runtime.Audio;
            using XEngine.Runtime.Platforms.Browser;
            using XEngine.Runtime.RHI;

            namespace XEngine.Generated.Web;

            public static partial class BrowserPlayer
            {
                private static BrowserPlatformHost? s_host;
                private static GeneratedWebGame? s_game;
                private static double s_lastTimeMs;
                private static bool s_started;

                public static void Main(string[] args)
                {
                    _ = args;
                    XEnginePlayerRoots.Preserve();
                    Application.ConfigureRuntimePlatform(ApplicationRuntimePlatform.Browser);
                    Application.IsEditor = false;
                    Application.IsPlayerBuild = true;
                    Application.IsPlaying = true;
                    GraphicsBackendSelection.Preferred = {{preferredBackend}};

                    s_host = new BrowserPlatformHost();
                    s_game = new GeneratedWebGame();
                    s_game.InitializePlatformHost({{label}}, 1, 1);
                    BrowserInputRuntime.Ensure();
                    BrowserAudioRuntime.Ensure({{JsonSerializer.Serialize(audioKind)}});
                    {{packageInstall}}BrowserAssetHost.BindPlayerIfConfigured(
                        AssetPackagingMode.{{packagingMode}},
                        new Guid("{{defaultSceneGuid}}"));
                    s_started = true;
                    {{forceRegisterCall}}
                }

                {{forceRegisterMethods}}

                [JSExport]
                public static void AttachCanvas(int width, int height, int preferWebGpu)
                {
                    EnsureStarted();
                    if (s_host!.Stats.IsSurfaceAttached) return;
                    {{mountBrowserPackage}}
                    s_host.AttachCanvas({{selector}}, width, height, preferWebGpu != 0 && {{allowWebGpu}});
                    s_host.Resume();
                }

                [JSExport]
                public static void SetAssetBase(string href)
                {
                    EnsureStarted();
                    if (string.IsNullOrEmpty(href) || href == "package:")
                        BrowserAssetHost.InstallPackage();
                    else if (href.StartsWith("package:", StringComparison.Ordinal))
                        BrowserAssetHost.InstallPackage(new System.Net.Http.HttpClient
                        {
                            BaseAddress = new System.Uri(href.Substring("package:".Length), System.UriKind.Absolute)
                        }, "Content/", ownsCdnClient: true);
                    else
                        BrowserAssetHost.Install(href);
                }

                [JSExport]
                public static void InstallPackageFile(string path, byte[] data)
                {
                    EnsureStarted();
                    // JSExport creates a fresh managed array. There is no other
                    // managed owner, so the package can retain this array.
                    BrowserAssetHost.AddPackageFile(path, data, takeOwnership: true);
                }

                // A JSExport byte[] argument crosses the marshaller through
                // an equally large temporary block. For large browser paks
                // expose the final array as a short-lived JS memory view.
                private static byte[]? s_packageUpload;

                [JSExport]
                [return: JSMarshalAs<JSType.MemoryView>]
                public static ArraySegment<byte> BeginPackageFile(int size)
                {
                    EnsureStarted();
                    if (s_packageUpload != null)
                        throw new InvalidOperationException("Another package upload is in progress.");
                    s_packageUpload = new byte[size];
                    return new ArraySegment<byte>(s_packageUpload);
                }

                [JSExport]
                public static void EndPackageFile(string path)
                {
                    byte[] bytes = s_packageUpload ??
                        throw new InvalidOperationException("No package upload in progress.");
                    s_packageUpload = null;
                    if (!string.IsNullOrEmpty(path))
                        BrowserAssetHost.AddPackageFile(path, bytes, takeOwnership: true);
                }

                [JSExport]
                public static bool TrySetSetting(string key, string value) =>
                    MiniGameSettingsStore.TrySet(key, value);

                [JSExport]
                public static string GetSetting(string key) => MiniGameSettingsStore.Get(key);

                [JSExport]
                public static void HydrateSetting(string key, string value) =>
                    MiniGameSettingsStore.Hydrate(key, value);

                [JSExport]
                public static string? TakePendingStorageWrite() => MiniGameSettingsStore.TakePendingWrite();

                [JSExport]
                public static void ConfigurePlatform(string locale, bool online)
                {
                    EnsureStarted();
                    BrowserInputRuntime.Configure(locale, online);
                }

                [JSExport]
                public static void OnPointer(int kind, int pointerId, float cssX, float cssY, float cssW, float cssH, int buttons, float pressure, int isTouch)
                {
                    BrowserInputRuntime.NoteUserGesture();
                    BrowserInputRuntime.Handler.HandlePointer(kind, pointerId, cssX, cssY, cssW, cssH, buttons, pressure, isTouch != 0);
                }

                [JSExport]
                public static void OnWheel(float cssX, float cssY, float cssW, float cssH, float deltaY)
                {
                    BrowserInputRuntime.Handler.HandleWheel(cssX, cssY, cssW, cssH, deltaY);
                }

                [JSExport]
                public static void OnKey(string code, int pressed, string key)
                {
                    BrowserInputRuntime.Handler.HandleKey(code, pressed != 0, key);
                }

                [JSExport]
                public static void OnGamepad(int index, int buttonMask, float lx, float ly, float rx, float ry, float lt, float rt)
                {
                    BrowserInputRuntime.Handler.HandleGamepad(index, buttonMask, lx, ly, rx, ry, lt, rt);
                }

                [JSExport]
                public static string GetLastPointer()
                {
                    var p = BrowserInputRuntime.Handler.LastMappedPointer;
                    return ((int)p.X) + "," + ((int)p.Y);
                }

                [JSExport]
                public static string? TakePendingOpenUrl() => BrowserInputRuntime.TakePendingOpenUrl();

                [JSExport]
                public static string? TakePendingClipboardWrite() => BrowserInputRuntime.TakePendingClipboardWrite();

                [JSExport]
                public static string? TakePendingOrientationLock() => BrowserInputRuntime.TakePendingOrientationLock();

                [JSExport]
                public static void NoteScreenOrientationUnsupported() => BrowserInputRuntime.NoteScreenOrientationUnsupported();

                [JSExport]
                public static void ReportScreenOrientation(string orientationType) =>
                    BrowserInputRuntime.ReportScreenOrientation(orientationType);

                [JSExport]
                public static void SetClipboardFromHost(string text) => BrowserInputRuntime.SetClipboardFromHost(text);

                [JSExport]
                public static void InitializeAudio(string kind)
                {
                    EnsureStarted();
                    BrowserAudioRuntime.Ensure(kind);
                }

                [JSExport]
                public static void OnAudioProcess(int frameCount) => BrowserAudioRuntime.Pump((uint)Math.Max(0, frameCount));

                [JSExport]
                public static string? TakePendingInnerAudio() => BrowserAudioRuntime.TakePendingInnerAudio();

                [JSExport]
                public static float GetMasterVolume() => AudioContext.MasterVolume;

                [JSExport]
                public static void SetMasterVolume(float volume) => AudioContext.MasterVolume = volume;

                [JSExport]
                public static void OnAnimationFrame(double timeMs)
                {
                    if (s_host == null)
                        return;
                    float dt = 1f / 60f;
                    if (s_lastTimeMs > 0)
                        dt = (float)Math.Clamp((timeMs - s_lastTimeMs) / 1000.0, 0.0, 0.25);
                    s_lastTimeMs = timeMs;
                    s_host.Tick(dt);
                }

                [JSExport]
                public static void OnResize(int width, int height) => s_host?.ResizeCanvas(width, height);

                [JSExport]
                public static void OnVisibility(bool visible)
                {
                    if (s_host == null)
                        return;
                    if (visible)
                        s_host.Resume();
                    else
                        s_host.Suspend();
                }

                private static void EnsureStarted()
                {
                    if (!s_started)
                        Main([]);
                }
            }

            internal sealed class GeneratedWebGame : Game
            {
                private static readonly Guid s_defaultSceneGuid = new("{{defaultSceneGuid}}");

                public override void Initialize()
                {
                    BrowserAssetHost.ConfigureTextureCapabilities(Graphics.Device?.Capabilities);
                    Debug.Log("[Web] AssetDatabase=" + (AssetDatabase.Current?.GetType().Name ?? "null") + " cdn=" + (BrowserAssetHost.Package?.CdnBaseUrl ?? "(none)"));
                    IAssetStreamProvider? settingsProvider = (IAssetStreamProvider?)BrowserAssetHost.Package ?? BrowserAssetHost.Content;
                    if (settingsProvider != null)
                    {
                        PlayerSettingsLoader.ApplyAssetConfig(settingsProvider, "Settings");
                        PlayerSettingsLoader.Apply(settingsProvider, "Settings");
                    }
                    if (AssetDatabase.Current is PlayerAssetBackendBase playerDb)
                    {
                        GameResources.Initialize(playerDb.ResourcesMap);
                        Guid targetSceneGuid = s_defaultSceneGuid != Guid.Empty ? s_defaultSceneGuid : playerDb.DefaultSceneGuid;
                        if (targetSceneGuid == Guid.Empty)
                        {
                            FinishFirstScreenSplash();
                            return;
                        }

                        if (playerDb is BundleAssetBackend bundleDb &&
                            BrowserAssetHost.Package?.HasAsyncBacking == true &&
                            bundleDb.HasMissingAssetBundles(targetSceneGuid))
                        {
                            LoadSceneFromCdnAsync(bundleDb, targetSceneGuid).Forget();
                            return;
                        }

                        playerDb.LoadInitialSceneAsync(targetSceneGuid, FinishFirstScreenSplash);
                        return;
                    }

                    FinishFirstScreenSplash();
                }

                private static async XTaskVoid LoadSceneFromCdnAsync(BundleAssetBackend bundleDb, Guid sceneGuid)
                {
                    bool ready = await BrowserAssetHost.PreloadAssetBundlesAsync(
                        bundleDb,
                        sceneGuid,
                        onProgress: static (completed, total) =>
                        {
                            float fraction = total > 0 ? (float)completed / total : 1f;
                            float p = 0.80f + 0.18f * Math.Clamp(fraction, 0f, 1f);
                            MiniGameHostBridge.DispatchCommand("splash.progress", p.ToString("0.###", CultureInfo.InvariantCulture));
                        });
                    if (!ready)
                    {
                        Debug.LogError("[Web] Failed to preload default scene bundles from CDN: " + sceneGuid.ToString("D"));
                        FinishFirstScreenSplash();
                        return;
                    }
                    bundleDb.LoadInitialSceneAsync(sceneGuid, FinishFirstScreenSplash);
                }

                private static void FinishFirstScreenSplash()
                {
                    MiniGameHostBridge.DispatchCommand("splash.progress", "1");
                    MiniGameHostBridge.DispatchCommand("splash.end", string.Empty);
                }
            }
            """;
    }
}
