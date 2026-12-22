using XEngine.Editor.GUI;
using XEngine.OrigamiUI;

namespace XEngine.Editor.Theming;

/// <summary>Compact property checkbox glyphs — original line/duotone art (IP-A3.4, 16-unit grid
/// drawn in the 14px slot): an off ring in the theme ink, an on box filled with the accent and a
/// deep-tone check or dash, a lighter box for hover, an outer accent ring for focus. The glyph
/// follows the editor theme; the caller's tint contributes its alpha (disabled dimming).</summary>
internal sealed class EditorCheckboxIcons : IOrigamiDpiAwareCheckboxIcons
{
    internal static readonly EditorCheckboxIcons Instance = new();

    private const string Ring = "M4.8 1.2 H10.4 Q14.8 1.2 14.8 4.8 V11.2 Q14.8 14.8 10.4 14.8 " +
        "H4.8 Q1.2 14.8 1.2 11.2 V4.8 Q1.2 1.2 4.8 1.2 Z " +
        "M5.1 2.7 H10.9 Q13.3 2.7 13.3 5.1 V10.9 Q13.3 13.3 10.9 13.3 H5.1 Q2.7 13.3 2.7 10.9 " +
        "V5.1 Q2.7 2.7 5.1 2.7 Z";
    private const string Box = "M5 1.7 H11 Q14.3 1.7 14.3 5 V11 Q14.3 14.3 11 14.3 H5 " +
        "Q1.7 14.3 1.7 11 V5 Q1.7 1.7 5 1.7 Z";
    private const string FocusRing = "M5.1 0.7 H10.9 Q15.3 0.7 15.3 5.1 V10.9 Q15.3 15.3 10.9 15.3 " +
        "H5.1 Q0.7 15.3 0.7 10.9 V5.1 Q0.7 0.7 5.1 0.7 Z";
    private const string Check = "M4.7 8.2 L6.9 10.4 L11.4 5.4";
    private const string Dash = "M5.2 8 H10.8";

    private static readonly EditorChromeIcon[] States =
    {
        EditorChromeIcon.Builder.OfHue(ChromeHue.Ink, mono: true).Fill(Ring, ChromeSlot.Accent).ToIcon(),              // normal
        EditorChromeIcon.Builder.OfHue(ChromeHue.InkStrong, mono: true).Fill(Ring, ChromeSlot.Accent).ToIcon(),        // hover
        EditorChromeIcon.Builder.OfHue(ChromeHue.Blue, mono: true)                                                     // focus
            .Fill(Ring, ChromeSlot.Accent).Stroke(FocusRing, ChromeSlot.Accent, 1f).ToIcon(),
        On(ChromeSlot.Accent, withFocusRing: false),                                                                   // on
        On(ChromeSlot.Face, withFocusRing: false),                                                                     // on-hover
        On(ChromeSlot.Accent, withFocusRing: true),                                                                    // on-focus
        Marked(Dash, ChromeSlot.Accent, withFocusRing: false),                                                         // mixed
        Marked(Dash, ChromeSlot.Face, withFocusRing: false),                                                           // mixed-hover
        Marked(Dash, ChromeSlot.Accent, withFocusRing: true),                                                          // mixed-focus
    };

    private EditorCheckboxIcons() { }

    public IOrigamiIcon? GetIcon(bool value, bool mixed, bool hovered, bool focused)
        => GetIcon(value, mixed, hovered, focused, 1f);

    public IOrigamiIcon? GetIcon(bool value, bool mixed, bool hovered, bool focused, float dpiScale)
        => States[(mixed ? 6 : value ? 3 : 0) + (focused ? 2 : hovered ? 1 : 0)];

    private static EditorChromeIcon On(ChromeSlot fill, bool withFocusRing) => Marked(Check, fill, withFocusRing);

    private static EditorChromeIcon Marked(string mark, ChromeSlot fill, bool withFocusRing)
    {
        var builder = EditorChromeIcon.Builder.OfHue(ChromeHue.Blue, mono: false)
            .Fill(Box, fill)
            .Stroke(mark, ChromeSlot.Body, 2f);
        return withFocusRing ? builder.Stroke(FocusRing, ChromeSlot.Accent, 1f).ToIcon() : builder.ToIcon();
    }
}
