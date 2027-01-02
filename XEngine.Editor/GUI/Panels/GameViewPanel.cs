using System;
using System.Collections.Generic;

using XEngine.Async;
using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Theming;
using XEngine.Editor.UI;
using XEngine.Editor.UI.Rendering;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Rosetta;
using XEngine.Runtime;
using XEngine.Runtime.GUI;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;
using XEngine.Vector.Spatial;

using Color = System.Drawing.Color;
// Aliased to avoid clashing with XEngine.PaperUI types used elsewhere in this file.
using RuntimeEventSystem = XEngine.Runtime.UI.EventSystem;

namespace XEngine.Editor.GUI.Panels;

public partial class GameViewPanel : DockPanel, IScriptReloadCleanup
{
    [MenuItem("Window/General/Game", priority: 1)]
    static void Open() => EditorApplication.Instance?.OpenPanel(typeof(GameViewPanel));

    /// <summary>★ runtime_screenshot — the most recently opened GameViewPanel instance (null when none
    /// open). Tracked so the in-process MCP screenshot tool can find the active render target without
    /// walking the DockSpace.</summary>
    public static GameViewPanel? ActiveInstance { get; private set; }
    private static long s_lastPaintedFrame = long.MinValue;

    /// <summary>True only when GameView is actively visible and painted this or the previous frame
    /// (false when GameView is tabbed behind SceneView).</summary>
    internal static bool IsPaintedRecently =>
        ActiveInstance != null && (Time.FrameCount - s_lastPaintedFrame) <= 1;

    /// <summary>True when the active Game view has Gizmos toggled on.</summary>
    internal static bool AnyShowsGizmos => ActiveInstance?._showGizmos == true;

    /// <summary>Number of complete GameView frames rendered by this view.</summary>
    public long RenderedFrameCount { get; private set; }

    /// <summary>Request a fresh camera frame after an external or paused simulation change.</summary>
    public void RequestRender() => _renderSchedule.Invalidate();

    /// <summary>Current Game View color target (Frame Debugger preview).</summary>
    internal RenderTexture? RenderTarget => _rt;

    /// <summary>
    /// Returns the dimensions and sampling mode used by the visible Game View preview.
    /// <para>
    /// <see cref="TryCapture"/> reads the render target directly, so its dimensions describe the
    /// camera image and not the possibly scaled image shown inside the dock.  Keeping both values
    /// available lets runtime diagnostics distinguish a low resolution camera target from an
    /// auto-fit preview (the latter is expected to use linear filtering below 1x, just like Unity).
    /// </para>
    /// </summary>
    public GameViewDisplayDiagnostics GetDisplayDiagnostics()
    {
        RenderTexture? target = _rt;
        bool hasTarget = target is { IsDisposed: false };
        (TextureMin min, TextureMag mag) = hasTarget
            ? DisplayTextureSampling(_zoom)
            : (TextureMin.Linear, TextureMag.Linear);
        float displayWidth = hasTarget ? (float)_displayAbsRect.Size.X : 0f;
        float displayHeight = hasTarget ? (float)_displayAbsRect.Size.Y : 0f;
        return new GameViewDisplayDiagnostics(
            HasRenderTarget: hasTarget,
            RenderTargetWidth: hasTarget ? (int)target!.Width : 0,
            RenderTargetHeight: hasTarget ? (int)target!.Height : 0,
            DisplayWidth: MathF.Max(0f, displayWidth),
            DisplayHeight: MathF.Max(0f, displayHeight),
            Scale: hasTarget && float.IsFinite(_zoom) ? _zoom : 0f,
            MinFilter: min.ToString(),
            MagFilter: mag.ToString());
    }

    public override string Title => Loc.Get("panel.game");
    public override string Icon => EditorIconBindings.PanelGame;

    private RenderTexture? _rt;

    // XENGINE_PLAY_CAPTURE_DIR periodic capture (see the draw-site comment).
    private static readonly string? _captureDir = Environment.GetEnvironmentVariable("XENGINE_PLAY_CAPTURE_DIR");
    private static readonly System.Diagnostics.Stopwatch? _playCapture = _captureDir != null ? System.Diagnostics.Stopwatch.StartNew() : null;
    private static long _lastCaptureMs;
    internal const int CaptureWidth = 1280;
    internal const int CaptureHeight = 720;
    internal static int CapturePanelHeight => CaptureHeight + (int)MathF.Ceiling(ToolbarHeight);
    private static bool IsPanelCapture => Program.PanelScreenshotType == typeof(GameViewPanel).FullName;
    internal static bool CaptureRequested => _captureDir != null || IsPanelCapture;

    /// <summary>Frozen final image of the Frame Debugger's capture frame — restored into
    /// <see cref="_rt"/> every replay frame so this view keeps the finished picture while
    /// the debugger panel previews the truncated per-event state.</summary>
    private RenderTexture? _fdFinalFrame;

    private int _pendingRtWidth;
    private int _pendingRtHeight;
    private double _pendingRtSince;
    // Free Aspect follows the dock's logical panel size. On a scaled desktop that can create a
    // 1091x549 render target even while the host surface is 1920x1080, then enlarge it again for
    // display. Keep a fixed Full HD target and preserve the saved indices of other presets.
    private const int DefaultResolutionIndex = 7; // Full HD (1920x1080)
    private int _resolutionIndex = DefaultResolutionIndex;
    private bool _showStats;
    private bool _warnIfNoCameras = true;
    private bool _clearEveryFrameInEditMode = true;
    private bool _targetContainsFrame;
    private bool _hadCameras;
    private string? _noCameraDisplayName;
    private string? _noCameraWarning;
    private string? _noCameraText;
    private RenderStats.Frame _gameStats; // snapshot from last game render (persists when paused)
    private bool _gpuFaulted;
    private string? _gpuFaultMessage;
    private Rect _displayAbsRect; // rendered game-image rect in paper coords
    private Rect _gameAreaAbsRect; // full Game View drawing area, cached for zoom/pan input routing

    // Fixed Game resolutions are the editor's visual acceptance surface. Prefer 1:1 pixels
    // there so a small host dock does not silently turn the whole frame into a Linear preview.
    // Free/aspect and simulator modes retain their fit behavior.
    private bool PreferNativePreviewScale
        => _viewMode == GameViewMode.Game
            && !GameViewViewportNavigation.IsAspectBasedResolution(CurrentResolution.w, CurrentResolution.h);

    // Toolbar state (see GameViewPanel.Toolbar.cs).
    private GameViewMode _viewMode = GameViewMode.Game;
    private int _displayIndex;          // 0-based; matches Camera.TargetDisplay
    private float _zoom;               // Unity Game View scale in target pixels per point
    private Float2 _viewPan;            // panel-local viewport offset; zero keeps the image centered
    private bool _showGizmos;
    private int _deviceIndex;           // index into GameViewDevices.All
    private bool _landscape;
    private ScreenOrientation _simOrientation = ScreenOrientation.Portrait;
    private bool _showSafeArea = true;
    private bool _ownsSimulatedDisplay;
    private float _effectiveScale = 1f; // absolute Game View scale shown beside the slider

    internal ScreenOrientation ResolvedSimulatorOrientation =>
        _simOrientation != ScreenOrientation.Unknown
            ? _simOrientation
            : (_landscape ? ScreenOrientation.LandscapeLeft : ScreenOrientation.Portrait);

    internal void SetSimulatorOrientation(ScreenOrientation orientation)
    {
        if (orientation == ScreenOrientation.Unknown || orientation == ScreenOrientation.AutoRotation)
            orientation = ScreenOrientation.Portrait;
        _simOrientation = orientation;
        _landscape = GameViewDevice.IsLandscape(orientation);
        InvalidateRT();
    }

    internal void CycleSimulatorOrientation()
    {
        ScreenOrientation next = ResolvedSimulatorOrientation switch
        {
            ScreenOrientation.Portrait => ScreenOrientation.LandscapeLeft,
            ScreenOrientation.LandscapeLeft => ScreenOrientation.LandscapeRight,
            _ => ScreenOrientation.Portrait,
        };
        SetSimulatorOrientation(next);
    }

    /// <summary>Configures Simulator mode, device preset, orientation, and safe-area guide (used by tests and captures).</summary>
    internal void ConfigureSimulator(int deviceIndex, ScreenOrientation orientation, bool showSafeArea = true)
    {
        _viewMode = GameViewMode.Simulator;
        _deviceIndex = Math.Clamp(deviceIndex, 0, GameViewDevices.All.Length - 1);
        _showSafeArea = showSafeArea;
        SetSimulatorOrientation(orientation);
    }

    private void SyncSimulatedDisplay(int rtW, int rtH, out GameViewDevice? device, out SimulatedDisplayMetrics metrics)
    {
        if (_viewMode == GameViewMode.Simulator)
        {
            device = GameViewDevices.All[Math.Clamp(_deviceIndex, 0, GameViewDevices.All.Length - 1)];
            ScreenOrientation orientation = ResolvedSimulatorOrientation;
            metrics = device.ComputeSafeAreaMetrics(orientation, rtW, rtH);
            Screen.SetSimulatedDisplay(
                new Float2(rtW, rtH),
                metrics.Insets,
                metrics.CutoutsBottomUp,
                orientation,
                metrics.Dpi);
            _ownsSimulatedDisplay = true;
            return;
        }

        device = null;
        metrics = default;
        if (_ownsSimulatedDisplay)
        {
            _ownsSimulatedDisplay = false;
            Screen.ClearSimulatedDisplay();
        }
    }

    private readonly GameViewRenderSchedule _renderSchedule = new();
    private readonly GameViewCaptureRequestQueue<(byte[] rgba, int width, int height)?> _captureRequests = new();

    internal GameViewCaptureRequest<(byte[] rgba, int width, int height)?> CaptureNextRenderedFrame()
    {
        GameViewCaptureRequest<(byte[] rgba, int width, int height)?> capture = _captureRequests.Request();
        RequestRender();
        return capture;
    }

    internal void CancelCaptureRequest(GameViewCaptureRequest<(byte[] rgba, int width, int height)?> capture)
        => _captureRequests.Cancel(capture);

    // Separate Paper instance for in-game UI
    private PaperRenderer? _gamePaperRenderer;
    private Paper? _gamePaper;

    /// <summary>Highest <see cref="Camera.TargetDisplay"/> the display picker offers.</summary>
    private const int MaxDisplays = 8;

    private static float ToolbarHeight => EditorTheme.GameViewChrome.ToolbarHeight;
    private UiPaperSubtreeRegion? _toolbarPaint;
    private Paper? _paintRegionPaper;
    private readonly UiMemoryBudget _paintGeometryBudget = new(4 * 1024 * 1024);
    private readonly UiMemoryBudget _paintAtlasBudget = new(8 * 1024 * 1024);
    private ulong _toolbarPaintKey;
    private bool _toolbarPointerOver;
    internal long ToolbarRegionCaptures => _toolbarPaint?.CaptureCount ?? -1;

    private static readonly (string name, int w, int h)[] Resolutions =
    {
        ("Free Aspect", 0, 0),
        ("16:9", -16, -9),
        ("16:10", -16, -10),
        ("4:3", -4, -3),
        ("5:4", -5, -4),
        ("21:9", -21, -9),
        ("1:1", -1, -1),
        ("Full HD (1920x1080)", 1920, 1080),
        ("QHD (2560x1440)", 2560, 1440),
        ("HD (1280x720)", 1280, 720),
        ("qHD (960x540)", 960, 540),
        ("SVGA (800x600)", 800, 600),
        ("VGA (640x480)", 640, 480),
    };

    // User-added fixed resolutions; indexed after the built-ins (_resolutionIndex >= Resolutions.Length).
    private readonly List<(string name, int w, int h)> _customResolutions = new();

    private (string name, int w, int h) CurrentResolution
    {
        get
        {
            if (_resolutionIndex < Resolutions.Length) return Resolutions[_resolutionIndex];
            int custom = _resolutionIndex - Resolutions.Length;
            return custom < _customResolutions.Count ? _customResolutions[custom] : Resolutions[0];
        }
    }

    public override void OnGUI(Paper paper, float width, float height)
    {
        var font = EditorTheme.DefaultFont;
        if (font == null) return;

        if (GameViewViewportNavigation.ForceLowResolutionAspectRatios(paper.DpiScale)
            && !_lowResolutionForAspectRatios)
        {
            _lowResolutionForAspectRatios = true;
            if (_viewMode == GameViewMode.Game
                && GameViewViewportNavigation.IsAspectBasedResolution(CurrentResolution.w, CurrentResolution.h))
                InvalidateRT();
        }

        float viewHeight = MathF.Max(1f, height - ToolbarHeight);
        Float2 scaleTargetPixels = CurrentScaleTargetPixels(width, viewHeight, paper.DpiScale);
        UpdateViewportScaleRange(scaleTargetPixels, new Float2(width, viewHeight), paper.DpiScale);

        using (paper.Column("gv_root").Size(width, height).Enter())
        {
            if (_gpuFaulted)
            {
                paper.Box("gv_gpu_fault").Size(width, height)
                    .BackgroundColor(EditorTheme.Neutral100)
                    .Text(_gpuFaultMessage ?? "Game View GPU device lost", font)
                    .TextColor(EditorTheme.Red400)
                    .Alignment(TextAlignment.MiddleCenter);
                return;
            }

            using (EditorProfiler.BeginCpuScope("GameChrome"))
                DrawToolbar(paper, font, width, ToolbarHeight);

            try
            {
                DrawGameView(paper, font, width, viewHeight);
            }
            catch (InvalidOperationException exception) when (
                Runtime.RHI.GraphicsDeviceLossState.IsDeviceLoss(exception))
            {
                _gpuFaulted = true;
                _gpuFaultMessage = "Game View GPU device lost. Restart the editor to recover.";
                Runtime.Debug.LogError("Game View stopped after GPU device loss: " + exception.Message);
            }
        }
    }

    private Float2 CurrentScaleTargetPixels(float width, float height, float backingScale)
    {
        if (_viewMode == GameViewMode.Simulator)
            return GameViewDevices.All[_deviceIndex].BodySize(_landscape);
        if (_rt is { IsDisposed: false })
            return new Float2(_rt.Width, _rt.Height);
        (int renderWidth, int renderHeight) = ResolveGameRenderSize(width, height, backingScale);
        return new Float2(renderWidth, renderHeight);
    }

    public override float HeaderWidth => 28f;
    public override void OnHeaderContent(Paper paper, float width, float height)
    {
        EditorGUI.HeaderIconButton(paper, "gv_hdr_settings", EditorIcons.Gear, () =>
            Origami.ContextMenu((float)paper.PointerPos.X, (float)paper.PointerPos.Y, b =>
            {
                b.Header(Loc.Get("panel.game"));
                b.Submenu(Loc.Get("game.resolution"), menu => BuildResolutionMenu(menu, paper.DpiScale), EditorIcons.Expand);
                b.Toggle(Loc.Get("game.show_stats"), () => _showStats = !_showStats, () => _showStats);
                b.Toggle(Loc.Get("game.gizmos"), ToggleGizmos, () => _showGizmos);
                b.Toggle(Loc.Get("game.warn_no_cameras"), () => _warnIfNoCameras = !_warnIfNoCameras, () => _warnIfNoCameras);
                b.Toggle(Loc.Get("game.clear_edit_mode"), () => _clearEveryFrameInEditMode = !_clearEveryFrameInEditMode, () => _clearEveryFrameInEditMode);
                b.Separator();
                b.Item(Loc.Get("game.reset_view"), () =>
                {
                    _wheelZoomSnap.Cancel();
                    _zoom = 0f; // auto-fit to the current Game View size
                    _viewPan = Float2.Zero;
                    _viewportGesture = ViewportGesture.None;
                    _scaleFollowsDefault = true;
                    _scaleRangeInitialized = false;
                    _legacyZoomMultiplier = null;
                    _viewMode = GameViewMode.Game;
                    _resolutionIndex = DefaultResolutionIndex;
                    InvalidateRT();
                }, icon: EditorIcons.RotateLeft);
            }));
    }

    private void DrawGameView(Paper paper, Scribe.FontFile font, float width, float height)
    {
        using (paper.Box("gv_game").Size(width, height).Clip()
            .OnScroll(e => HandleViewportWheel(paper, e, width, height))
            .OnPostLayout((_, rect) => _gameAreaAbsRect = rect)
            .Enter())
        {
            var scene = Scene.Current;
            if (scene == null)
            {
                if (_ownsSimulatedDisplay)
        {
            _ownsSimulatedDisplay = false;
            Screen.ClearSimulatedDisplay();
        }
        _captureRequests.Complete(null);
                paper.Box("gv_no_scene")
                    .Size(width, height)
                    .BackgroundColor(Color.Black);
                DrawNoCamerasNotice(paper, font, width, height);
                return;
            }

            // The simulator renders at the device's own resolution; Game mode follows the
            // resolution picker (free / fixed aspect / fixed size).
            var (rtW, rtH) = _viewMode == GameViewMode.Simulator
                ? GameViewDevices.All[_deviceIndex].RenderSize(_landscape)
                : ResolveGameRenderSize(width, height, paper.DpiScale);

            // A transient zero-sized panel (play-mode layout reflow, collapsed dock leaf) must
            // not reach EnsureRT: a 0-sized RenderTexture crashes the Vulkan image allocation
            // (DivideByZero in vkCreateImage) and takes the editor down. Skip a frame instead.
            if (rtW < 1 || rtH < 1)
            {
                if (_ownsSimulatedDisplay)
        {
            _ownsSimulatedDisplay = false;
            Screen.ClearSimulatedDisplay();
        }
        _captureRequests.Complete(null);
                return;
            }

            EnsureRT(rtW, rtH);
            ActiveInstance = this; // ★ runtime_screenshot: keep a ref to the live panel
            s_lastPaintedFrame = Time.FrameCount;

            // While a dock splitter is being dragged, keep rendering to the previous target until
            // the requested size settles. This avoids a synchronous GPU allocation for every pixel
            // crossed by the pointer and guarantees there is always a valid texture to display.
            rtW = _rt!.Width;
            rtH = _rt.Height;

            // Publish simulated mobile display metrics (Screen.SafeArea / Screen.Cutouts / orientation)
            // BEFORE cameras and XGUI canvases rebuild so SafeAreaFitter reacts live in Simulator mode.
            SyncSimulatedDisplay(rtW, rtH, out GameViewDevice? activeSimDevice, out SimulatedDisplayMetrics activeSimMetrics);

            bool playing = Application.IsPlaying;

            // Collected every frame (not just render frames) so the "No cameras rendering" notice
            // appears the moment the last camera for this display goes away.
            List<Camera> cameras = _cameras.Collect(scene, _displayIndex);
            bool hasCameras = cameras.Count > 0;
            if (hasCameras != _hadCameras)
            {
                _hadCameras = hasCameras;
                _renderSchedule.Invalidate();
            }
            if (!hasCameras)
                if (_ownsSimulatedDisplay)
        {
            _ownsSimulatedDisplay = false;
            Screen.ClearSimulatedDisplay();
        }
        _captureRequests.Complete(null);

            // Frame Debugger armed: render every frame so the capture sees the cameras and the
            // truncated replay refreshes the target at the selected event.
            // Disabling on-demand rendering also renders every presented frame.
            bool scheduled = _renderSchedule.ShouldRender(
                playing || FrameDebugger.IsEnabled || !EditorSettings.Instance.OnDemandRendering,
                scene,
                EditorSceneManager.ChangeVersion,
                QualitySettings.Version,
                rtW,
                rtH);
            bool dueForRender = hasCameras && EditorViewportRenderGate.ShouldRender(
                panelVisible: true,
                hostVisible: Window.IsVisible,
                width: rtW,
                height: rtH,
                scheduled: scheduled);

            if (!playing && _clearEveryFrameInEditMode && (dueForRender || (!hasCameras && _targetContainsFrame)))
                ClearGameTarget();

            if (FrameDebugger.IsEnabled)
                FrameDebugger.RegisterScopeFallbackTarget(FrameDebuggerScopeKind.GameView, _rt);

            if (dueForRender)
            {
                using var profilerScope = EditorProfiler.BeginCpuScope("GameView");

                GameViewCameras.Render(cameras, _rt!, _showGizmos);
                _gameStats = RenderStats.Last; // snapshot for stats overlay (persists when paused/stepped)
                _targetContainsFrame = true;
            }

            // Render game UI into the RT
            if (Application.IsPlaying && _rt != null)
            {
                EnsureGamePaper(rtW, rtH);
                // The preview flips bottom-first targets as a whole, including game UI.
                _gamePaperRenderer!.UpdateProjection(rtW, rtH, RenderTargetPreview.RequiresYFlip);
                _gamePaperRenderer.SetRenderTarget(_rt.frameBuffer);

                FrameDebugger.RegisterScopeFallbackTarget(FrameDebuggerScopeKind.GameView, _rt);
                FrameDebugger.BeginTargetScope(FrameDebuggerScopeKind.GameView);
                FrameDebugger.BeginGroup("UI Overlays (Game)");
                bool paperFrameStarted = false;
                try
                {
                    try
                    {
                        _gamePaper!.BeginFrame(Time.DeltaTime, -1f);
                        paperFrameStarted = true;
                        try
                        {
                            using var inputScope = new GameViewInputHandler.RenderScope();
                            scene.OnGui(_gamePaper);
                        }
                        catch (Exception exception)
                        {
                            // A user OnGui failure must not leave the editor bound to the game RT.
                            Runtime.Debug.LogError("Game View UI callback failed: " + exception);
                        }
                    }
                    finally
                    {
                        if (paperFrameStarted)
                        {
                            _gamePaper!.EndFrame();
                            _targetContainsFrame = true;
                        }

                        using var unbind = Graphics.GetCommandBuffer("GameViewPanel.GUI Unbind");
                        unbind.SetRenderTarget(null);
                        unbind.SetViewport(0, 0, (uint)Window.InternalWindow.FramebufferSize.X, (uint)Window.InternalWindow.FramebufferSize.Y);
                        Graphics.Submit(unbind);
                    }
                }
                finally
                {
                    FrameDebugger.EndGroup();
                    FrameDebugger.EndTargetScope();
                }
            }

            // Frame Debugger display model: the panel preview shows the event-boundary snapshot
            // captured at the selected event; THIS view always shows the frame's FINAL image.
            // The capture frame executes every op, so its end-of-frame content IS the final image —
            // snapshot it; replay frames (whose FinalBlit may be truncated away) restore it.
            // Submissions are scope-None, so never captured or truncated.
            if (_rt != null && hasCameras && FrameDebugger.IsEnabled
                && FrameDebugger.CaptureScope == FrameDebuggerCaptureScope.GameRendering)
            {
                if (FrameDebugger.IsCapturing)
                {
                    EnsureFdFinalFrame(rtW, rtH, _rt.MainTexture.ImageFormat);
                    using var snapshot = Graphics.GetCommandBuffer("FrameDebugger.FinalFrameSnapshot");
                    snapshot.Blit(_rt, _fdFinalFrame);
                    Graphics.Submit(snapshot);
                    _fdFinalFrame!.MainTexture.Srgb = _rt.MainTexture.Srgb;
                }
                else if (FrameDebugger.LastCapture != null && _fdFinalFrame is { IsDisposed: false })
                {
                    using var restore = Graphics.GetCommandBuffer("FrameDebugger.FinalFrameRestore");
                    restore.Blit(_fdFinalFrame, _rt);
                    Graphics.Submit(restore);
                    _rt.MainTexture.Srgb = _fdFinalFrame.MainTexture.Srgb;
                }
            }
            else if (_fdFinalFrame != null)
            {
                ReleaseFdFinalFrame();
            }

            if (dueForRender)
            {
                RenderedFrameCount++;
                if (_captureRequests.HasPending)
                    _captureRequests.Complete(TryCapture());
            }

            // Display with letterboxing
            Texture2D? displayTexture = GetDisplayTexture(_rt);
            if (displayTexture != null)
            {
                ApplyDisplayTextureSampling(displayTexture, _zoom);

                // XENGINE_PLAY_CAPTURE_DIR: periodic GameView PNG dump while playing. Lets an
                // agent analyze a LIVE play session (animation motion, etc.) without focus or
                // MCP: every 600ms the GPU readback is written as PNG to the given directory.
                if (Application.IsPlaying && _captureDir != null && _playCapture is not null &&
                    _playCapture.ElapsedMilliseconds - _lastCaptureMs >= 600)
                {
                    _lastCaptureMs = _playCapture.ElapsedMilliseconds;
                    (byte[] rgba, int cw, int ch)? frame = TryCapture();
                    if (frame is not null)
                    {
                        try
                        {
                            GameViewScreenshotColorSpace.PreserveDisplayReferredRgbAndMakeOpaqueInPlace(frame.Value.rgba);
                            string path = System.IO.Path.Combine(_captureDir,
                                $"cap-{System.DateTimeOffset.UtcNow:HHmmssfff}.png");
                            var px = new ImageMagick.PixelReadSettings((uint)frame.Value.cw, (uint)frame.Value.ch,
                                ImageMagick.StorageType.Char, ImageMagick.PixelMapping.RGBA);
                            using var img = new ImageMagick.MagickImage();
                            img.ReadPixels(frame.Value.rgba, px);
                            if (RenderTargetPreview.RequiresYFlip) img.Flip();
                            img.Write(path, ImageMagick.MagickFormat.Png32);
                        }
                        catch { /* capture is best-effort diagnostics */ }
                    }
                }

                GameViewDevice? device = activeSimDevice;

                // Everything is laid out in "content" units: RT pixels in Game mode, device pixels
                // (screen plus bezel) in simulator mode. `fit` is the scale that just fills the panel
                // and the Scale slider multiplies it, so the readout matches Unity's "0.45x".
                Float2 content = device?.BodySize(_landscape) ?? new Float2(rtW, rtH);
                float bezelUnits = device?.Bezel ?? 0f;
                UpdateViewportScaleRange(content, new Float2(width, height), paper.DpiScale);
                UpdateViewportNavigation(paper, width, height, content, paper.DpiScale, bezelUnits);
                float scale = _zoom / MathF.Max(0.01f, paper.DpiScale);
                _effectiveScale = _zoom;

                float bodyW = content.X * scale;
                float bodyH = content.Y * scale;
                _viewPan = GameViewViewportNavigation.ClampPan(_viewPan,
                    new Float2(width, height), new Float2(bodyW, bodyH));
                float bodyX = (width - bodyW) * 0.5f + _viewPan.X;
                float bodyY = (height - bodyH) * 0.5f + _viewPan.Y;

                float bezel = bezelUnits * scale;
                float displayW = bodyW - bezel * 2f;
                float displayH = bodyH - bezel * 2f;
                float offsetX = bodyX + bezel;
                float offsetY = bodyY + bezel;

                // Backdrop: black around the game image, neutral behind a simulated device.
                paper.Box("gv_backdrop").Size(width, height).IsNotInteractable()
                    .BackgroundColor(device != null ? EditorTheme.Neutral100 : Color.Black);

                if (device != null)
                    DrawDeviceBody(paper, device, bodyX, bodyY, bodyW, bodyH, scale);

                // Game viewport - rounded rect with purple border (matches SceneView)
                // `playing` (play-mode throttle) is computed above; reuse it here for border styling.
                Texture2D capturedTexture = displayTexture;
                bool fillsTop = offsetY <= 0.5f;
                float screenRound = device != null ? device.CornerRadius * scale : 0f;
                paper.Box("gv_display")
                    .PositionType(PositionType.SelfDirected)
                    .Position(offsetX, offsetY).Size(displayW, displayH)
                    .OnPostLayout((handle, rect) =>
                    {
                        // Cache the absolute paper-coord rect so next frame's UI input maps into RT space.
                        _displayAbsRect = rect;
                        paper.Draw(ref handle, (canvas, r) =>
                    {
                        if (capturedTexture.IsDisposed) return;
                        float rx = (float)r.Min.X;
                        float ry = (float)r.Min.Y;
                        float rw = (float)r.Size.X;
                        float rh = (float)r.Size.Y;
                        float round = device != null ? screenRound : EditorTheme.Roundness;

                        // When the image fills to the top (no letterbox bar above), keep the top corners
                        // square so it butts flush against the panel header; when letterboxed, round them.
                        float topRound = device != null || !fillsTop ? round : 0f;

                        canvas.ClearBrush();
                        canvas.SetBrushTexture(capturedTexture);
                        canvas.SetBrushTextureTransform(
                            RenderTargetPreview.Transform(rx, ry, rw, rh));
                        canvas.RoundedRectFilled(rx, ry, rw, rh, topRound, topRound, round, round, Color.White);
                        canvas.ClearBrushTexture();

                        // Border inset by half its width so the full stroke sits on top of the texture edge.
                        float bw = playing ? 2f : 1f;
                        float half = bw * 0.5f;
                        canvas.RoundedRect(rx + half, ry + half, rw - bw, rh - bw, topRound, topRound, round, round);
                        canvas.SetStrokeColor(playing ? EditorTheme.Purple500 : EditorTheme.Ink200);
                        canvas.SetStrokeWidth(bw);
                        canvas.Stroke();
                        });
                    });

                if (device != null)
                    DrawDeviceCutoutAndSafeArea(paper, device, activeSimMetrics, rtW, rtH,
                        offsetX, offsetY, displayW, displayH, _showSafeArea);

                // Route game input into the new UI system. The cursor is rescaled from the letterboxed
                // display rect into the RT's pixel space so clicks map to the same coords the canvas was
                // laid out at (the pipeline pushed the RT size as GameCanvas.ScreenSizeOverride).
                bool hovered = paper.IsParentHovered;
                GameViewInputHandler.IsGameViewFocused = hovered;

                if (_displayAbsRect.Size.X > 0 && _displayAbsRect.Size.Y > 0)
                {
                    Float2 origin = new((float)_displayAbsRect.Min.X, (float)_displayAbsRect.Min.Y);
                    Float2 size = new((float)_displayAbsRect.Size.X, (float)_displayAbsRect.Size.Y);
                    Float2 local = paper.PointerPos - origin;
                    Float2 inRT = new(local.X * (rtW / size.X), local.Y * (rtH / size.Y));
                    bool inside = local.X >= 0 && local.Y >= 0 && local.X <= size.X && local.Y <= size.Y;

                    // Gameplay scripts read Input.MousePosition in render-target pixel space (matching
                    // Camera.PixelWidth/Height), so picking works from the editor like a standalone build.
                    // Published unconditionally (unlike the UI viewport below, which needs an EventSystem).
                    GameViewInputHandler.Viewport = new GameViewInputHandler.GameViewport(
                        origin, size, new Int2(rtW, rtH), EditorApplication.WindowToPaperScale());

                    if (RuntimeEventSystem.Current is { } es)
                        es.Viewport = new RuntimeEventSystem.HostViewport
                        {
                            ReferenceSize = new Float2(rtW, rtH),
                            PointerPosition = inRT,
                            ReceivesInput = hovered && inside,
                        };
                }
                else
                {
                    GameViewInputHandler.Viewport = null;
                    if (RuntimeEventSystem.Current is { } es)
                        es.Viewport = null;
                }

                if (!hasCameras)
                    DrawNoCamerasNotice(paper, font, width, height);

                // Stats overlay (clamped to the panel so it stays reachable when zoomed past the edge)
                if (_showStats)
                    DrawStats(paper, font, MathF.Min(offsetX + displayW, width), MathF.Max(offsetY, 0f), displayW, height);
            }
            else
            {
                paper.Box("gv_black")
                    .Size(width, height)
                    .BackgroundColor(Color.Black);

                if (!hasCameras)
                    DrawNoCamerasNotice(paper, font, width, height);
            }
        }
    }

    /// <summary>
    /// Content-sized notification over the last image, using the installed 16px sliced background.
    /// The serialized warning switch affects presentation only, never camera collection/rendering.
    /// </summary>
    private void DrawNoCamerasNotice(Paper paper, Scribe.FontFile font, float width, float height)
    {
        if (!_warnIfNoCameras) return;
        string display = DisplayName(_displayIndex), warning = Loc.Get("game.no_cameras");
        if (_noCameraText == null || _noCameraDisplayName != display || _noCameraWarning != warning)
        {
            _noCameraDisplayName = display; _noCameraWarning = warning;
            _noCameraText = display + "\n" + warning;
        }
        const float fontSize = 24f, padding = 40f, horizontalMargin = 60f;
        var measured = paper.MeasureText(_noCameraText, fontSize, font);
        float noticeWidth = MathF.Ceiling(measured.X) + padding * 2 + horizontalMargin;
        float noticeHeight = MathF.Ceiling(measured.Y) + padding * 2;
        float x = MathF.Max((width - noticeWidth) * .5f, 0);
        // GetWarningPosition is expressed in window coordinates, including the toolbar.
        float y = MathF.Max((height - noticeHeight) * .5f, ToolbarHeight) - ToolbarHeight;
        var background = EditorNotificationPanel.Instance;
        using (paper.Box("gv_no_cams").PositionType(PositionType.SelfDirected).Position(x, y)
            .Size(noticeWidth, noticeHeight).IsNotInteractable()
            .OnPostLayout((handle, rect) => paper.Draw(ref handle, (canvas, r) => background.Draw(canvas, r, Color.White)))
            .Enter())
        {
            // UpperCenter, padding40 and margin30 match NotificationText's installed style.
            float textWidth = noticeWidth - padding * 2, textHeight = noticeHeight - padding * 2;
            for (int ring = 1; ring <= 2; ring++)
            for (int side = 0; side < 4; side++)
            {
                float dx = side == 2 ? -ring : side == 3 ? ring : 0;
                float dy = 1 + (side == 0 ? -ring : side == 1 ? ring : 0);
                paper.Box("gv_no_cams_shadow_" + ring + "_" + side)
                    .PositionType(PositionType.SelfDirected).Position(padding + dx, padding + dy)
                    .Size(textWidth, textHeight).IsNotInteractable().Text(_noCameraText, font)
                    .TextColor(Color.FromArgb(ring == 1 ? 77 : 32, 0, 0, 0)).FontSize(fontSize).Alignment(TextAlignment.Center);
            }
            paper.Box("gv_no_cams_text").PositionType(PositionType.SelfDirected).Position(padding, padding)
                .Size(textWidth, textHeight).IsNotInteractable().Text(_noCameraText, font)
                .TextColor(Color.White).FontSize(fontSize).Alignment(TextAlignment.Center);
        }
    }

    private void EnsureGamePaper(int w, int h)
    {
        if (_gamePaperRenderer == null)
        {
            _gamePaperRenderer = new PaperRenderer();
            _gamePaperRenderer.Initialize(w, h);
        }

        if (_gamePaper == null)
            _gamePaper = new Paper(_gamePaperRenderer, w, h, new Quill.FontAtlasSettings());
        else
            _gamePaper.SetResolution(w, h);
    }

    private readonly GameViewCameras _cameras = new();

    /// <summary>Render-target size for Game mode: panel-sized when free, else the picked aspect/resolution.</summary>
    internal (int width, int height) ResolveGameRenderSize(float panelWidth, float panelHeight, float backingScale = 1f)
    {
        var (_, targetW, targetH) = CurrentResolution;
        // The CLI captures at a fixed offscreen size. Warm its camera at the
        // same pixel density, independent of the restored dock and monitor DPI.
        // Keep explicit fixed resolutions and simulator sizes intact.
        if (IsPanelCapture && GameViewViewportNavigation.IsAspectBasedResolution(targetW, targetH))
            return ResolveGameRenderSize(CaptureWidth, CaptureHeight, targetW, targetH, 1f, false);
        backingScale = float.IsFinite(backingScale) ? MathF.Max(0.01f, backingScale) : 1f;
        bool lowResolutionAspectRatios = _viewMode == GameViewMode.Game
            && GameViewViewportNavigation.UsesLowResolutionAspectRatios(
                targetW, targetH, _lowResolutionForAspectRatios, backingScale);
        return ResolveGameRenderSize(panelWidth, panelHeight, targetW, targetH, backingScale, lowResolutionAspectRatios);
    }

    internal static (int width, int height) ResolveGameRenderSize(
        float panelWidth, float panelHeight, int targetW, int targetH, float backingScale,
        bool lowResolutionAspectRatios)
    {
        backingScale = float.IsFinite(backingScale) ? MathF.Max(0.01f, backingScale) : 1f;
        float aspectPixelsPerPoint = GameViewViewportNavigation.RenderTargetPixelsPerPoint(
            GameViewViewportNavigation.IsAspectBasedResolution(targetW, targetH), lowResolutionAspectRatios, backingScale);

        // Free aspect — match the panel 1:1.
        if (targetW == 0 && targetH == 0)
            return ((int)MathF.Max(1, panelWidth * aspectPixelsPerPoint),
                (int)MathF.Max(1, panelHeight * aspectPixelsPerPoint));

        // Fixed aspect — largest box of that ratio that fits the panel.
        if (targetW < 0 && targetH < 0)
        {
            float aspect = (float)(-targetW) / (-targetH);
            float pixelWidth = panelWidth * aspectPixelsPerPoint;
            float pixelHeight = panelHeight * aspectPixelsPerPoint;
            float panelAspect = pixelWidth / MathF.Max(1f, pixelHeight);
            return aspect > panelAspect
                ? ((int)MathF.Max(1, pixelWidth), (int)MathF.Max(1, pixelWidth / aspect))
                : ((int)MathF.Max(1, pixelHeight * aspect), (int)MathF.Max(1, pixelHeight));
        }

        return (targetW, targetH);
    }

    private void EnsureFdFinalFrame(int w, int h, TextureImageFormat format)
    {
        if (_fdFinalFrame is { IsDisposed: false } && _fdFinalFrame.Width == w && _fdFinalFrame.Height == h
            && _fdFinalFrame.MainTexture.ImageFormat == format)
            return;
        ReleaseFdFinalFrame();
        _fdFinalFrame = new RenderTexture(w, h, false, new[] { format });
        _fdFinalFrame.SetDebugName("FrameDebugger final frame");
    }

    private void ReleaseFdFinalFrame()
    {
        if (_fdFinalFrame is { IsDisposed: false })
            Graphics.DeferDispose(_fdFinalFrame);
        _fdFinalFrame = null;
    }

    private void EnsureRT(int w, int h)
    {
        TextureImageFormat format = RenderTargetPreview.CameraColorFormat;
        bool sameFormat = _rt is { IsDisposed: false } && _rt.MainTexture.ImageFormat == format;
        if (sameFormat && _rt!.Width == w && _rt.Height == h)
        {
            _pendingRtWidth = 0;
            _pendingRtHeight = 0;
            return;
        }

        // The settle delay exists so dragging a dock splitter doesn't reallocate a render texture every
        // frame, which only ever asks for a slightly different size. A resolution or device switch jumps
        // by a lot and should apply on the spot.
        bool incremental = sameFormat && _rt != null
            && Math.Abs(_rt.Width - w) < _rt.Width / 4
            && Math.Abs(_rt.Height - h) < _rt.Height / 4;
        if (incremental)
        {
            if (_pendingRtWidth != w || _pendingRtHeight != h)
            {
                _pendingRtWidth = w;
                _pendingRtHeight = h;
                _pendingRtSince = Time.UnscaledTotalTime;
                return;
            }

            if (Time.UnscaledTotalTime - _pendingRtSince < 0.12)
                return;
        }

        if (_rt != null)
            Graphics.DeferDispose(_rt);
        _rt = new RenderTexture(w, h, true, new[] { format });
        _rt.SetDebugName("Game view");
        // A newly allocated target must never expose undefined GPU contents, even with clearing off.
        ClearGameTarget();
        _pendingRtWidth = 0;
        _pendingRtHeight = 0;
        _renderSchedule.Invalidate();
    }

    private void ClearGameTarget()
    {
        if (_rt == null) return;
        using var commands = Graphics.GetCommandBuffer("GameView.Clear");
        commands.SetRenderTarget(_rt.frameBuffer);
        commands.SetViewport(0, 0, (uint)_rt.Width, (uint)_rt.Height);
        commands.DisableScissor();
        commands.ClearRenderTarget(ClearFlags.Color | ClearFlags.Depth, new XEngine.Vector.Color(0, 0, 0, 1));
        Graphics.Submit(commands);
        _rt.MainTexture.Srgb = _rt.MainTexture.ImageFormat == TextureImageFormat.Color4bSrgb;
        _targetContainsFrame = false;
    }

    internal static Texture2D? GetDisplayTexture(RenderTexture? renderTexture)
    {
        if (renderTexture == null || renderTexture.IsDisposed)
            return null;

        Texture2D texture = renderTexture.MainTexture;
        return texture.IsDisposed ? null : texture;
    }

    /// <summary>Unity 7 uses bilinear sampling below 1x and point sampling at or above 1x.</summary>
    internal static (TextureMin Min, TextureMag Mag) DisplayTextureSampling(float scale)
        => scale < 1f
            ? (TextureMin.Linear, TextureMag.Linear)
            : (TextureMin.Nearest, TextureMag.Nearest);

    private static void ApplyDisplayTextureSampling(Texture2D texture, float scale)
    {
        (TextureMin min, TextureMag mag) = DisplayTextureSampling(scale);
        if (texture.MinFilter == min && texture.MagFilter == mag) return;
        texture.SetTextureFilters(min, mag);
    }

    /// <summary>★ runtime_screenshot — capture the current GameView frame as RGBA bytes (synchronous GPU
    /// readback via Graphics.GetTexImage). Returns display RGB, encoding linear output once.
    /// Raw diagnostic consumers should read the target texture directly.
    /// Returns null if no render target is active/disposed.</summary>
    public (byte[] rgba, int width, int height)? TryCapture()
    {
        Texture2D? tex = GetDisplayTexture(_rt);
        if (tex is null) return null;
        int size = tex.GetSize();
        byte[] data = new byte[size];
        unsafe
        {
            fixed (byte* ptr = data)
            {
                tex.GetDataPtr(ptr);
            }
        }
        GameViewScreenshotColorSpace.PrepareCapturedRgbInPlace(data, tex.Srgb);
        return (data, (int)tex.Width, (int)tex.Height);
    }

    private void InvalidateRT()
    {
        if (_rt != null)
            Graphics.DeferDispose(_rt);
        _rt = null;
        _pendingRtWidth = 0;
        _pendingRtHeight = 0;
        _renderSchedule.Invalidate();
    }

    public void OnScriptReloadCleanup()
    {
        _gamePaper?.DiscardFrameForReload();
        if (_ownsSimulatedDisplay)
        {
            _ownsSimulatedDisplay = false;
            Screen.ClearSimulatedDisplay();
        }
        _captureRequests.Complete(null);
        DisposePaintRegions();
    }

    public override void OnClosed()
    {
        if (_ownsSimulatedDisplay)
        {
            _ownsSimulatedDisplay = false;
            Screen.ClearSimulatedDisplay();
        }
        _captureRequests.Complete(null);
        InvalidateRT();
        UnregisterOpenGameView();
        if (ReferenceEquals(ActiveInstance, this))
        {
            ActiveInstance = null; // ★ runtime_screenshot
            s_lastPaintedFrame = long.MinValue;
        }
        var paper = _gamePaper;
        var renderer = _gamePaperRenderer;
        _gamePaperRenderer = null;
        _gamePaper = null;
        EditorSurfaceHost.DisposePaper(paper, renderer);
        DisposePaintRegions();
    }

    private void AttachPaintRegion(Paper paper)
    {
        if (!Program.GamePaintIncremental || !paper.Renderer.SupportsRenderLayers) return;
        if (!ReferenceEquals(_paintRegionPaper, paper))
        {
            _toolbarPaint?.Dispose();
            _toolbarPaint = null;
            _paintRegionPaper = paper;
        }
        if (_toolbarPaint == null)
        {
            paper.StabilizeFontAtlasBeforeRender = true;
            paper.Canvas.EnableFontAtlasRetirement();
            _toolbarPaint = new UiPaperSubtreeRegion(paper, _paintGeometryBudget, _paintAtlasBudget, 512,
                shareHostFonts: true, compareVisualState: false);
        }
        var rect = paper.CurrentParent.Data.LayoutRect;
        bool pointerOver = paper.PointerPos.X >= rect.Min.X && paper.PointerPos.X <= rect.Max.X
            && paper.PointerPos.Y >= rect.Min.Y && paper.PointerPos.Y <= rect.Max.Y;
        ulong key = ToolbarPaintKey();
        if (_toolbarPaint.CaptureCount == 0 || key != _toolbarPaintKey || pointerOver || _toolbarPointerOver)
            _toolbarPaint.Invalidate();
        _toolbarPaintKey = key;
        _toolbarPointerOver = pointerOver;
        _toolbarPaint.Attach(paper.CurrentParent);
    }

    private void DisposePaintRegions()
    {
        _toolbarPaint?.Dispose();
        _toolbarPaint = null;
        _paintRegionPaper = null;
        _toolbarPaintKey = 0;
        _toolbarPointerOver = false;
    }

    private ulong ToolbarPaintKey()
    {
        ulong key = (ulong)(int)_viewMode;
        key = key * 397 ^ (uint)_displayIndex;
        key = key * 397 ^ (uint)_resolutionIndex;
        key = key * 397 ^ (uint)_deviceIndex;
        key = key * 397 ^ (uint)(int)ResolvedSimulatorOrientation;
        key = key * 397 ^ (_showSafeArea ? 1u : 0u);
        key = key * 397 ^ (uint)BitConverter.SingleToInt32Bits(_zoom);
        key = key * 397 ^ (uint)Math.Clamp((int)MathF.Round(_effectiveScale * 100f), 0, 100000);
        key = key * 397 ^ (uint)(int)_playFocus;
        key = key * 397 ^ (EditorAudio.GameViewMuted ? 1u : 0u);
        key = key * 397 ^ (_showStats ? 1u : 0u);
        key = key * 397 ^ (_showGizmos ? 1u : 0u);
        return key;
    }
}

/// <summary>Machine-readable distinction between a Game View render target and its dock preview.</summary>
public readonly record struct GameViewDisplayDiagnostics(
    bool HasRenderTarget,
    int RenderTargetWidth,
    int RenderTargetHeight,
    float DisplayWidth,
    float DisplayHeight,
    float Scale,
    string MinFilter,
    string MagFilter);
