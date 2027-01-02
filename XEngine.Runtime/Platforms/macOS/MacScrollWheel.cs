// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Runtime.InteropServices;

namespace XEngine.Runtime.Platforms.macOS;

internal static class MacScrollWheel
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private const nuint ScrollWheelEvent = 22; // NSEventTypeScrollWheel
    private static readonly nint s_application = Send(objc_getClass("NSApplication"), sel_registerName("sharedApplication"));
    private static readonly nint s_currentEvent = sel_registerName("currentEvent");
    private static readonly nint s_type = sel_registerName("type");
    private static readonly nint s_hasPreciseDeltas = sel_registerName("hasPreciseScrollingDeltas");
    private static readonly nint s_scrollingDeltaY = sel_registerName("scrollingDeltaY");
    private static readonly nint s_deltaY = sel_registerName("deltaY");
    private static readonly nint s_phase = sel_registerName("phase");
    private static readonly nint s_momentumPhase = sel_registerName("momentumPhase");

    // GLFW invokes the callback synchronously inside -scrollWheel:. Only then
    // can we recover the units and gesture phase that its numeric offset loses.
    internal static float ReadDelta(float fallback, out bool precise)
    {
        precise = false;
        nint evt = Send(s_application, s_currentEvent);
        if (evt == 0 || GetUInt(evt, s_type) != ScrollWheelEvent) return fallback;

        // Both values already respect the user's natural scrolling preference.
        precise = GetBool(evt, s_hasPreciseDeltas) != 0;
        if (!precise) return (float)GetDouble(evt, s_deltaY);

        // Keep system pan and momentum one-to-one at the default 30-point UI
        // step. A precise wheel without gesture phases uses 32 points per line.
        bool pan = GetUInt(evt, s_phase) != 0 || GetUInt(evt, s_momentumPhase) != 0;
        return (float)GetDouble(evt, s_scrollingDeltaY) / (pan ? 30f : 32f);
    }

    [DllImport(ObjC, CharSet = CharSet.Ansi)]
    private static extern nint objc_getClass(string name);

    [DllImport(ObjC, CharSet = CharSet.Ansi)]
    private static extern nint sel_registerName(string name);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nuint GetUInt(nint receiver, nint selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern byte GetBool(nint receiver, nint selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern double GetDouble(nint receiver, nint selector);
}
