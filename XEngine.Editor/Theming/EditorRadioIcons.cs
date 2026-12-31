using XEngine.Editor.GUI;
using XEngine.OrigamiUI;

namespace XEngine.Editor.Theming;

/// <summary>Radio glyphs — original art (IP-A3.4, 16-unit grid): an accent ring with a deep-tone
/// dot when on; pressed ("Active") states invert the tones for a lighter ring. The glyph follows
/// the editor theme; the caller's tint contributes its alpha (disabled dimming).</summary>
internal static class EditorRadioIcons
{
    private const string Ring = "M1.7 8 A6.3 6.3 0 1 0 14.3 8 A6.3 6.3 0 1 0 1.7 8 Z " +
        "M3.2 8 A4.8 4.8 0 1 0 12.8 8 A4.8 4.8 0 1 0 3.2 8 Z";
    private const string Dot = "M5.1 8 A2.9 2.9 0 1 0 10.9 8 A2.9 2.9 0 1 0 5.1 8 Z";

    private static readonly EditorChromeIcon Off = ChromeGlyph.Duotone(ChromeHue.Ink, (Ring, ChromeSlot.Accent)).WithArtwork("Chrome.RadioOff");
    private static readonly EditorChromeIcon OffActive = ChromeGlyph.Duotone(ChromeHue.Blue, (Ring, ChromeSlot.Accent)).WithArtwork("Chrome.RadioOff");
    private static readonly EditorChromeIcon On = ChromeGlyph.Duotone(ChromeHue.Blue, (Ring, ChromeSlot.Accent), (Dot, ChromeSlot.Body)).WithArtwork("Chrome.RadioOn");
    private static readonly EditorChromeIcon OnActive = ChromeGlyph.Duotone(ChromeHue.Blue, (Ring, ChromeSlot.Face), (Dot, ChromeSlot.Body)).WithArtwork("Chrome.RadioOn");

    /// <summary>The glyph for one radio state. The dpi scale is accepted for call-site symmetry;
    /// vector art is already crisp at every scale.</summary>
    internal static IOrigamiIcon Get(bool on, bool active, float dpiScale = 1f)
        => on ? active ? OnActive : On : active ? OffActive : Off;
}
