using System;
using System.Runtime.InteropServices;

using Silk.NET.Windowing;
using Silk.NET.Windowing.Glfw;
using Silk.NET.Maths;

using XEngine.Vector;
using XEngine.Runtime.Platforms.macOS;

namespace XEngine.Editor.Core;

/// <summary>Reads stable monitor and per-window DPI placement metadata for workspace persistence.</summary>
internal static class EditorWindowPlacement
{
    internal static bool TryShowBehind(nint handle)
    {
        if (handle == 0) return false;
        if (OperatingSystem.IsMacOS())
        {
            nint window = MacMetalLayerBridge.GetCocoaWindow(handle);
            if (window == 0) return false;
            // NSWindowBelow relative to window zero orders behind all windows at
            // this level while keeping the current application's key window.
            OrderWindow(window, sel_registerName("orderWindow:relativeTo:"), -1, 0);
            return true;
        }
        if (OperatingSystem.IsWindows())
        {
            const uint NoSize = 1, NoMove = 2, NoActivate = 0x10, ShowWindow = 0x40;
            const int HwndBottom = 1;
            return SetWindowPos(handle, HwndBottom, 0, 0, 0, 0, NoSize | NoMove | NoActivate | ShowWindow);
        }
        return false;
    }

    [DllImport("/usr/lib/libobjc.A.dylib", CharSet = CharSet.Ansi)]
    private static extern nint sel_registerName(string name);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern void OrderWindow(nint window, nint selector, nint order, nint relativeTo);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int cx, int cy, uint flags);

    // GLFW reports client origins in screen points on macOS. Keep the native title
    // bar reachable even for drops near an edge or a disconnected display.
    internal static unsafe void ConstrainMacWindow(IWindow window)
    {
        if (!OperatingSystem.IsMacOS() || !GlfwWindowing.IsViewGlfw(window)) return;
        var glfw = GlfwWindowing.GetExistingApi(window);
        var monitors = glfw.GetMonitors(out int count);
        var pos = window.Position;
        var size = window.Size;
        glfw.GetWindowFrameSize((Silk.NET.GLFW.WindowHandle*)window.Handle,
            out int left, out int top, out int right, out int bottom);
        float bestDistance = float.PositiveInfinity;
        var placement = pos;
        for (int i = 0; i < count; i++)
        {
            glfw.GetMonitorWorkarea(monitors[i], out int x, out int y, out int w, out int h);
            if (w <= 0 || h <= 0) continue;
            float cx = pos.X + size.X * 0.5f, cy = pos.Y + size.Y * 0.5f;
            float dx = cx - Math.Clamp(cx, x, x + w);
            float dy = cy - Math.Clamp(cy, y, y + h);
            float distance = dx * dx + dy * dy;
            if (distance >= bestDistance) continue;
            bestDistance = distance;
            placement = new Vector2D<int>(
                Math.Clamp(pos.X, x + left, Math.Max(x + left, x + w - right - size.X)),
                Math.Clamp(pos.Y, y + top, Math.Max(y + top, y + h - bottom - size.Y)));
        }
        if (placement != pos) window.Position = placement;
    }

    private const uint MonitorDefaultToNearest = 2;

    public static void Apply(EditorSurfaceHost host, IWindow window)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(window);

        host.MonitorId = string.Empty;
        host.DpiScale = 1f;
        if (!OperatingSystem.IsWindows())
            return;

        nint handle = window.Native.Win32?.Item1 ?? window.Handle;
        if (handle == 0)
            return;

        nint monitor = MonitorFromWindow(handle, MonitorDefaultToNearest);
        if (monitor != 0)
        {
            var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(monitor, ref info) && !string.IsNullOrWhiteSpace(info.DeviceName))
                host.MonitorId = info.DeviceName.TrimEnd('\0');
        }

        uint dpi = GetDpiForWindow(handle);
        if (dpi != 0)
            host.DpiScale = Math.Clamp(dpi / 96f, 0.5f, 8f);
    }

    public static bool TryGetVirtualDesktopBounds(out XEngine.Vector.Rect bounds)
    {
        bounds = default;
        if (!OperatingSystem.IsWindows())
            return false;

        int x = GetSystemMetrics(VirtualDesktopX);
        int y = GetSystemMetrics(VirtualDesktopY);
        int width = GetSystemMetrics(VirtualDesktopWidth);
        int height = GetSystemMetrics(VirtualDesktopHeight);
        if (width <= 0 || height <= 0)
            return false;

        bounds = new XEngine.Vector.Rect(x, y, x + width, y + height);
        return true;
    }

    private const int VirtualDesktopX = 76;
    private const int VirtualDesktopY = 77;
    private const int VirtualDesktopWidth = 78;
    private const int VirtualDesktopHeight = 79;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public uint Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint MonitorFromWindow(nint window, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
}
