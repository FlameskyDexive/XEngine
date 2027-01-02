// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

#if XENGINE_ANDROID
using System;

using Silk.NET.Maths;

using XEngine.Runtime.RHI;
using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>Window state owned by the Android Activity/SurfaceView host.</summary>
public sealed class AndroidWindowState
{
    /// <summary>Logical window title retained for diagnostics; Android renders it via the Activity.</summary>
    public string Title { get; internal set; } = "XEngine";
    public Vector2D<int> Position { get; internal set; }
    public Vector2D<int> Size { get; internal set; } = new(1, 1);
    public Vector2D<int> FramebufferSize { get; internal set; } = new(1, 1);
    public bool IsVisible { get; internal set; } = true;
    public bool VSync { get; set; } = true;
    public bool IsFocused { get; internal set; } = true;
    public bool IsClosing { get; internal set; }
    public double FramesPerSecond { get; set; } = 60;
    public double UpdatesPerSecond { get; set; } = 60;
    public nint Handle { get; internal set; }
}

/// <summary>
/// Android window facade. The platform host owns event pumping and calls the internal lifecycle
/// methods; <see cref="Game.Run"/> remains the desktop entry point.
/// </summary>
public static class Window
{
    public static AndroidWindowState InternalWindow { get; } = new();
    public static IWindowSurface? PlatformSurface { get; internal set; }
    private static WindowSafeAreaInsets s_safeAreaInsets;
    private static Rect[] s_cutouts = Array.Empty<Rect>();

    public static event Action? Load;
    public static event Action<float>? Update;
    public static event Action<float>? Render;
    public static event Action<float>? PostRender;
    /// <summary>
    /// Optional per-tick render gate shared with the desktop Window facade. A false result keeps
    /// platform update/input processing alive while the native host skips render submission.
    /// </summary>
    public static Func<bool>? RenderRequested { get; set; }
    public static event Action<bool>? FocusChanged;
    public static event Action<Vector2D<int>>? Resize;
    public static event Action<Vector2D<int>>? FramebufferResize;
    /// <summary>Raised when the usable framebuffer rectangle changes because of resize or platform insets.</summary>
    public static event Action<WindowSafeArea>? SafeAreaChanged;
    public static event Action? Closing;
    public static event Action? BackRequested;
    public static event Action<Vector2D<int>>? Move;
    public static event Action<string[]>? FileDrop;

    /// <summary>Insets reserved by Android system bars and display cutouts, in framebuffer pixels.</summary>
    public static WindowSafeAreaInsets SafeAreaInsets => s_safeAreaInsets;

    /// <summary>Physical display cutout rectangles in bottom-left +Y up framebuffer pixels.</summary>
    public static Rect[] Cutouts => s_cutouts.Length == 0 ? Array.Empty<Rect>() : (Rect[])s_cutouts.Clone();

    internal static ReadOnlySpan<Rect> CutoutsSpan => s_cutouts;

    /// <summary>The visible, unobscured rectangle in physical framebuffer pixels.</summary>
    public static WindowSafeArea SafeArea => s_safeAreaInsets.ToSafeArea(
        InternalWindow.FramebufferSize.X,
        InternalWindow.FramebufferSize.Y);

    public static float ContentScale
    {
        get
        {
            Vector2D<int> logical = InternalWindow.Size;
            Vector2D<int> framebuffer = InternalWindow.FramebufferSize;
            return logical.X > 0 ? Math.Max(0.01f, (float)framebuffer.X / logical.X) : 1f;
        }
    }

    public static Vector2D<int> Position
    {
        get => InternalWindow.Position;
        set => InternalWindow.Position = value;
    }

    public static Vector2D<int> Size => InternalWindow.Size;
    // Same shape as the desktop facade: Window.InternalWindow is a different type per platform.
    public static Vector2D<int> FramebufferSize => InternalWindow.FramebufferSize;
    public static bool IsVisible => InternalWindow.IsVisible;

    public static bool VSync
    {
        get => InternalWindow.VSync;
        set => InternalWindow.VSync = value;
    }

    public static float FramesPerSecond
    {
        get => (float)InternalWindow.FramesPerSecond;
        set
        {
            InternalWindow.FramesPerSecond = value;
            InternalWindow.UpdatesPerSecond = value;
        }
    }

    public static nint Handle => InternalWindow.Handle;
    public static bool IsFocused => InternalWindow.IsFocused;

    public static void InitWindow(string title, int width, int height, bool vSync = true)
    {
        InternalWindow.Title = string.IsNullOrWhiteSpace(title) ? "XEngine" : title;
        InternalWindow.Size = new Vector2D<int>(Math.Max(1, width), Math.Max(1, height));
        InternalWindow.FramebufferSize = InternalWindow.Size;
        InternalWindow.VSync = vSync;
    }

    public static void Start() => throw new PlatformNotSupportedException(
        "Android games are driven by AndroidPlatformHost, not the desktop Window.Start loop.");

    public static void Stop() => InternalWindow.IsClosing = true;

    internal static void NotifySurfaceCreated(IWindowSurface surface, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(surface);
        PlatformSurface = surface;
        InternalWindow.Handle = surface.NativeHandle;
        UpdateSize(width, height);
        InternalWindow.IsClosing = false;
    }

    internal static void NotifyLoaded() => Load?.Invoke();

    internal static void NotifyFrame(float deltaTime)
    {
        Update?.Invoke(deltaTime);
        if (RenderRequested?.Invoke() == false)
            return;
        Render?.Invoke(deltaTime);
        PostRender?.Invoke(deltaTime);
    }

    internal static void NotifyFocus(bool focused)
    {
        if (InternalWindow.IsFocused == focused)
            return;
        InternalWindow.IsFocused = focused;
        FocusChanged?.Invoke(focused);
    }

    internal static void NotifySurfaceChanged(int width, int height) => UpdateSize(width, height);

    internal static void NotifySurfaceDestroyed()
    {
        PlatformSurface = null;
        InternalWindow.Handle = 0;
    }

    internal static void NotifyClosing()
    {
        InternalWindow.IsClosing = true;
        AssetLoader.Stop();
        Closing?.Invoke();
    }

    internal static bool NotifyBackRequested()
    {
        if (BackRequested == null)
            return false;
        BackRequested.Invoke();
        return true;
    }

    internal static void NotifySafeAreaInsetsChanged(WindowSafeAreaInsets insets)
    {
        if (s_safeAreaInsets == insets)
            return;
        s_safeAreaInsets = insets;
        SafeAreaChanged?.Invoke(SafeArea);
    }

    internal static void NotifySafeAreaAndCutoutsChanged(WindowSafeAreaInsets insets, Rect[]? cutouts)
    {
        Rect[] normalized = cutouts is { Length: > 0 } ? (Rect[])cutouts.Clone() : Array.Empty<Rect>();
        bool cutoutsEqual = s_cutouts.Length == normalized.Length;
        for (int i = 0; cutoutsEqual && i < normalized.Length; i++)
            cutoutsEqual = s_cutouts[i].Equals(normalized[i]);
        if (s_safeAreaInsets == insets && cutoutsEqual)
            return;
        s_safeAreaInsets = insets;
        s_cutouts = normalized;
        SafeAreaChanged?.Invoke(SafeArea);
    }

    private static void UpdateSize(int width, int height)
    {
        var size = new Vector2D<int>(Math.Max(1, width), Math.Max(1, height));
        InternalWindow.Size = size;
        InternalWindow.FramebufferSize = size;
        Resize?.Invoke(size);
        Graphics.Resize(size.X, size.Y);
        FramebufferResize?.Invoke(size);
        SafeAreaChanged?.Invoke(SafeArea);
    }
}
#endif
