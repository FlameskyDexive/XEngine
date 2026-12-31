using XEngine.Editor.GUI;
using XEngine.OrigamiUI;

namespace XEngine.Editor.Theming;

/// <summary>Layer panel toolbar glyphs — original line art (IP-A3.4): an additive plus and an
/// eight-tooth gear with its hub knocked out (the IP-A3.0 settings-glyph family), both in the
/// theme ink with the caller's tint contributing only its alpha.</summary>
internal static class EditorLayerIcons
{
    internal static readonly EditorChromeIcon Add = ChromeGlyph.InkLine(
        ("M8 3.4 V12.6", 1.8f),
        ("M3.4 8 H12.6", 1.8f)).WithArtwork("Chrome.Plus");

    internal static readonly EditorChromeIcon Settings = ChromeGlyph.InkFill(
        "M13.3 8 L14.84 8.92 L14.67 9.77 L12.9 10.03 L11.75 11.75 L12.19 13.49 L11.47 13.97 " +
        "L10.03 12.9 L8 13.3 L7.08 14.84 L6.23 14.67 L5.97 12.9 L4.25 11.75 L2.51 12.19 " +
        "L2.03 11.47 L3.1 10.03 L2.7 8 L1.16 7.08 L1.33 6.23 L3.1 5.97 L4.25 4.25 L3.81 2.51 " +
        "L4.53 2.03 L5.97 3.1 L8 2.7 L8.92 1.16 L9.77 1.33 L10.03 3.1 L11.75 4.25 L13.49 3.81 " +
        "L13.97 4.53 L12.9 5.97 Z " +
        "M5.8 8 A2.2 2.2 0 1 0 10.2 8 A2.2 2.2 0 1 0 5.8 8 Z").WithArtwork("Chrome.Gear");

    /// <summary>The glyph for a layer-panel toolbar slot name ("Add" / "Settings").</summary>
    internal static IOrigamiIcon? For(string slot) => slot switch
    {
        "Add" => Add,
        "Settings" => Settings,
        _ => null,
    };
}
