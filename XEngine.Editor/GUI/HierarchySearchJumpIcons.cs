// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.OrigamiUI;

using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI;

/// <summary>Hierarchy toolbar glyph that jumps the active query into the Search window — original
/// vector art (IP-A3.4): a lens with a jump-out arrow in the accent hue, so the same geometry
/// serves dark and light toolbars through the theme. Replaces the extracted theme bitmaps.</summary>
internal static class HierarchySearchJumpIcons
{
    // Offset magnifier (lower-left) with a clean separated jump-out arrow (upper-right) so it never
    // reads as a single crossed symbol.
    private const string Lens = "M2.2 9.4 A3.4 3.4 0 1 0 9.0 9.4 A3.4 3.4 0 1 0 2.2 9.4 Z";
    private const string Handle = "M8.1 11.9 L10.7 14.5";
    private const string JumpShaft = "M9.6 5.6 L13.6 1.8";
    private const string JumpHead = "M10.3 1.8 H13.8 V5.3";

    private static readonly EditorChromeIcon Icon = EditorChromeIcon.Builder.OfHue(ChromeHue.Blue, mono: true)
        .Stroke(Lens, ChromeSlot.Accent, 1.45f)
        .Stroke(Handle, ChromeSlot.Accent, 1.65f)
        .Stroke(JumpShaft, ChromeSlot.Accent, 1.4f)
        .Stroke(JumpHead, ChromeSlot.Accent, 1.4f)
        .ToIcon().WithArtwork("Chrome.SearchJump");

    /// <summary>The toolbar glyph. The toolbar background keeps the call signature of the bitmap
    /// loader this replaces; the vector glyph is theme-tinted and crisp at every dpi, so both
    /// parameters only guard against nonsense input.</summary>
    internal static IStableOrigamiIcon Get(float dpiScale, Color toolbarBackground)
    {
        if (!float.IsFinite(dpiScale) || dpiScale <= 0f)
            throw new ArgumentOutOfRangeException(nameof(dpiScale));
        return Icon;
    }
}
