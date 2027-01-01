// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Runtime.UI;
using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>
/// Logical screen orientation.
/// <para>
/// On phones the natural (rotation 0) orientation is portrait: <see cref="LandscapeLeft"/> is the
/// device rotated so the right-hand side of the device points up (home button/gesture bar on the
/// right on a portrait-natural device), <see cref="LandscapeRight"/> is the opposite rotation, and
/// <see cref="PortraitUpsideDown"/> is portrait rotated 180°.
/// </para>
/// </summary>
public enum ScreenOrientation
{
    /// <summary>The orientation cannot be determined (no host report and no window yet).</summary>
    Unknown = 0,
    /// <summary>Portrait: the device's natural upright direction (rotation 0 on phones).</summary>
    Portrait = 1,
    /// <summary>Portrait rotated 180° (upside down).</summary>
    PortraitUpsideDown = 2,
    /// <summary>Landscape with the device rotated 90° counter-clockwise (home on the right).</summary>
    LandscapeLeft = 3,
    /// <summary>Landscape with the device rotated 90° clockwise (home on the left).</summary>
    LandscapeRight = 4,
    /// <summary>Not a physical orientation: the window follows the device sensor, restricted by
    /// <see cref="Screen.AutoRotateToPortrait"/> and its siblings.</summary>
    AutoRotation = 5,
}

/// <summary>
/// The set of physical orientations the window may rotate to while
/// <see cref="Screen.Orientation"/> is <see cref="ScreenOrientation.AutoRotation"/>. Packs
/// the four autorotate flags as one value.
/// </summary>
public readonly record struct ScreenAutoRotatePolicy(
    bool AutoRotateToPortrait,
    bool AutoRotateToPortraitUpsideDown,
    bool AutoRotateToLandscapeLeft,
    bool AutoRotateToLandscapeRight)
{
    /// <summary>Every orientation allowed (the default).</summary>
    public static ScreenAutoRotatePolicy All { get; } = new(true, true, true, true);

    /// <summary>Whether <paramref name="orientation"/> is one of the allowed physical orientations.</summary>
    public bool Allows(ScreenOrientation orientation) => orientation switch
    {
        ScreenOrientation.Portrait => AutoRotateToPortrait,
        ScreenOrientation.PortraitUpsideDown => AutoRotateToPortraitUpsideDown,
        ScreenOrientation.LandscapeLeft => AutoRotateToLandscapeLeft,
        ScreenOrientation.LandscapeRight => AutoRotateToLandscapeRight,
        _ => false,
    };

    /// <summary>Number of allowed physical orientations (0–4).</summary>
    public int AllowedCount =>
        (AutoRotateToPortrait ? 1 : 0) +
        (AutoRotateToPortraitUpsideDown ? 1 : 0) +
        (AutoRotateToLandscapeLeft ? 1 : 0) +
        (AutoRotateToLandscapeRight ? 1 : 0);
}

/// <summary>
/// Standard constants for <see cref="Screen.SleepTimeout"/>.
/// </summary>
public static class SleepTimeout
{
    /// <summary>Prevent the display from dimming or turning off while the player is active.</summary>
    public const int NeverSleep = -1;

    /// <summary>Follow the operating system's default screen sleep timeout.</summary>
    public const int SystemSetting = -2;
}

/// <summary>
/// Screen orientation and display power-management control surface:
/// <list type="bullet">
/// <item><see cref="Orientation"/> locks the window to a fixed orientation or enables sensor-driven
/// <see cref="ScreenOrientation.AutoRotation"/>.</item>
/// <item>The four <c>AutoRotateTo*</c> flags restrict which orientations auto-rotation may settle
/// on; changing them while auto-rotating immediately re-applies the policy.</item>
/// <item><see cref="OrientationChanged"/> fires whenever the resolved physical orientation
/// changes (device rotation, or a resize on hosts that only report window size).</item>
/// <item><see cref="SleepTimeout"/> controls whether the host keeps the screen awake
/// (<see cref="global::XEngine.Runtime.SleepTimeout.NeverSleep"/>) or defers to OS power saving
/// (<see cref="global::XEngine.Runtime.SleepTimeout.SystemSetting"/>).</item>
/// </list>
/// Requests reach the OS through <see cref="PlatformServices"/>.
/// </summary>
public static class Screen
{
    private static ScreenOrientation s_requestedOrientation = ScreenOrientation.Unknown;
    private static ScreenOrientation s_reportedOrientation = ScreenOrientation.Unknown;
    private static ScreenOrientation s_aspectOrientation = ScreenOrientation.Unknown;
    private static ScreenOrientation s_lastNotifiedOrientation = ScreenOrientation.Unknown;
    private static ScreenAutoRotatePolicy s_autoRotate = ScreenAutoRotatePolicy.All;
    private static int s_sleepTimeout = global::XEngine.Runtime.SleepTimeout.SystemSetting;
    private static bool s_warnedUnsupported;
    private static bool s_hasSimulatedDisplay;
    private static Float2 s_simSize;
    private static WindowSafeAreaInsets s_simInsets;
    private static Rect[] s_simCutouts = Array.Empty<Rect>();
    private static ScreenOrientation s_simOrientation = ScreenOrientation.Unknown;
    private static float? s_simDpi;

    /// <summary>Raised with the new resolved orientation whenever <see cref="CurrentOrientation"/> changes.</summary>
    public static event Action<ScreenOrientation>? OrientationChanged;

    /// <summary>
    /// Raised with the new bottom-left origin (+Y up) physical pixel safe rectangle whenever
    /// <see cref="SafeArea"/> or <see cref="Cutouts"/> changes due to rotation, resize, platform
    /// insets, or editor device simulation.
    /// </summary>
    public static event Action<Rect>? SafeAreaChanged;

    static Screen()
    {
        // Hosts that only report a resized window (no sensor data) still resolve orientation from
        // the window aspect; every platform Window facade exposes this event.
        Window.FramebufferResize += _ => RefreshAspectOrientation();
        Window.SafeAreaChanged += _ =>
        {
            if (!s_hasSimulatedDisplay)
                SafeAreaChanged?.Invoke(SafeArea);
        };
    }

    /// <summary>Current display width in physical pixels (honors active Editor Simulator / override when set).</summary>
    public static int Width => ResolveDisplaySize().X;

    /// <summary>Current display height in physical pixels (honors active Editor Simulator / override when set).</summary>
    public static int Height => ResolveDisplaySize().Y;

    /// <summary>Current display DPI (or simulated device DPI in the Editor Simulator).</summary>
    public static float Dpi
    {
        get
        {
            if (s_hasSimulatedDisplay && s_simDpi is { } simDpi && simDpi > 0f)
                return simDpi;
            try
            {
                float scale = Window.InternalWindow != null ? Window.ContentScale : 1f;
                return CanvasPhysicalScale.ResolveDpi(CanvasPhysicalScale.BaselineDpi, scale);
            }
            catch
            {
                return CanvasPhysicalScale.BaselineDpi;
            }
        }
    }

    /// <summary>True while an editor device simulator or test override is driving <see cref="SafeArea"/> and <see cref="Cutouts"/>.</summary>
    public static bool IsSimulatedDisplay => s_hasSimulatedDisplay;

    /// <summary>Current safe-area edge insets in physical pixels (Left, Top, Right, Bottom).</summary>
    public static WindowSafeAreaInsets SafeAreaInsets =>
        SafeAreaLayout.InsetsOverride
        ?? (s_hasSimulatedDisplay ? s_simInsets : Window.SafeAreaInsets);

    /// <summary>
    /// Usable screen rectangle free of display cutouts, notches, status bars, and home indicators,
    /// expressed in bottom-left origin (+Y up) physical pixels matching <see cref="RectTransform"/>.
    /// </summary>
    public static Rect SafeArea
    {
        get
        {
            Int2 size = ResolveDisplaySize();
            return SafeAreaInsets.ToBottomUpRect(size.X, size.Y);
        }
    }

    /// <summary>
    /// Non-functional display cutout rectangles (notches, punch-holes, pill islands) in bottom-left
    /// origin (+Y up) physical pixels. Empty on displays without cutouts.
    /// </summary>
    public static Rect[] Cutouts
    {
        get
        {
            if (s_hasSimulatedDisplay)
                return s_simCutouts.Length == 0 ? Array.Empty<Rect>() : (Rect[])s_simCutouts.Clone();
            return Window.Cutouts;
        }
    }

    internal static ReadOnlySpan<Rect> CutoutsSpan =>
        s_hasSimulatedDisplay ? s_simCutouts : Window.CutoutsSpan;

    /// <summary>
    /// Publishes simulated mobile display metrics (Editor Device Simulator or tests) into the
    /// runtime <see cref="Screen"/> surface. Idempotent: identical values allocate nothing and
    /// emit no events.
    /// </summary>
    public static void SetSimulatedDisplay(
        Float2 size,
        WindowSafeAreaInsets insets,
        ReadOnlySpan<Rect> cutouts = default,
        ScreenOrientation orientation = ScreenOrientation.Unknown,
        float? dpi = null)
    {
        Float2 clampedSize = new(Maths.Max(1f, size.X), Maths.Max(1f, size.Y));
        bool cutoutsEqual = s_simCutouts.Length == cutouts.Length;
        for (int i = 0; cutoutsEqual && i < cutouts.Length; i++)
            cutoutsEqual = s_simCutouts[i].Equals(cutouts[i]);

        if (s_hasSimulatedDisplay
            && s_simSize.Equals(clampedSize)
            && s_simInsets == insets
            && cutoutsEqual
            && s_simOrientation == orientation
            && s_simDpi == dpi)
        {
            return;
        }

        s_hasSimulatedDisplay = true;
        s_simSize = clampedSize;
        s_simInsets = insets;
        s_simCutouts = cutouts.Length == 0 ? Array.Empty<Rect>() : cutouts.ToArray();
        s_simOrientation = orientation;
        s_simDpi = dpi;

        NotifyIfResolvedChanged();
        SafeAreaChanged?.Invoke(SafeArea);
    }

    /// <summary>Clears any simulated display override so <see cref="Screen"/> reads the live host window again.</summary>
    public static void ClearSimulatedDisplay()
    {
        if (!s_hasSimulatedDisplay)
            return;
        s_hasSimulatedDisplay = false;
        s_simSize = Float2.Zero;
        s_simInsets = WindowSafeAreaInsets.None;
        s_simCutouts = Array.Empty<Rect>();
        s_simOrientation = ScreenOrientation.Unknown;
        s_simDpi = null;

        NotifyIfResolvedChanged();
        SafeAreaChanged?.Invoke(SafeArea);
    }

    private static Int2 ResolveDisplaySize()
    {
        if (s_hasSimulatedDisplay)
            return new Int2(Math.Max(1, (int)MathF.Round(s_simSize.X)), Math.Max(1, (int)MathF.Round(s_simSize.Y)));
        if (GameCanvas.ScreenSizeOverride is { } ov && ov.X > 0f && ov.Y > 0f)
            return new Int2(Math.Max(1, (int)MathF.Round(ov.X)), Math.Max(1, (int)MathF.Round(ov.Y)));
        try
        {
            if (Window.InternalWindow != null)
            {
                var fb = Window.FramebufferSize;
                if (fb.X > 0 && fb.Y > 0)
                    return new Int2(fb.X, fb.Y);
            }
        }
        catch { }
        return new Int2((int)CanvasTargetSize.FallbackWidth, (int)CanvasTargetSize.FallbackHeight);
    }

    /// <summary>
    /// The requested orientation. Setting a fixed value locks the window to it; setting
    /// <see cref="ScreenOrientation.AutoRotation"/> lets the sensor rotate the window within the
    /// <c>AutoRotateTo*</c> flags. Reading returns the last requested value (including
    /// <see cref="ScreenOrientation.AutoRotation"/>); before any request it returns the
    /// current physical orientation. See <see cref="CurrentOrientation"/> for the physical value.
    /// </summary>
    public static ScreenOrientation Orientation
    {
        get => s_requestedOrientation != ScreenOrientation.Unknown
            ? s_requestedOrientation
            : CurrentOrientation;
        set
        {
            if (value == s_requestedOrientation)
                return;
            s_requestedOrientation = value;
            ApplyToPlatform();
        }
    }

    /// <summary>
    /// The resolved physical orientation right now: the last host-reported orientation when the
    /// host reports sensor rotation, otherwise derived from the window aspect (portrait vs
    /// landscape only, without left/right/upside-down distinction). <see cref="ScreenOrientation.Unknown"/>
    /// until a window exists.
    /// </summary>
    public static ScreenOrientation CurrentOrientation =>
        s_hasSimulatedDisplay && s_simOrientation != ScreenOrientation.Unknown
            ? s_simOrientation
            : s_reportedOrientation != ScreenOrientation.Unknown
                ? s_reportedOrientation
                : s_aspectOrientation != ScreenOrientation.Unknown
                    ? s_aspectOrientation
                    : DeriveAspectOrientation();

    /// <summary>Allow auto-rotation to settle on <see cref="ScreenOrientation.Portrait"/> (default true).</summary>
    public static bool AutoRotateToPortrait
    {
        get => s_autoRotate.AutoRotateToPortrait;
        set => SetAutoRotateFlag(s_autoRotate with { AutoRotateToPortrait = value });
    }

    /// <summary>Allow auto-rotation to settle on <see cref="ScreenOrientation.PortraitUpsideDown"/> (default true).</summary>
    public static bool AutoRotateToPortraitUpsideDown
    {
        get => s_autoRotate.AutoRotateToPortraitUpsideDown;
        set => SetAutoRotateFlag(s_autoRotate with { AutoRotateToPortraitUpsideDown = value });
    }

    /// <summary>Allow auto-rotation to settle on <see cref="ScreenOrientation.LandscapeLeft"/> (default true).</summary>
    public static bool AutoRotateToLandscapeLeft
    {
        get => s_autoRotate.AutoRotateToLandscapeLeft;
        set => SetAutoRotateFlag(s_autoRotate with { AutoRotateToLandscapeLeft = value });
    }

    /// <summary>Allow auto-rotation to settle on <see cref="ScreenOrientation.LandscapeRight"/> (default true).</summary>
    public static bool AutoRotateToLandscapeRight
    {
        get => s_autoRotate.AutoRotateToLandscapeRight;
        set => SetAutoRotateFlag(s_autoRotate with { AutoRotateToLandscapeRight = value });
    }

    /// <summary>The full auto-rotation policy currently in effect.</summary>
    public static ScreenAutoRotatePolicy AutoRotatePolicy => s_autoRotate;

    /// <summary>
    /// Display power-saving timeout policy. Assign
    /// <see cref="global::XEngine.Runtime.SleepTimeout.NeverSleep"/> to keep the screen awake
    /// while the player is active, or
    /// <see cref="global::XEngine.Runtime.SleepTimeout.SystemSetting"/> to restore OS sleep rules.
    /// Synchronized with <see cref="PlatformServices.KeepScreenOn"/>.
    /// </summary>
    public static int SleepTimeout
    {
        get
        {
            bool platformAwake = PlatformServices.KeepScreenOn;
            if (platformAwake)
                return global::XEngine.Runtime.SleepTimeout.NeverSleep;
            return s_sleepTimeout == global::XEngine.Runtime.SleepTimeout.NeverSleep
                ? global::XEngine.Runtime.SleepTimeout.SystemSetting
                : s_sleepTimeout;
        }
        set
        {
            int normalized = value switch
            {
                global::XEngine.Runtime.SleepTimeout.NeverSleep => global::XEngine.Runtime.SleepTimeout.NeverSleep,
                global::XEngine.Runtime.SleepTimeout.SystemSetting => global::XEngine.Runtime.SleepTimeout.SystemSetting,
                < 0 => global::XEngine.Runtime.SleepTimeout.SystemSetting,
                _ => value,
            };
            s_sleepTimeout = normalized;
            PlatformServices.KeepScreenOn = normalized == global::XEngine.Runtime.SleepTimeout.NeverSleep;
        }
    }

    /// <summary>
    /// Pushes the physical orientation observed by the host (device sensor rotation). Platform
    /// hosts — including generated player glue outside this assembly — call this from their
    /// rotation notifications; it overrides the aspect-derived guess.
    /// <see cref="ScreenOrientation.Unknown"/> reports are ignored — hosts simply stop reporting
    /// when sensor data is unavailable.
    /// </summary>
    public static void ReportDeviceOrientation(ScreenOrientation orientation)
    {
        if (orientation == ScreenOrientation.Unknown || orientation == s_reportedOrientation)
            return;
        s_reportedOrientation = orientation;
        NotifyIfResolvedChanged();
    }

    /// <summary>Test seam: resets requested/reported state between cases.</summary>
    internal static void ResetForTests()
    {
        s_requestedOrientation = ScreenOrientation.Unknown;
        s_reportedOrientation = ScreenOrientation.Unknown;
        s_aspectOrientation = ScreenOrientation.Unknown;
        s_lastNotifiedOrientation = ScreenOrientation.Unknown;
        s_autoRotate = ScreenAutoRotatePolicy.All;
        s_sleepTimeout = global::XEngine.Runtime.SleepTimeout.SystemSetting;
        s_warnedUnsupported = false;
        s_hasSimulatedDisplay = false;
        s_simSize = Float2.Zero;
        s_simInsets = WindowSafeAreaInsets.None;
        s_simCutouts = Array.Empty<Rect>();
        s_simOrientation = ScreenOrientation.Unknown;
        s_simDpi = null;
    }

    private static void SetAutoRotateFlag(ScreenAutoRotatePolicy policy)
    {
        if (policy == s_autoRotate)
            return;
        s_autoRotate = policy;
        // Re-apply the OS constraint as soon as an autorotate flag changes while the
        // window is in auto-rotation mode.
        if (s_requestedOrientation == ScreenOrientation.AutoRotation)
            ApplyToPlatform();
    }

    private static void ApplyToPlatform()
    {
        if (!PlatformServices.TrySetScreenOrientation(s_requestedOrientation, s_autoRotate) &&
            ShouldWarnUnsupported() && !s_warnedUnsupported)
        {
            s_warnedUnsupported = true;
            Debug.LogWarning(
                $"[Screen] This host cannot control window orientation; request {s_requestedOrientation} was recorded but not applied.");
        }
    }

    private static bool ShouldWarnUnsupported() => Application.RuntimePlatform switch
    {
        ApplicationRuntimePlatform.Android
            or ApplicationRuntimePlatform.iOS
            or ApplicationRuntimePlatform.HarmonyOS
            or ApplicationRuntimePlatform.Browser => true,
        _ => false,
    };

    private static void RefreshAspectOrientation()
    {
        ScreenOrientation derived = DeriveAspectOrientation();
        if (derived == s_aspectOrientation)
            return;
        s_aspectOrientation = derived;
        NotifyIfResolvedChanged();
    }

    private static void NotifyIfResolvedChanged()
    {
        ScreenOrientation current = CurrentOrientation;
        if (current == s_lastNotifiedOrientation)
            return;
        s_lastNotifiedOrientation = current;
        OrientationChanged?.Invoke(current);
    }

    private static ScreenOrientation DeriveAspectOrientation()
    {
        try
        {
            var size = Window.Size;
            if (size.X <= 0 || size.Y <= 0)
                return ScreenOrientation.Unknown;
            return size.X >= size.Y ? ScreenOrientation.LandscapeLeft : ScreenOrientation.Portrait;
        }
        catch
        {
            // Headless hosts may not have a window facade behind the size getter.
            return ScreenOrientation.Unknown;
        }
    }
}
