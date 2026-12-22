using System;
using System.Collections.Generic;
using Silk.NET.GLFW;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Silk.NET.Windowing.Glfw;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.Vector;

namespace XEngine.Editor.Core;

internal sealed partial class EditorNativeSurfaceManager
{
    private readonly Dictionary<int, (IWindow Window, nint Handle, Vector2D<int> Minimum)> _appliedMinimumSizes = new();
    private Glfw? _minimumSizeGlfw;

    internal static Vector2D<int> ComputeMinimumClientSize(EditorSurfaceHost host)
    {
        bool mainHost = host.Id == 0;
        // Unity's focused PropertyEditor keeps its 50px client minimum; other detached
        // editor windows retain the general 80px minimum.
        float detachedMinimumHeight = !mainHost && IsDedicatedPropertiesHost(host.DockSpace) ? 50f : 80f;
        return ComputeMinimumClientSize(
            host.DockSpace.MeasureMinimumSize(EditorTheme.OrigamiTheme.Metrics.SplitterSize),
            mainHost, EditorTheme.UserScale, detachedMinimumHeight);
    }

    internal static Vector2D<int> ComputeMinimumClientSize(Float2 dockMinimum, bool mainHost, float userScale)
        => ComputeMinimumClientSize(dockMinimum, mainHost, userScale, detachedMinimumHeight: 80f);

    private static Vector2D<int> ComputeMinimumClientSize(
        Float2 dockMinimum, bool mainHost, float userScale, float detachedMinimumHeight)
    {
        float scale = float.IsFinite(userScale) ? MathF.Max(.01f, userScale) : 1f;
        float pad = mainHost ? 2 * EditorTheme.DockPadding : 0;
        float chromeHeight = mainHost ? EditorTheme.MenuBarHeight + EditorTheme.ToolbarHeight + EditorTheme.StatusBarHeight + pad : 0;
        float minimumHeight = MathF.Max(mainHost ? 80 : detachedMinimumHeight, dockMinimum.Y + chromeHeight);
        return new Vector2D<int>(ClientExtent(MathF.Max(150, dockMinimum.X + pad), scale),
            ClientExtent(minimumHeight, scale));
    }

    private static bool IsDedicatedPropertiesHost(DockSpace dockSpace)
    {
        if (dockSpace.FloatingWindows.Count != 0) return false;
        DockNode root = dockSpace.Root;
        return root.IsLeaf && root.Tabs is { Count: 1 } tabs
            && tabs[0] is PropertiesPanel { IsOpen: true };
    }

    private static int ClientExtent(float extent, float scale)
        => (int)Math.Clamp(Math.Ceiling((double)extent * scale), 1, int.MaxValue);

    private unsafe void SynchronizeMinimumSize(EditorSurfaceHost host)
    {
        IWindow? window = host.NativeWindow;
        if (window == null || window.IsClosing || window.Handle == 0 || !GlfwWindowing.IsViewGlfw(window)) return;
        Vector2D<int> minimum = ComputeMinimumClientSize(host);
        if (!_appliedMinimumSizes.TryGetValue(host.Id, out var applied)
            || !ReferenceEquals(applied.Window, window) || applied.Handle != window.Handle || applied.Minimum != minimum)
        {
            _minimumSizeGlfw ??= Glfw.GetApi();
            _minimumSizeGlfw.SetWindowSizeLimits((WindowHandle*)window.Handle, minimum.X, minimum.Y, Glfw.DontCare, Glfw.DontCare);
            _appliedMinimumSizes[host.Id] = (window, window.Handle, minimum);
        }
        // GLFW limits affect native dragging. Programmatic resize/old bounds may still
        // be below them; grow Normal clients without restoring a maximized/minimized host.
        if (window.WindowState == WindowState.Normal)
        {
            Vector2D<int> size = window.Size;
            int width = Math.Max(size.X, minimum.X), height = Math.Max(size.Y, minimum.Y);
            if (width != size.X || height != size.Y) window.Size = new Vector2D<int>(width, height);
        }
    }
}
