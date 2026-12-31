using XEngine.Editor.GUI;
using XEngine.OrigamiUI;

namespace XEngine.Editor.Theming;

/// <summary>Inspector component-header buttons — original line glyphs (IP-A3.4): a vertical kebab
/// for the context menu and a two-slider glyph for the preset picker, both in the theme ink with
/// the caller's tint contributing only its alpha.</summary>
internal static class EditorComponentHeaderIcons
{
    private static readonly EditorChromeIcon Popup = ChromeGlyph.InkFill(
        "M6.8 3.5 A1.2 1.2 0 1 0 9.2 3.5 A1.2 1.2 0 1 0 6.8 3.5 Z " +
        "M6.8 8 A1.2 1.2 0 1 0 9.2 8 A1.2 1.2 0 1 0 6.8 8 Z " +
        "M6.8 12.5 A1.2 1.2 0 1 0 9.2 12.5 A1.2 1.2 0 1 0 6.8 12.5 Z").WithArtwork("Chrome.EllipsisVertical");

    private static readonly EditorChromeIcon Preset = EditorChromeIcon.Builder.OfHue(ChromeHue.Ink, mono: true)
        .Stroke("M2.8 5.4 H13.2", ChromeSlot.Accent, 1.4f)
        .Stroke("M2.8 10.6 H13.2", ChromeSlot.Accent, 1.4f)
        .Fill("M8.5 5.4 A1.9 1.9 0 1 0 12.3 5.4 A1.9 1.9 0 1 0 8.5 5.4 Z " +
              "M3.7 10.6 A1.9 1.9 0 1 0 7.5 10.6 A1.9 1.9 0 1 0 3.7 10.6 Z", ChromeSlot.Accent)
        .ToIcon().WithArtwork("Chrome.EditorPreset");

    /// <summary>The header button glyph for a ComponentHeader slot name ("Popup" / "Preset").</summary>
    internal static IOrigamiIcon? For(string slot) => slot switch
    {
        "Popup" => Popup,
        "Preset" => Preset,
        _ => null,
    };
}
