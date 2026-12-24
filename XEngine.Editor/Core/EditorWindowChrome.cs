// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

using Silk.NET.Windowing;

namespace XEngine.Editor.Core;

/// <summary>
/// Win32 chrome: Unity 7.0 Beta (7000.0.0b1) dark DWM caption (#141414 / #D2D2D2) matching the
/// unified dark menu bar + main toolbar, plus a #323232 class erase brush so idle-skip presents
/// and HWND recreate do not flash white over the dark editor body. Supports live Light-mode switch.
/// </summary>
internal static class EditorWindowChrome
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwaTextColor = 36;
    private const int WmSetIcon = 0x0080;
    private const int WmNcDestroy = 0x0082;
    private const int WmEraseBkgnd = 0x0014;
    private const nint IconSmall = 0;
    private const nint IconBig = 1;
    private const int GclpHbrBackground = -10;
    private const int GwlpWndProc = -4;

    // COLORREF 0x00BBGGRR for Unity 7.0 Beta Dark body (#323232) and unified obsidian header (#141414).
    internal const int ClientEraseColor = unchecked((int)0x00323232);
    internal const int CaptionColor = unchecked((int)0x00141414);
    internal const int CaptionTextColor = unchecked((int)0x00D2D2D2);

    internal const int LightClientEraseColor = unchecked((int)0x00D7D7D7);
    internal const int LightCaptionColor = unchecked((int)0x00EBEBEB);
    internal const int LightCaptionTextColor = unchecked((int)0x00090909);

    private static nint s_iconLarge;
    private static nint s_iconSmall;
    private static bool s_iconResolved;
    private static nint s_clientEraseBrush;
    private static WndProc? s_eraseProc;
    private static readonly Dictionary<nint, nint> s_prevWndProcs = new();

    private delegate nint WndProc(nint hWnd, uint msg, nint wParam, nint lParam);

    public static void Apply(IWindow? window)
    {
        if (window == null) return;
        ApplyCaption(window);
        ApplyClientEraseBrush(window);
        HookEraseBackground(window);
        XEngine.Runtime.Window.ApplyEditorIcon(window);
        ApplyWin32Icon(window);
    }

    public static void ApplyCaption(IWindow window) => ApplyCaption(window, Theming.EditorTheme.IsLight);

    public static void ApplyCaption(IWindow window, bool isLight)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;
        nint hwnd = window.Native?.Win32?.Hwnd ?? 0;
        if (hwnd == 0) return;

        // Unity 7.0 Beta uses dark DWM titlebar (#141414) in Dark mode and light (#EBEBEB) in Light mode.
        int darkMode = isLight ? 0 : 1;
        DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref darkMode, sizeof(int));
        int caption = isLight ? LightCaptionColor : CaptionColor;
        DwmSetWindowAttribute(hwnd, DwmwaCaptionColor, ref caption, sizeof(int));
        int text = isLight ? LightCaptionTextColor : CaptionTextColor;
        DwmSetWindowAttribute(hwnd, DwmwaTextColor, ref text, sizeof(int));
    }

    private static void ApplyClientEraseBrush(IWindow window)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;
        nint hwnd = window.Native?.Win32?.Hwnd ?? 0;
        if (hwnd == 0) return;
        if (s_clientEraseBrush == 0)
            s_clientEraseBrush = CreateSolidBrush(ClientEraseColor);
        if (s_clientEraseBrush == 0) return;
        SetClassLongPtr(hwnd, GclpHbrBackground, s_clientEraseBrush);
    }

    private static void HookEraseBackground(IWindow window)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;
        nint hwnd = window.Native?.Win32?.Hwnd ?? 0;
        if (hwnd == 0 || s_prevWndProcs.ContainsKey(hwnd)) return;
        s_eraseProc ??= EraseWndProc;
        nint prev = SetWindowLongPtr(hwnd, GwlpWndProc, Marshal.GetFunctionPointerForDelegate(s_eraseProc));
        if (prev != 0)
            s_prevWndProcs[hwnd] = prev;
    }

    private static nint EraseWndProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == WmEraseBkgnd)
            return 1;
        if (!s_prevWndProcs.TryGetValue(hWnd, out nint prev) || prev == 0)
            return DefWindowProc(hWnd, msg, wParam, lParam);
        SceneLookInput.Message(hWnd, msg, lParam);
        if (msg == WmNcDestroy)
            s_prevWndProcs.Remove(hWnd);
        return CallWindowProc(prev, hWnd, msg, wParam, lParam);
    }

    private static void ApplyWin32Icon(IWindow window)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;
        nint hwnd = window.Native?.Win32?.Hwnd ?? 0;
        if (hwnd == 0) return;
        EnsureProcessIcons();
        if (s_iconSmall != 0)
            SendMessage(hwnd, WmSetIcon, IconSmall, s_iconSmall);
        if (s_iconLarge != 0)
            SendMessage(hwnd, WmSetIcon, IconBig, s_iconLarge);
    }

    private static void EnsureProcessIcons()
    {
        if (s_iconResolved) return;
        s_iconResolved = true;
        string? path = Environment.ProcessPath;
        if (string.IsNullOrEmpty(path)) return;
        ExtractIconEx(path, 0, out s_iconLarge, out s_iconSmall, 1);
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int value, int size);

    [DllImport("user32.dll")]
    private static extern nint SendMessage(nint hWnd, int msg, nint wParam, nint lParam);

    [DllImport("user32.dll", EntryPoint = "SetClassLongPtrW")]
    private static extern nint SetClassLongPtr(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll", EntryPoint = "CallWindowProcW")]
    private static extern nint CallWindowProc(nint lpPrevWndFunc, nint hWnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
    private static extern nint DefWindowProc(nint hWnd, uint msg, nint wParam, nint lParam);

    [DllImport("gdi32.dll")]
    private static extern nint CreateSolidBrush(int crColor);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string lpszFile, int nIconIndex, out nint phiconLarge, out nint phiconSmall, uint nIcons);
}
