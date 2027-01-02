// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;
using System.Runtime.InteropServices;

namespace XEngine.Runtime.Platforms.macOS;

/// <summary>Sets the Dock icon even when the editor runs outside an app bundle.</summary>
internal static class MacApplicationIcon
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    // Called on the window thread after GLFW has initialized AppKit.
    internal static void Apply(string fileName)
    {
        if (!OperatingSystem.IsMacOS()) return;
        // Bundled editors use CFBundleIconFile. Loose builds ship the same ICNS beside the executable.
        string path = Path.Combine(AppContext.BaseDirectory, fileName);
        if (!File.Exists(path)) return;
        nint app = Send(objc_getClass("NSApplication"), sel_registerName("sharedApplication"));
        if (app == 0) return;

        nint file = CreateString(objc_getClass("NSString"), sel_registerName("stringWithUTF8String:"), path);
        if (file == 0) return;

        nint image = Send(Send(objc_getClass("NSImage"), sel_registerName("alloc")),
            sel_registerName("initWithContentsOfFile:"), file);
        if (image == 0) return;
        SetIcon(app, sel_registerName("setApplicationIconImage:"), image);
        Release(image, sel_registerName("release"));
    }

    [DllImport(ObjC, CharSet = CharSet.Ansi)]
    private static extern nint objc_getClass(string name);

    [DllImport(ObjC, CharSet = CharSet.Ansi)]
    private static extern nint sel_registerName(string name);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector, nint arg);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint CreateString(nint receiver, nint selector, [MarshalAs(UnmanagedType.LPUTF8Str)] string text);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SetIcon(nint receiver, nint selector, nint image);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void Release(nint receiver, nint selector);
}
