// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Net;
using System.IO;
using System.Text.Json;

using Echo.Logging;

using XEngine.Async;
using XEngine.Runtime.AssetBundles;
using XEngine.Runtime.Audio;
using XEngine.Runtime.Capture;

using XEngine.PaperUI;
using XEngine.Runtime.GUI;
using XEngine.Runtime.Profiling;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Runtime.SceneManagement;
using XEngine.Runtime.UI;
using XEngine.Vector;

namespace XEngine.Runtime;

public class EchoLogger : IEchoLogger
{
    public void Debug(string message) => XEngine.Runtime.Debug.Log(message);

    public void Error(string message, Exception? exception = null) => XEngine.Runtime.Debug.LogError(message);

    public void Info(string message) => XEngine.Runtime.Debug.Log(message);

    public void Warning(string message) => XEngine.Runtime.Debug.LogWarning(message);
}

public abstract class Game
{
    /// <summary>
    /// Swapchain clear before Paper/Scene draw. Editor chrome, GDI erase, and detached
    /// surfaces use #383838; a black clear flashes gray→black→gray when the idle
    /// scheduler wakes. Players stay black. Web stays magenta so the canvas present is
    /// distinguishable from CSS #000.
    /// </summary>
    public static Color FrameClearColor(bool isEditor)
    {
        return isEditor
            ? new Color(56f / 255f, 56f / 255f, 56f / 255f, 1f)
            : Color.Black;
    }

    /// <summary>
    /// Converts <see cref="FrameClearColor"/> for hardware sRGB swapchains so clearing an sRGB
    /// backbuffer produces the intended dark chrome #383838 (56/255) instead of hardware sRGB-encoding
    /// linear 56/255 into bright #818181 (129/255).
    /// </summary>
    internal static Color FrameClearColorForSwapchain(bool isEditor, bool swapchainIsSrgb)
    {
        Color clear = FrameClearColor(isEditor);
        if (!swapchainIsSrgb || !isEditor)
            return clear;
        return new Color(
            SrgbToLinearChannel(clear.R),
            SrgbToLinearChannel(clear.G),
            SrgbToLinearChannel(clear.B),
            clear.A);
    }

    private static float SrgbToLinearChannel(float c)
        => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);

    private TimeData time = new();
    private float fixedTimeAccumulator = 0.0f;

    private PaperRenderer? _paperRenderer;
    private Paper? _paper;
    private int frameCounter;
    private bool _gpuFaulted;
    private ProfilerTelemetryPublisher? _profilerTelemetryPublisher;
    private CaptureOptions? _captureOptions;
    private RenderTexture? _captureTarget;
    private byte[]? _capturePixels;
    private MemoryStream? _captureCompression;
    private bool _platformOwnsCaptureLoop;
    private InputReplay? _captureInputReplay;
    private int _captureFrameIndex;
    private int _captureWarmup;
    private long _captureSimulationFrame;
    private readonly List<string> _captureFrameHashes = [];
    private readonly List<double> _captureFrameTimes = [];

    public Paper PaperInstance => EnsurePaperInitialized();

    /// <summary>
    /// When true, defers allocating PaperUI and its 2048x2048 (16 MiB) font atlas until the first
    /// component overrides <c>MonoBehaviour.OnGui</c> or <see cref="PaperInstance"/> is accessed.
    /// Eliminates ~150+ ms startup latency and 16 MiB VRAM on mobile standalone players using XGUI.
    /// </summary>
    protected virtual bool DeferPaperInitialization =>
        !Application.IsEditor && (OperatingSystem.IsAndroid() || Application.RuntimePlatform == ApplicationRuntimePlatform.Android);

    private Paper EnsurePaperInitialized()
    {
        if (_paper != null)
            return _paper;

        var fbSize = Window.InternalWindow.FramebufferSize;
        var winSize = Window.InternalWindow.Size;

        _paperRenderer = new PaperRenderer();
        _paperRenderer.Initialize(fbSize.X, fbSize.Y);
        _paper = new Paper(_paperRenderer, winSize.X, winSize.Y, new XEngine.Quill.FontAtlasSettings());
        _paper.SetClipboardHandler(new RuntimeClipboardHandler());
        _paper.OnCursorChange += c => Input.SetCursorShape(c);
        _paper.DevTools.Enabled = Application.IsEditor;
        return _paper;
    }
    public PaperRenderer? PaperRenderer => _paperRenderer;

    /// <summary>
    /// Optional host callback fired once when the render loop catches a terminal GPU device loss
    /// (<c>ErrorDeviceLost</c> / <c>device loss</c>). Allows the editor or standalone crash
    /// reporter to persist driver fault diagnostics (such as <c>VK_EXT_device_fault</c> blobs)
    /// even though the host catches the exception to avoid corrupting project state.
    /// </summary>
    public static Action<Exception>? OnGpuDeviceLost { get; set; }

    public bool DrawGizmos { get; set; }

    /// <summary>Start the desktop player without window decorations, preserving the requested client area.</summary>
    public bool BorderlessWindow { get; set; }

    /// <summary>Keep a real desktop swapchain and the regular clock without activating a visible window.</summary>
    public bool StartHidden { get; set; }

    /// <summary>
    /// Added a separate method to initialize the window as it might be needed to restore the latest saved state of the window (size, position, etc.) when the game is launched again.
    /// This allows for better user experience by remembering their preferences.
    /// </summary>
    public virtual void InitializeWindow(string title, int width, int height)
    {
#if XENGINE_MOBILE
        Window.InitWindow(title, width, height, false);
#else
        bool capture = _captureOptions != null;
        Window.InitWindow(title, width, height, Silk.NET.Windowing.WindowState.Normal, false, startHidden: capture || StartHidden);
        if (capture || StartHidden || BorderlessWindow)
        {
            // A decorated window can be clamped to the desktop work area, losing
            // e.g. 41 rows in a 2160p capture. Set the client area before Load.
            Window.InternalWindow.WindowBorder = Silk.NET.Windowing.WindowBorder.Hidden;
            Window.InternalWindow.Size = new Silk.NET.Maths.Vector2D<int>(width, height);
            if (!capture && !StartHidden)
                Window.InternalWindow.Position = new Silk.NET.Maths.Vector2D<int>(0, 0);
        }
#endif
    } 

    public void Run(string title, int width, int height)
    {
        ConfigureLoop(title, width, height, initializeAudio: true);
        Window.Start();
    }

    /// <summary>Runs the windowed player with fixed-step input and writes deterministic PNG frames.</summary>
    public void RunCapture(CaptureOptions options)
    {
        ConfigureCapture(options, platformOwnsLoop: false);
        Run(options.Title, options.Width, options.Height);
    }

    /// <summary>
    /// Capture fixed-step frames from a platform-driven host without starting a
    /// second loop. On completion the host keeps control of its window. The
    /// capture manifest is finalized immediately, even if the app stays open.
    /// </summary>
    public void InitializePlatformHost(CaptureOptions options)
    {
        ConfigureCapture(options, platformOwnsLoop: true);
        InitializePlatformHost(options.Title, options.Width, options.Height);
    }

    private void ConfigureCapture(CaptureOptions options, bool platformOwnsLoop)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Width <= 0 || options.Height <= 0 || options.Frames <= 0 || options.WarmupFrames < 0 ||
            options.Fps <= 0 || (long)options.Width * options.Height > Array.MaxLength / 4)
            throw new ArgumentOutOfRangeException(nameof(options), "Invalid dimensions or duration.");
        if (options.RawFrameStream is { CanWrite: false })
            throw new ArgumentException("The capture stream must be writable.", nameof(options));
        _platformOwnsCaptureLoop = platformOwnsLoop;
        _captureOptions = options;
        _captureFrameIndex = 0;
        _captureWarmup = options.WarmupFrames;
        _captureSimulationFrame = 0;
        _captureFrameHashes.Clear();
        _captureFrameTimes.Clear();
        _captureInputReplay = options.InputScriptPath is null ? null : InputReplay.Load(options.InputScriptPath);
        _captureInputReplay?.Reset();
        if (options.Seed is int captureSeed)
        {
            XEngine.Vector.RNG.Shared.SetSeed(unchecked((ulong)(uint)captureSeed));
            Environment.SetEnvironmentVariable("XENGINE_SEED", captureSeed.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    /// <summary>
    /// Configures the normal Game lifecycle for a platform-owned mobile window. The native host
    /// drives <see cref="Window.Load"/>, <see cref="Window.Update"/> and
    /// <see cref="Window.Render"/> through <c>AndroidPlatformHost</c>; unlike <see cref="Run"/>,
    /// this method must not start a desktop window loop.
    /// </summary>
    public void InitializePlatformHost(string title, int width, int height)
    {
        ConfigureLoop(title, width, height, initializeAudio: false);
    }

    /// <summary>Enables bounded direct-IP profiler publishing for this player host.</summary>
    public void EnableProfilerTelemetry(IPEndPoint remoteEndpoint)
    {
        ArgumentNullException.ThrowIfNull(remoteEndpoint);
        _profilerTelemetryPublisher?.Dispose();
        _profilerTelemetryPublisher = new ProfilerTelemetryPublisher(remoteEndpoint);
    }

    private void ConfigureLoop(string title, int width, int height, bool initializeAudio)
    {
        // Invariant culture ensures consistent float parsing (dot decimal separator)
        // across all locales. Without this, embedded .mat/.shader files with "0.5"
        // break on cultures that use comma separators.
        System.Threading.Thread.CurrentThread.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        System.Threading.Thread.CurrentThread.CurrentUICulture = System.Globalization.CultureInfo.InvariantCulture;

        // Capture the main thread so frame-driven XTask continuations and SwitchToMainThread can
        // identify it. Done here (and in RunHeadless) because both entry points run on the main
        // thread before the window/headless loop starts.
        XTaskLoopHelper.Initialize(Environment.CurrentManagedThreadId);
        Profiling.ProfilerFrames.RegisterThread("Main Thread", isMainThread: true);

        // A bare standalone game is always "playing" so gameplay (component lifecycle, FixedUpdate,
        // physics stepping) runs. The editor overrides this back to false in its own Initialize and
        // drives play/pause itself. Set before Window.Load -> Initialize so that override wins.
        Application.IsPlaying = true;
        Application.ResetPlaySessionLifecycleState();

        // Player quality baseline (Full tier, 4096 shadow atlas). Without this a standalone
        // player leaves QualitySettings untouched and ShadowAtlas falls back to the device
        // maximum (8192² ≈ 256+ MB of depth VRAM cleared on every cache miss). Same override
        // pattern as IsPlaying: the editor re-applies its own defaults in Initialize.
        Rendering.QualitySettings.ApplyPlayerDefaults();

        ConfigureProfilerTelemetryFromCommandLine();

        InitializeWindow(title, width, height);
        Graphics.DeviceLostHandler = HandleGpuDeviceLoss;

        Window.Load += () =>
        {
            if (initializeAudio)
                AudioContext.Initialize(44100, 2, 2048);

            if (!DeferPaperInitialization)
                EnsurePaperInitialized();

            BuiltInAssets.Initialize();

            Initialize();

            // Standalone players install lightweight crash persistence automatically;
            // the Editor sets Application.IsEditor = true in Initialize() and uses its own CrashHandler.
            if (!Application.IsEditor)
                Diagnostics.RuntimeCrashReporter.Install();
        };

        Window.Update += (delta) =>
        {
            if (_gpuFaulted || Graphics.ReportDeviceLoss()) return;
            try
            {
                long frameStartTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                UpdatePaperInput();

                using (s_audioMarker.Auto())
                    AudioContext.Update();

                if (_captureOptions?.FixedDeltaSeconds > 0f)
                    time.Update(_captureOptions.FixedDeltaSeconds);
                else
                    time.Update();
                Time.TimeStack.Clear();
                Time.TimeStack.Push(time);

                // Input interaction timing (Hold/Tap/MultiTap windows) is real-world timing, so it uses
                // UNSCALED delta
                _captureInputReplay?.ApplyFrame(_captureSimulationFrame++);
                Input.UpdateActions(Time.UnscaledDeltaTime);

                BeginUpdate();

                SimulationStep(Time.DeltaTime);

                EndUpdate();
                _profilerTelemetryPublisher?.TryPublish();

                if (_captureOptions != null && _captureWarmup == 0)
                {
                    _captureFrameTimes.Add((System.Diagnostics.Stopwatch.GetTimestamp() - frameStartTicks)
                        * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
                }

                if (frameCounter++ % 60 == 0)
                {
                    double fps = delta > 0 ? 1.0 / delta : 0; // real (unscaled) frame rate
#if !XENGINE_MOBILE
                    Debug.TrySetConsoleTitle($"{title} - {Window.InternalWindow.FramebufferSize.X}x{Window.InternalWindow.FramebufferSize.Y} - FPS: {fps:F0}");
#endif
                }

            }
            catch (InvalidOperationException e) when (RHI.GraphicsDeviceLossState.IsDeviceLoss(e))
            {
                Graphics.ReportDeviceLoss(e);
            }
            catch (Exception e)
            {
                Debug.LogError("An exception occurred during the Update loop:");
                Debug.LogError(e.ToString());
                throw;
            }
        };

        Window.RenderRequested = () => !_gpuFaulted && ShouldRenderFrame();
        Window.Render += RenderFrame;

        Window.Resize += (size) =>
        {
            // Paper's resolution and projection are resynced each render frame.
            Resize(size.X, size.Y);
        };

        Window.FocusChanged += (focused) =>
        {
            // Editor routes focus via EditorApplication (accounting for detached tool windows).
            if (!Application.IsEditor)
                Application.NotifyFocusChanged(focused);
        };

#if !XENGINE_MOBILE
        Window.StateChanged += (state) =>
        {
            if (!Application.IsEditor)
                Application.NotifyWindowMinimizedChanged(state == Silk.NET.Windowing.WindowState.Minimized);
        };
#endif

        Window.Closing += () =>
        {
            if (!Application.IsEditor)
                Application.NotifyQuitting();

            Closing();

            // Unload the current scene so OnDisable/OnDestroy can write preferences before auto-save.
            Scene.Unload();
            PlayerPrefs.SaveSilently();

            Diagnostics.DesktopMemoryMonitor.Shutdown();
            AudioContext.Deinitialize();
            _profilerTelemetryPublisher?.Dispose();
            _profilerTelemetryPublisher = null;

            FinishCapture();

            Debug.Log("Is terminating...");
        };

        Debug.LogSuccess("Initialization complete");
    }

    [HotPath]
    private void RenderFrame(float delta)
    {
        // Also catch a worker callback between Update and the first draw.
        if (_gpuFaulted || Graphics.ReportDeviceLoss()) return;

        using var frameTiming = s_renderMarker.Auto();
        try
        {
            Scene? currentScene = Scene.Current;

            // === Start Graphics ===
            {
                if (XEngine.Runtime.Rendering.FrameDebugger.IsCapturing)
                    XEngine.Runtime.Rendering.FrameDebugger.BeginGroup("Frame Start");
                using var frameStart = Graphics.GetCommandBuffer("Frame Start");
                frameStart.SetRenderTarget(null);
                frameStart.SetViewport(0, 0, (uint)Window.InternalWindow.FramebufferSize.X, (uint)Window.InternalWindow.FramebufferSize.Y);
                frameStart.SetRasterState(new RasterizerState());
                Color frameClear = FrameClearColorForSwapchain(
                    Application.IsEditor,
                    Graphics.BackendDevice?.IsSwapchainSrgb ?? false);
                frameStart.ClearRenderTarget(ClearFlags.Color | ClearFlags.Depth | ClearFlags.Stencil, frameClear);
                Graphics.Submit(frameStart);
                if (XEngine.Runtime.Rendering.FrameDebugger.IsCapturing)
                    XEngine.Runtime.Rendering.FrameDebugger.EndGroup();
            }

            BeginRender();
            if (_captureOptions is not null && currentScene is not null)
                CaptureFrame(currentScene);
            else
                using (s_renderSceneMarker.Auto()) OnRender(currentScene);
            EndRender();

            if (XEngine.Runtime.Rendering.FrameDebugger.IsCapturing)
            {
                XEngine.Runtime.Rendering.FrameDebugger.BeginGroup("Pre-GUI");
                using var preGui = Graphics.GetCommandBuffer("Pre-GUI");
                preGui.SetRenderTarget(null);
                preGui.SetViewport(0, 0, (uint)Window.InternalWindow.FramebufferSize.X, (uint)Window.InternalWindow.FramebufferSize.Y);
                Graphics.Submit(preGui);
                XEngine.Runtime.Rendering.FrameDebugger.EndGroup();
            }

            // Sync Paper's logical resolution + DPI to the window each frame (skipped when deferred
            // on standalone mobile players with zero OnGui components, avoiding the 16 MiB font atlas).
            if (_paper == null && (!DeferPaperInitialization || SceneManager.AnySceneHasOnGui()))
                EnsurePaperInitialized();

            if (_paper != null && _paperRenderer != null)
            {
                using var guiTiming = s_guiMarker.Auto();
                PreparePaperFrame();
                // Same source as the layout above, and fixed for the whole frame. Resize events are not enough: Windows can
                // report the outer window size while the window is being created and correct it without another event.
                var framebufferSize = Window.InternalWindow.FramebufferSize;
                _paperRenderer.UpdateProjection(framebufferSize.X, framebufferSize.Y);
                _paperRenderer.SetRenderTarget(null);
                _paper.BeginFrame(delta, -1f); // negative = keep DisplayFramebufferScale set by PreparePaperFrame

                BeginGui(_paper);
                OnGui(currentScene, _paper);
                EndGui(_paper);
                _paper.EndFrame();
            }

            RenderTexture.UpdatePool();
            // Dispose any GPU resources that were replaced mid-frame (e.g.
            // grown instance buffers). This only ENQUEUES delete CBs; the render
            // thread is still draining this frame's queue. Because the deletes are
            // submitted after every draw that referenced the old handle, submit
            // order guarantees they execute last on the render thread.
            Graphics.FlushDeferredDisposes();

        }
        catch (InvalidOperationException e) when (RHI.GraphicsDeviceLossState.IsDeviceLoss(e))
        {
            Graphics.ReportDeviceLoss(e);
        }
        catch (Exception e)
        {
            Debug.LogError("An exception occurred during the Render loop:");
            Debug.LogError(e.ToString());
            throw;
        }
    }

    private void HandleGpuDeviceLoss(Exception error)
    {
        if (_gpuFaulted) return;
        _gpuFaulted = true;
        Application.IsPlaying = false;
        Debug.LogError($"GPU device lost. Rendering stopped for this host. {error.Message}");
        NotifyGpuDeviceLost(error);
        if (!Application.IsEditor)
        {
            Window.Stop();
            return;
        }

        try
        {
            if (Window.InternalWindow != null)
                Window.InternalWindow.Title = $"XEngine Editor - {Graphics.Device?.Backend} device lost (restart required)";
        }
        catch
        {
            // The native window may already be tearing down.
        }
    }

    private static void NotifyGpuDeviceLost(Exception exception)
    {
        try { OnGpuDeviceLost?.Invoke(exception); }
        catch { /* diagnostics only; never destabilize the device-loss handler */ }
    }

    private volatile bool _headlessQuitRequested;

    private void CaptureFrame(Scene scene)
    {
        CaptureOptions? options = _captureOptions;
        if (options is null || _captureFrameIndex >= options.Frames)
            return;

        // In linear projects, quantizing the captured frame to linear UNORM loses
        // most of the visible shadow tones before the PNG transfer function runs.
        bool srgbAttachment = QualitySettings.ColorSpace == ColorSpace.Linear &&
            Graphics.BackendDevice?.Backend is RHI.GraphicsBackend.WebGPU or RHI.GraphicsBackend.Vulkan;
        _captureTarget ??= new RenderTexture(options.Width, options.Height, true,
            [srgbAttachment ? TextureImageFormat.Color4bSrgb : TextureImageFormat.Color4b]);
        using (s_renderSceneMarker.Auto())
        {
            if (!scene.RenderCapture(_captureTarget, OnRender))
                return;
        }

        // Present the same colors the PNG records, without advancing camera history.
        using (var present = Graphics.GetCommandBuffer("Capture presentation"))
        {
            var backend = Graphics.BackendDevice?.Backend ?? RHI.GraphicsBackend.Null;
            // Hardware-sRGB attachments are already decoded on texture sampling.
            bool encoded = _captureTarget.MainTexture.Srgb &&
                !TextureSamplingMetadata.IsHardwareSrgb(_captureTarget.MainTexture.ImageFormat);
            bool swapchainSrgb = Graphics.BackendDevice?.IsSwapchainSrgb ?? false;
            var copy = RenderPipeline.GetBlitMaterial();
            copy.SetFloat("_FlipY", CommandBuffer.ResolveDefaultBlitFlipY(backend));
            copy.SetFloat("_DecodeSrgb", encoded && swapchainSrgb ? 1f : 0f);
            copy.SetFloat("_EncodeSrgb", !encoded && !swapchainSrgb ? 1f : 0f);
            copy.SetFloat("_ForceOpaqueAlpha", 1f);
            present.Blit(_captureTarget, null, copy);
            Graphics.Submit(present);
        }

        Graphics.FlushDeferredDisposes();
        // Execute the real simulation, replay, rendering, residency and temporal
        // history. Never read back, hash or write the disposable preroll frames.
        if (_captureWarmup > 0)
        {
            _captureWarmup--;
            return;
        }
        byte[] pixels = _capturePixels ??= new byte[options.Width * options.Height * 4];
        _captureTarget.MainTexture.GetData<byte>(pixels);
        // glGetTexImage and glReadPixels start at the bottom-left. Only normalize
        // the exported frame, never the render target used by later passes.
        if (Graphics.BackendDevice?.Backend is RHI.GraphicsBackend.OpenGL or RHI.GraphicsBackend.WebGL2)
            Texture2D.FlipRows(pixels, options.Width, options.Height);
        CaptureColorSpace.PrepareCapturedRgbInPlace(pixels, _captureTarget.MainTexture.Srgb ||
            TextureSamplingMetadata.IsHardwareSrgb(_captureTarget.MainTexture.ImageFormat));
        options.WriteFrame(_captureFrameIndex, pixels, ref _captureCompression);
        _captureFrameHashes.Add(CaptureColorSpace.PixelDigest(pixels));
        _captureFrameIndex++;
        if (_captureFrameIndex >= options.Frames)
        {
            if (_platformOwnsCaptureLoop)
                FinishCapture();
            else
                Window.Stop();
        }
    }

    private void FinishCapture()
    {
        WriteCaptureManifest();
        _captureTarget?.Dispose();
        _captureTarget = null;
        _capturePixels = null;
        _captureCompression?.Dispose();
        _captureCompression = null;
        _captureOptions = null;
        _captureInputReplay = null;
        _captureFrameTimes.Clear();
    }

    private void WriteCaptureManifest()
    {
        CaptureOptions? options = _captureOptions;
        if (options is null) return;
        options.RawFrameStream?.Flush();
        Directory.CreateDirectory(options.OutputDirectory);
        string manifestPath = Path.Combine(options.OutputDirectory, "capture.json");
        var manifest = new CaptureManifest(
            Width: options.Width,
            Height: options.Height,
            Fps: options.Fps,
            RequestedFrames: options.Frames,
            WarmupFrames: options.WarmupFrames,
            CapturedFrames: _captureFrameIndex,
            FrameHashes: _captureFrameHashes,
            RawRgbaStream: options.RawFrameStream != null,
            InputScript: options.InputScriptPath,
            InputScriptHash: TryHashFile(options.InputScriptPath),
            Seed: options.Seed,
            FixedDeltaSeconds: options.FixedDeltaSeconds,
            EngineVersion: typeof(Game).Assembly.GetName().Version?.ToString());
        File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, CaptureJsonContext.Default.CaptureManifest));
        if (!string.IsNullOrWhiteSpace(options.TelemetryPath))
        {
            string telemetryPath = Path.GetFullPath(options.TelemetryPath);
            string? telemetryDirectory = Path.GetDirectoryName(telemetryPath);
            if (telemetryDirectory is not null) Directory.CreateDirectory(telemetryDirectory);
            var telemetry = new CaptureTelemetry(
                Frames: _captureFrameIndex,
                FixedDeltaSeconds: options.FixedDeltaSeconds,
                CpuFrameTimeP95Ms: Percentile(_captureFrameTimes, 0.95),
                ManagedMemoryBytes: GC.GetTotalMemory(false),
                ProcessPrivateMemoryBytes: System.Diagnostics.Process.GetCurrentProcess().PrivateMemorySize64,
                Backend: Graphics.Device?.Capabilities.BackendName ?? "unknown",
                GpuFrameTimeMs: Graphics.LastGpuTimestampFrame?.DurationMs ?? 0,
                DrawCalls: RenderStats.Last.DrawCalls,
                Triangles: RenderStats.Last.Triangles,
                Width: options.Width,
                Height: options.Height);
            File.WriteAllText(telemetryPath, JsonSerializer.Serialize(telemetry, CaptureJsonContext.Default.CaptureTelemetry));
        }
    }

    private static string? TryHashFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string absolute = Path.GetFullPath(path);
        return File.Exists(absolute)
            ? Convert.ToHexString(PortableSha256.HashData(File.ReadAllBytes(absolute))).ToLowerInvariant()
            : null;
    }

    /// <summary>
    /// Runs the game without a window, graphics device or audio - only the simulation loop
    /// (gameplay, physics, scripts). Intended for dedicated servers and for headless build
    /// verification. The loop runs until <see cref="RequestHeadlessQuit"/> / Ctrl+C, or until the
    /// frame/time limit in <paramref name="options"/> is reached.
    /// </summary>
    public void RunHeadless(HeadlessRunOptions? options = null)
    {
        options ??= new HeadlessRunOptions();

        System.Threading.Thread.CurrentThread.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        System.Threading.Thread.CurrentThread.CurrentUICulture = System.Globalization.CultureInfo.InvariantCulture;

        // Headless loop runs on the main thread too; capture it for XTask frame scheduling.
        XTaskLoopHelper.Initialize(Environment.CurrentManagedThreadId);

        Application.IsPlaying = true;
        Application.IsHeadless = true;
        Application.RunInBackground = true;
        Application.ResetPlaySessionLifecycleState();
        ConfigureProfilerTelemetryFromCommandLine();

        // Registers built-in asset loaders (no GPU work happens until something resolves them).
        BuiltInAssets.Initialize();
        Initialize();

        if (!Application.IsEditor)
            Diagnostics.RuntimeCrashReporter.Install();

        Debug.LogSuccess("Headless initialization complete");

        _headlessQuitRequested = false;
        ConsoleCancelEventHandler cancelHandler = (_, e) => { e.Cancel = true; _headlessQuitRequested = true; };
        try { Console.CancelKeyPress += cancelHandler; } catch { /* no console in some hosts */ }

        InputReplay? inputReplay = options.InputScriptPath is null ? null : InputReplay.Load(options.InputScriptPath);
        inputReplay?.Reset();
        if (options.Seed is int seed)
        {
            XEngine.Vector.RNG.Shared.SetSeed(unchecked((ulong)(uint)seed));
            Environment.SetEnvironmentVariable("XENGINE_SEED", seed.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        void StopOnError(string _, DebugStackTrace? __, LogSeverity severity)
        {
            if (options.StopOnError && severity is LogSeverity.Error or LogSeverity.Exception)
                _headlessQuitRequested = true;
        }
        if (options.StopOnError) Debug.OnLog += StopOnError;

        // Fixed-step replays run as fast as possible, but still respect an explicit wall-clock limit.
        double targetFrameTime = options.TargetFps > 0 && options.FixedDeltaSeconds <= 0f
            ? 1.0 / options.TargetFps : 0;
        var runClock = options.MaxSeconds > 0 ? System.Diagnostics.Stopwatch.StartNew() : null;
        var frameTimes = options.TelemetryPath is null ? null : new List<double>();
        long frame = 0;

        try
        {
            while (!_headlessQuitRequested && (runClock == null || runClock.Elapsed.TotalSeconds < options.MaxSeconds))
            {
                // Pacing also needs the frame start when no telemetry file was requested.
                long frameStartTicks = frameTimes != null || targetFrameTime > 0
                    ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;

                if (options.FixedDeltaSeconds > 0f)
                    time.Update(options.FixedDeltaSeconds);
                else
                    time.Update();
                Time.TimeStack.Clear();
                Time.TimeStack.Push(time);

                inputReplay?.ApplyFrame(frame);
                Input.UpdateActions(Time.UnscaledDeltaTime);

                BeginUpdate();
                SimulationStep(Time.DeltaTime);
                EndUpdate();
                _profilerTelemetryPublisher?.TryPublish();

                if (frameTimes is not null)
                    frameTimes.Add((System.Diagnostics.Stopwatch.GetTimestamp() - frameStartTicks)
                        * 1000.0 / System.Diagnostics.Stopwatch.Frequency);

                frame++;
                if (options.MaxFrames > 0 && frame >= options.MaxFrames) break;

                // Throttle to the target tick rate so a server doesn't spin a core at 100%.
                if (targetFrameTime > 0)
                {
                    double remaining = targetFrameTime - System.Diagnostics.Stopwatch.GetElapsedTime(frameStartTicks).TotalSeconds;
                    if (runClock != null)
                        remaining = Math.Min(remaining, options.MaxSeconds - runClock.Elapsed.TotalSeconds);
                    int sleepMs = (int)Math.Ceiling(remaining * 1000);
                    if (sleepMs > 0) System.Threading.Thread.Sleep(sleepMs);
                }
            }
        }
        finally
        {
            try { Console.CancelKeyPress -= cancelHandler; } catch { }
            if (options.StopOnError) Debug.OnLog -= StopOnError;
            InputInjector.Reset();
            Application.NotifyQuitting();
            Closing();
            Scene.Unload();
            PlayerPrefs.SaveSilently();
            Diagnostics.DesktopMemoryMonitor.Shutdown();
            _profilerTelemetryPublisher?.Dispose();
            _profilerTelemetryPublisher = null;
            Application.IsHeadless = false;
            if (options.TelemetryPath is not null)
                WriteHeadlessTelemetry(options, frame, frameTimes ?? []);
        }
    }

    /// <summary>
    /// Consumes wall-clock time accumulated across a long synchronous editor operation (scene
    /// serialization on play-mode entry, script recompiles) so the NEXT simulation step doesn't
    /// inherit all of it as one giant <see cref="Time.DeltaTime"/> — first-frame teleports.
    /// </summary>
    public void ResetDeltaClock() => time.Update();

    /// <summary>Signals a running <see cref="RunHeadless"/> loop to exit after the current frame.</summary>
    public void RequestHeadlessQuit() => _headlessQuitRequested = true;

    private static void WriteHeadlessTelemetry(HeadlessRunOptions options, long frames, IReadOnlyList<double> frameTimes)
    {
        string path = Path.GetFullPath(options.TelemetryPath!);
        string? directory = Path.GetDirectoryName(path);
        if (directory is not null) Directory.CreateDirectory(directory);
        double p95 = frameTimes.Count == 0 ? 0 : Percentile(frameTimes, 0.95);
        var telemetry = new HeadlessTelemetry(
            Frames: frames,
            FixedDeltaSeconds: options.FixedDeltaSeconds,
            InputScript: options.InputScriptPath,
            InputScriptHash: TryHashFile(options.InputScriptPath),
            Seed: options.Seed,
            CpuFrameTimeP95Ms: p95,
            ManagedMemoryBytes: GC.GetTotalMemory(false),
            ProcessPrivateMemoryBytes: System.Diagnostics.Process.GetCurrentProcess().PrivateMemorySize64,
            Backend: "headless",
            GpuFrameTimeMs: 0,
            DrawCalls: 0,
            Triangles: 0,
            EngineVersion: typeof(Game).Assembly.GetName().Version?.ToString());
        File.WriteAllText(path, JsonSerializer.Serialize(telemetry, CaptureJsonContext.Default.HeadlessTelemetry));
    }

    private static double Percentile(IReadOnlyList<double> values, double percentile)
    {
        var sorted = new List<double>(values);
        sorted.Sort();
        int index = Math.Clamp((int)Math.Ceiling(sorted.Count * percentile) - 1, 0, sorted.Count - 1);
        return sorted[index];
    }

    private void ConfigureProfilerTelemetryFromCommandLine()
    {
        if (_profilerTelemetryPublisher == null
            && ProfilerTelemetryCommandLine.TryGetEndpoint(Environment.GetCommandLineArgs(), out IPEndPoint endpoint))
            _profilerTelemetryPublisher = new ProfilerTelemetryPublisher(endpoint);
    }

    /// <summary>
    /// Advances one simulation step: the fixed-update loop (when gameplay should run) followed by
    /// <see cref="OnUpdate"/>. Shared by the windowed and headless loops.
    /// </summary>
    private static readonly Profiling.ProfilerMarker s_fixedUpdateMarker = new(Profiling.ProfilerCategory.Scripts, "FixedUpdate");
    private static readonly Profiling.ProfilerMarker s_physicsStepMarker = new(Profiling.ProfilerCategory.Physics, "Physics.Step");
    private static readonly Profiling.ProfilerMarker s_audioMarker = new(Profiling.ProfilerCategory.Audio, "Audio.Update");
    private static readonly Profiling.ProfilerMarker s_updateMarker = new(Profiling.ProfilerCategory.Scripts, "Update");
    private static readonly Profiling.ProfilerMarker s_xtaskFixedMarker = new(Profiling.ProfilerCategory.Scripts, "XTask.FixedUpdate");
    private static readonly Profiling.ProfilerMarker s_xtaskUpdateMarker = new(Profiling.ProfilerCategory.Scripts, "XTask.Update");
    private static readonly Profiling.ProfilerMarker s_xtaskLateMarker = new(Profiling.ProfilerCategory.Scripts, "XTask.LateUpdate");
    private static readonly Profiling.ProfilerMarker s_xtaskEofMarker = new(Profiling.ProfilerCategory.Scripts, "XTask.EndOfFrame");
    private static readonly Profiling.ProfilerMarker s_frameTasksMarker = new(Profiling.ProfilerCategory.Loading, "Tasks & Assets");
    private static readonly Profiling.ProfilerMarker s_bundles = new(Profiling.ProfilerCategory.Loading, "Bundle scheduling");
    private static readonly Profiling.ProfilerMarker s_streaming = new(Profiling.ProfilerCategory.Loading, "Asset streaming");
    private static readonly Profiling.ProfilerMarker s_upload = new(Profiling.ProfilerCategory.Render, "Texture upload");
    private static readonly Profiling.ProfilerMarker s_scenes = new(Profiling.ProfilerCategory.Loading, "Scene loading");
    private static readonly Profiling.ProfilerMarker s_instances = new(Profiling.ProfilerCategory.Loading, "Object instantiation");
    private static readonly Profiling.ProfilerMarker s_warmup = new(Profiling.ProfilerCategory.Render, "Shader warmup");
    private static readonly Profiling.ProfilerMarker s_cache = new(Profiling.ProfilerCategory.Memory, "Asset cache eviction");
    private static readonly Profiling.ProfilerMarker s_destroyFlushMarker = new(Profiling.ProfilerCategory.Memory, "EngineObject.FlushDestroyed");
    private static readonly Profiling.ProfilerMarker s_renderMarker = new(Profiling.ProfilerCategory.Render, "Render frame");
    private static readonly Profiling.ProfilerMarker s_renderSceneMarker = new(Profiling.ProfilerCategory.Render, "Scene rendering");
    private static readonly Profiling.ProfilerMarker s_guiMarker = new(Profiling.ProfilerCategory.Gui, "GUI and frame cleanup");

    private readonly List<Scene> _sceneTickScratch = new(8);

    internal static long SimulationStartTicks { get; private set; }

    [HotPath]
    private void StepMultiSceneFixedUpdate()
    {
        SceneManager.CopyTickableScenes(_sceneTickScratch);
        int sceneCount = _sceneTickScratch.Count;
        if (sceneCount == 0) return;

        // 1. Run Start() across all scenes before physics / first FixedUpdate.
        for (int i = 0; i < sceneCount; i++)
        {
            Scene s = _sceneTickScratch[i];
            if (!s.IsDisposed) s.RunStartCallbacks();
        }

        // 2. Step shared default physics worlds ONCE across all managed scenes, then any local worlds.
        using (s_physicsStepMarker.Auto())
        {
            SceneManager.StepSharedPhysics();
            for (int i = 0; i < sceneCount; i++)
            {
                Scene s = _sceneTickScratch[i];
                if (!s.IsDisposed) s.StepLocalPhysicsOnly();
            }
        }

        // 3. Run FixedUpdate() and Flush() across all scenes.
        for (int i = 0; i < sceneCount; i++)
        {
            Scene s = _sceneTickScratch[i];
            if (!s.IsDisposed) s.RunFixedUpdateCallbacks();
        }

        for (int i = 0; i < sceneCount; i++)
        {
            Scene s = _sceneTickScratch[i];
            if (!s.IsDisposed) s.Flush();
        }

        _sceneTickScratch.Clear();
    }

    [HotPath]
    internal void SimulationStep(float delta)
    {
        long simulationStart = System.Diagnostics.Stopwatch.GetTimestamp();
        SimulationStartTicks = simulationStart;
        // Frame boundary for the marker collector: publish last frame's scopes, start recording this one.
        Profiling.ProfilerFrames.BeginFrame();

        // Gizmos describe the current simulation state, not the number of updates since the last
        // presentation. Retained editor surfaces may skip rendering for many updates, so clearing
        // only after a successful render lets icon commands grow without bound.
        Debug.ClearGizmos();

        // Fixed update loop only when gameplay should run
        fixedTimeAccumulator += delta;
        if (Application.ShouldRunGameplay)
        {
            Application.IsGameplayExecuting = true;
            using var fixedScope = s_fixedUpdateMarker.Auto();
            int count = 0;
            while (fixedTimeAccumulator >= Time.FixedDeltaTime && count++ < Time.MaxFixedIterations)
            {
                StepMultiSceneFixedUpdate();
                EcsLoopHooks.OnFixedUpdate?.Invoke(Time.FixedDeltaTime);
                using (s_xtaskFixedMarker.Auto()) XTaskLoopHelper.Tick(FrameTiming.FixedUpdate);
                fixedTimeAccumulator -= Time.FixedDeltaTime;
            }

            // If the iteration cap was hit there is still a backlog; discard it rather than replaying
            // it over the next frames (avoids post-hitch slow-motion and the spiral of death).
            if (fixedTimeAccumulator >= Time.FixedDeltaTime)
                fixedTimeAccumulator = 0f;

            Application.IsGameplayExecuting = false;
        }
        else
        {
            // Clamp accumulator to prevent burst when unpausing/starting play
            fixedTimeAccumulator = MathF.Min(fixedTimeAccumulator, Time.FixedDeltaTime);
        }

        // Publish what is left of the accumulator as the interpolation factor for this frame. It has to
        // be read after the fixed loop has drained: the leftover is precisely how far past the last
        // step the frame being presented sits. Clamped because the pause branch above can leave a full
        // step in the accumulator.
        Time.FixedAlpha = Time.FixedDeltaTime > 0f
            ? MathF.Min(fixedTimeAccumulator / Time.FixedDeltaTime, 1f)
            : 0f;

        // Pass the live current scene, not the frame-start capture: gameplay callbacks since then
        // (UI click -> Scene.Load) may have replaced it, and updating a disposed scene throws.
        using (s_updateMarker.Auto())
        {
            OnUpdate(Scene.Current);
            EcsLoopHooks.OnUpdate?.Invoke(delta);
        }

        using (s_frameTasksMarker.Auto())
        {
            // Pump the AssetBundles async-operation scheduler once per frame. Cheap when no packages are
            // active (early-out on empty queue); drives bundle/asset/manifest/download ops when there are.
            using (s_bundles.Auto()) XAssets.Tick();
            // Without asset workers this is the frame's budgeted loading pass.
            using (s_streaming.Auto()) AssetLoader.Tick();
            using (s_upload.Auto()) TextureUpload.Tick();
            using (s_scenes.Auto()) SceneLoadOperation.Tick(simulationStart);
            using (s_instances.Auto()) AsyncInstantiateOperation.Tick(simulationStart);
            using (s_warmup.Auto()) ShaderWarmup.Tick();
            using (s_cache.Auto()) AssetDatabase.Current?.TickCacheBudget();

            // Pump the frame-driven XTask scheduler. Update runs immediately after scene+asset updates;
            // LateUpdate follows it (v1 note: Scene.Update bundles Start/Update/LateUpdate together, so
            // LateUpdate here fires right after Update rather than strictly between component Update and
            // LateUpdate — acceptable for coroutine use); EndOfFrame runs last, before presentation.
            using (s_xtaskUpdateMarker.Auto()) XTaskLoopHelper.Tick(FrameTiming.Update);
            EcsLoopHooks.OnLateUpdate?.Invoke(delta);
            using (s_xtaskLateMarker.Auto()) XTaskLoopHelper.Tick(FrameTiming.LateUpdate);
            using (s_xtaskEofMarker.Auto()) XTaskLoopHelper.Tick(FrameTiming.EndOfFrame);
        }

        // Consume step request re-pause after one frame
        if (Application.StepRequested)
        {
            Application.StepRequested = false;
            Application.IsPaused = true;
        }

        // Deferred EngineObject.Destroy(): dispose queued objects at the true end of the frame,
        // after every update/late-update/gui pass could have queued more.
        using (s_destroyFlushMarker.Auto())
            EngineObject.FlushDestroyed();

        // Low-frequency (1 Hz) zero-alloc desktop memory-pressure check.
        Diagnostics.DesktopMemoryMonitor.Poll();
    }

    public virtual void Initialize() { }

    public virtual void BeginUpdate() { }
    public virtual void EndUpdate() { }
    public virtual void BeginRender() { }
    public virtual void EndRender() { }
    public virtual void BeginGui(Paper paper) { }
    public virtual void EndGui(Paper paper) { }

    /// <summary>
    /// Lets hosts with retained UI skip a graphics frame when no repaint is needed. The default
    /// preserves the normal game loop and renders every tick.
    /// </summary>
    protected virtual bool ShouldRenderFrame() => true;

    /// <summary>Called during update. Override to control scene update/gizmo behavior.</summary>
    public virtual void OnUpdate(Scene? scene)
    {
        if (SceneManager.HasAnyManagedScenes())
        {
            SceneManager.UpdateAll(DrawGizmos);
            return;
        }
        scene?.Update();
        if (DrawGizmos)
            scene?.DrawGizmos();
    }

    /// <summary>Called during render. Override to control scene rendering.</summary>
    public virtual void OnRender(Scene? scene)
    {
        bool scoped = !Application.IsEditor && Rendering.FrameDebugger.IsEnabled;
        if (scoped) Rendering.FrameDebugger.BeginTargetScope(Rendering.FrameDebuggerScopeKind.GameView);
        try
        {
            if (SceneManager.HasAnyManagedScenes())
            {
                SceneManager.RenderAll();
                return;
            }
            scene?.Render();
        }
        finally
        {
            if (scoped) Rendering.FrameDebugger.EndTargetScope();
        }
    }

    /// <summary>Called during GUI phase. Override to control scene GUI rendering.</summary>
    public bool ShowFpsOverlay { get; set; }
    private long _fpsSampleStart;
    private int _fpsSampleFrames;
    private string _fpsLabel = "fps:0";

    private void DrawFpsOverlay(Paper paper)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_fpsSampleStart == 0) _fpsSampleStart = now;
        _fpsSampleFrames++;
        double seconds = (now - _fpsSampleStart) / (double)System.Diagnostics.Stopwatch.Frequency;
        if (seconds >= 1)
        {
            int fps = (int)Math.Round(_fpsSampleFrames / seconds);
            _fpsLabel = "fps:" + fps.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var stats = RenderStats.Last;
#if XENGINE_HARMONYOS
            if (Graphics.BackendDevice is Backends.Vulkan.VulkanGraphicsDevice vk)
            {
                Debug.Log($"[PlayerWaits] fenceMs={vk.LastFrameFenceWaitMs:F1} acquireMs={vk.LastSwapchainAcquireMs:F1}");
                if (vk.TryGetCompletedGpuTimestampFrame(out var gpuFrame))
                    Debug.Log($"[PlayerGpu] gpuFrameMs={gpuFrame.DurationMs:F1} pipelines={vk.PipelineCreateCount} hits={vk.PipelineCacheHitCount}");
            }
            Debug.Log($"[PlayerPhases] updateMs={Window.LastUpdateMs:F1} renderMs={Window.LastRenderMs:F1} beginMs={Platforms.HarmonyOS.HarmonyOSPlatformHost.LastBeginFrameMs:F1} endMs={Platforms.HarmonyOS.HarmonyOSPlatformHost.LastEndFrameMs:F1}");
#endif
            Debug.Log($"[PlayerFps] fps={fps} draw={stats.DrawCalls} triangles={stats.Triangles} frameMs={stats.FrameTimeMs:F1} colorMs={stats.ColorPassMs:F1} shadowMs={stats.ShadowPassMs:F1} postMs={stats.PostFxMs:F1} uiMs={stats.UIPassCpuMs:F1} managedMB={GC.GetTotalMemory(false) / 1048576}");
            _fpsSampleFrames = 0;
            _fpsSampleStart = now;
        }
        paper.Box("player_debug_fps").PositionType(PositionType.SelfDirected)
            .Position(62, 62).Size(140, 36).IsNotInteractable()
            .Text(_fpsLabel, FontAsset.LoadDefault().FontFile).FontSize(24)
            .TextColor(Color.White).BackgroundColor(new Color(0, 0, 0, .65f));
    }

    public virtual void OnGui(Scene? scene, Paper paper)
    {
        if (SceneManager.HasAnyManagedScenes())
            SceneManager.OnGuiAll(paper);
        else
            scene?.OnGui(paper);
        if (ShowFpsOverlay) DrawFpsOverlay(paper);
    }

    public virtual void Resize(int width, int height) { }
    public virtual void Closing() { }

    /// <summary>
    /// Called each frame right before <c>Paper.BeginFrame</c>. Sets Paper's logical resolution
    /// to the window's logical size (OS points) and <c>DisplayFramebufferScale</c> to
    /// <see cref="Window.ContentScale"/>. Quill's <c>TransformPoint</c> multiplies every vertex
    /// by <c>DisplayFramebufferScale</c>, so vertices span <c>[0, winSize × cs]</c> =
    /// <c>[0, fbSize]</c>, exactly matching the orthographic projection set up by
    /// <see cref="PaperRenderer.UpdateProjection"/>.
    /// <para>
    /// A widget declared <c>Width(100)</c> occupies 100 logical points = 100 physical pixels at
    /// 1× DPI and 200 physical pixels at 2× (Retina) DPI the same physical size on screen
    /// regardless of display density, with higher pixel quality on HiDPI displays.
    /// </para>
    /// </summary>
    protected virtual void PreparePaperFrame()
    {
        if (_paper == null) return;
        var fbSize = Window.InternalWindow.FramebufferSize;
        float cs = Math.Max(0.01f, Window.ContentScale);
        // resolution × cs = fbSize, so vertices always span exactly [0, fbSize].
        // Using fbSize (not winSize) handles DPI-unaware Windows where winSize == fbSize
        // but glfwGetWindowContentScale still returns the system DPI factor (e.g. 1.25).
        _paper.SetResolution(fbSize.X / cs, fbSize.Y / cs);
        _paper.DisplayFramebufferScale = new Float2(cs, cs);
    }

    protected virtual Float2 GetPaperMousePosition()
    {
        var p = Input.WindowMousePosition;
        var fb = Window.InternalWindow.FramebufferSize;
        var win = Window.InternalWindow.Size;
        float cs = Math.Max(0.01f, Window.ContentScale);
        // Mouse is in winSize coords; paper space is [0, fbSize/cs].
        // csFbWin converts winSize → fbSize; dividing by cs then lands in paper space.
        // On macOS cs == csFbWin so the ratio is 1. On DPI-unaware Windows csFbWin == 1
        // and cs is the system DPI, so we divide mouse by cs.
        float csFbWin = win.X > 0 ? (float)fb.X / win.X : 1f;
        return new Float2(p.X * csFbWin / cs, p.Y * csFbWin / cs);
    }

    /// <summary>Whether this game surface should receive the current mouse pointer input.</summary>
    /// <remarks>Editor multi-window hosts override this to keep an overlapped native child surface
    /// from also updating the primary surface's hover state.</remarks>
    protected virtual bool ShouldRoutePointerInput() => true;

    private void UpdatePaperInput()
    {
        if (_paper == null) return;
        // Mouse position in Paper-logical space.
        bool routePointer = ShouldRoutePointerInput();
        Float2 mousePos = routePointer ? GetPaperMousePosition() : new Float2(-1f, -1f);
        _paper.SetPointerState(PaperMouseBtn.Unknown, (float)mousePos.X, (float)mousePos.Y, false, true);

        if (routePointer)
        {
            if (Input.GetMouseButtonDown(0))
                _paper.SetPointerState(PaperMouseBtn.Left, (float)mousePos.X, (float)mousePos.Y, true, false);
            if (Input.GetMouseButtonUp(0))
                _paper.SetPointerState(PaperMouseBtn.Left, (float)mousePos.X, (float)mousePos.Y, false, false);

            if (Input.GetMouseButtonDown(1))
                _paper.SetPointerState(PaperMouseBtn.Right, (float)mousePos.X, (float)mousePos.Y, true, false);
            if (Input.GetMouseButtonUp(1))
                _paper.SetPointerState(PaperMouseBtn.Right, (float)mousePos.X, (float)mousePos.Y, false, false);

            if (Input.GetMouseButtonDown(2))
                _paper.SetPointerState(PaperMouseBtn.Middle, (float)mousePos.X, (float)mousePos.Y, true, false);
            if (Input.GetMouseButtonUp(2))
                _paper.SetPointerState(PaperMouseBtn.Middle, (float)mousePos.X, (float)mousePos.Y, false, false);
        }
        else
        {
            // Clear any primary-surface press/drag when the pointer enters a detached child.
            _paper.SetPointerState(PaperMouseBtn.Left, (float)mousePos.X, (float)mousePos.Y, false, false);
            _paper.SetPointerState(PaperMouseBtn.Middle, (float)mousePos.X, (float)mousePos.Y, false, false);
            _paper.SetPointerState(PaperMouseBtn.Right, (float)mousePos.X, (float)mousePos.Y, false, false);
        }

        // Handle mouse wheel
        if (routePointer)
        {
            float wheelDelta = Input.MouseWheelDelta;
            if (wheelDelta != 0)
                _paper.SetPointerWheel(wheelDelta, Input.Current.IsMouseWheelPrecise);
        }

        // Handle keyboard input. InputString is read non-destructively, so the GameObject UI (and any
        // user UI) still sees the same characters this frame.
        foreach (char ch in Input.InputString)
            _paper.AddInputCharacter(ch);

        // Handle key states. On touch/browser hosts with no keyboard activity this frame,
        // skip the 123-key scan to save ~250 calls per frame.
        if (Input.Current is Platforms.Browser.BrowserInputHandler browserInput && !browserInput.HasKeyActivityThisFrame)
            return;

        foreach ((KeyCode key, PaperKey paperKey) in s_paperKeyMap)
            HandleKey(key, paperKey);
    }

    private static readonly (KeyCode Key, PaperKey Paper)[] s_paperKeyMap = BuildPaperKeyMap();

    private static (KeyCode, PaperKey)[] BuildPaperKeyMap()
    {
        var map = new List<(KeyCode, PaperKey)>(160);
        // Paper's key enum shares almost all names with KeyCode; parse once, map the rest manually.
        foreach (KeyCode k in Enum.GetValues<KeyCode>())
            if (k != KeyCode.Unknown && Enum.TryParse(k.ToString(), out PaperKey paperKey))
                map.Add((k, paperKey));

        map.Add((KeyCode.Equal, PaperKey.Equals));
        map.Add((KeyCode.BackSlash, PaperKey.Backslash));
        map.Add((KeyCode.GraveAccent, PaperKey.Grave));
        map.Add((KeyCode.KeypadEqual, PaperKey.KeypadEquals));

        map.Add((KeyCode.Number0, PaperKey.Num0));
        map.Add((KeyCode.Number1, PaperKey.Num1));
        map.Add((KeyCode.Number2, PaperKey.Num2));
        map.Add((KeyCode.Number3, PaperKey.Num3));
        map.Add((KeyCode.Number4, PaperKey.Num4));
        map.Add((KeyCode.Number5, PaperKey.Num5));
        map.Add((KeyCode.Number6, PaperKey.Num6));
        map.Add((KeyCode.Number7, PaperKey.Num7));
        map.Add((KeyCode.Number8, PaperKey.Num8));
        map.Add((KeyCode.Number9, PaperKey.Num9));

        map.Add((KeyCode.KeypadSubtract, PaperKey.KeypadMinus));
        map.Add((KeyCode.KeypadAdd, PaperKey.KeypadPlus));

        map.Add((KeyCode.LeftBracket, PaperKey.LeftBracket));
        map.Add((KeyCode.RightBracket, PaperKey.RightBracket));
        map.Add((KeyCode.ShiftLeft, PaperKey.LeftShift));
        map.Add((KeyCode.ShiftRight, PaperKey.RightShift));
        map.Add((KeyCode.AltLeft, PaperKey.LeftAlt));
        map.Add((KeyCode.AltRight, PaperKey.RightAlt));
        map.Add((KeyCode.ControlLeft, PaperKey.LeftControl));
        map.Add((KeyCode.ControlRight, PaperKey.RightControl));
        map.Add((KeyCode.SuperLeft, PaperKey.LeftSuper));
        map.Add((KeyCode.SuperRight, PaperKey.RightSuper));
        return map.ToArray();
    }

    void HandleKey(KeyCode silkKey, PaperKey paperKey)
    {
        if (Input.GetKeyDown(silkKey))
            _paper.SetKeyState(paperKey, true);
        else if (Input.GetKeyUp(silkKey))
            _paper.SetKeyState(paperKey, false);
    }

    /// <summary>Reset the fixed-update accumulator. Call when entering play mode to prevent a burst.</summary>
    protected void ResetFixedTimeAccumulator()
    {
        fixedTimeAccumulator = 0f;
        Time.FixedAlpha = 0f;
    }


    internal static Action? HeadlessExitRequested;

    public static void Quit() => Application.Quit();
}

/// <summary>
/// Options for <see cref="Game.RunHeadless"/>.
/// </summary>
public sealed class HeadlessRunOptions
{
    /// <summary>Stop after this many frames. 0 = run until quit (server mode).</summary>
    public long MaxFrames = 0;

    /// <summary>Stop after this many seconds of wall-clock time. 0 = no time limit.</summary>
    public double MaxSeconds = 0;

    /// <summary>Tick rate to throttle the loop to. 0 = run as fast as possible.</summary>
    public int TargetFps = 60;

    /// <summary>Explicit simulation delta in seconds. 0 = use wall-clock time.</summary>
    public float FixedDeltaSeconds = 0f;

    /// <summary>Optional JSON input replay script applied at deterministic frame boundaries.</summary>
    public string? InputScriptPath;

    /// <summary>Seed supplied to deterministic gameplay code through the process environment.</summary>
    public int? Seed;

    /// <summary>Optional JSON telemetry output path for acceptance evidence.</summary>
    public string? TelemetryPath;

    /// <summary>Stops the run after the first Error or Exception log.</summary>
    public bool StopOnError;
}

/// <summary>Deterministic windowed capture settings for a built player.</summary>
public sealed class CaptureOptions
{
    public string Title = "XEngine Capture";
    public int Width = 1280;
    public int Height = 720;
    public int Fps = 30;
    public int Frames = 90;
    /// <summary>Additional simulation and render frames before file zero. Replay
    /// frame indices include this lead-in. Frames counts only the saved images.</summary>
    public int WarmupFrames;
    public string OutputDirectory = "capture";
    /// <summary>
    /// Optional caller-owned stream for tightly packed, top-down RGBA8 frames in
    /// display order, without headers or warmup frames. Replaces PNG files only.
    /// Writes apply backpressure and finish before the next simulation step.
    /// The caller keeps the stream open through capture and disposes it after.
    /// </summary>
    public Stream? RawFrameStream;
    internal void WriteFrame(int index, byte[] pixels, ref MemoryStream? compression)
    {
        if (pixels.Length != checked(Width * Height * 4))
            throw new ArgumentException("Expected one complete RGBA8 frame.", nameof(pixels));
        if (RawFrameStream is { } output)
        {
            output.Write(pixels, 0, pixels.Length);
            return;
        }
        string directory = Path.GetFullPath(OutputDirectory);
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, $"frame-{index:000000}.png");
        PngEncoder.Write(path, pixels, Width, Height, compression ??= new MemoryStream());
    }
    public float FixedDeltaSeconds = 1f / 30f;
    public string? InputScriptPath;
    public int? Seed;
    public string? TelemetryPath;
}

/// <summary>
/// Clipboard handler that bridges Paper's clipboard interface to XEngine's Input system.
/// </summary>
internal class RuntimeClipboardHandler : PaperUI.IClipboardHandler
{
    public string GetClipboardText() => Input.Clipboard ?? "";
    public void SetClipboardText(string text) => Input.Clipboard = text;
}

/// <summary>
/// Zero-overhead optional frame-loop hooks for installed DOTS/ECS packages.
/// Ordinary projects without DOTS pay only three static null-checks per frame
/// (0 B allocation, no ECS assembly loaded).
/// </summary>
public static class EcsLoopHooks
{
    /// <summary>Invoked on each fixed simulation step with <see cref="Time.FixedDeltaTime"/>.</summary>
    public static Action<float>? OnFixedUpdate;

    /// <summary>Invoked once per frame after scene <c>OnUpdate</c> with frame delta time.</summary>
    public static Action<float>? OnUpdate;

    /// <summary>Invoked once per frame before <see cref="FrameTiming.LateUpdate"/> (ideal for frame-allocator rewind &amp; presentation extraction).</summary>
    public static Action<float>? OnLateUpdate;
}
