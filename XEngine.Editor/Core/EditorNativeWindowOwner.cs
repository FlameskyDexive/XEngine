// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Runtime.InteropServices;
using XEngine.Runtime.Platforms.macOS;

namespace XEngine.Editor.Core;

/// <summary>
/// Owned-window helpers so floating editor windows stay above the main editor.
/// macOS uses AppKit child windows, Windows uses GWLP_HWNDPARENT.
/// </summary>
internal static class EditorNativeWindowOwner
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    [DllImport(ObjC, CharSet = CharSet.Ansi)]
    private static extern nint sel_registerName(string name);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void AddChildWindow(nint parent, nint selector, nint child, nint order);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void RemoveChildWindow(nint parent, nint selector, nint child);

    internal static void SetMacChildWindow(nint parentHandle, nint childHandle, bool attach)
    {
        if (!OperatingSystem.IsMacOS() || !CanAssignOwner(childHandle, parentHandle)) return;
        nint parent = MacMetalLayerBridge.GetCocoaWindow(parentHandle);
        nint child = MacMetalLayerBridge.GetCocoaWindow(childHandle);
        if (!CanAssignOwner(child, parent)) return;
        if (attach)
            AddChildWindow(parent, sel_registerName("addChildWindow:ordered:"), child, 1); // NSWindowAbove
        else
            RemoveChildWindow(parent, sel_registerName("removeChildWindow:"), child);
    }

    // GWLP_HWNDPARENT (-8): sets owner for top-level windows, not WS_CHILD parent.
    private const int GwlpHwndParent = -8;

    /// <summary>Rejects null/zero handles and self-ownership before touching Win32.</summary>
    public static bool CanAssignOwner(nint child, nint owner) =>
        child != nint.Zero && owner != nint.Zero && child != owner;

    /// <summary>
    /// Assigns <paramref name="owner"/> as the Win32 owner of <paramref name="child"/>.
    /// No-op on non-Windows. Call once while the child is still hidden and again after
    /// show — GLFW may overwrite <c>GWLP_HWNDPARENT</c> when making the window visible.
    /// </summary>
    public static bool TryAssignOwner(nint child, nint owner)
    {
        if (!CanAssignOwner(child, owner))
            return false;
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return false;

        SetWindowLongPtr(child, GwlpHwndParent, owner);
        return GetWindowLongPtr(child, GwlpHwndParent) == owner;
    }

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern nint GetWindowLongPtr(nint hWnd, int nIndex);
}
