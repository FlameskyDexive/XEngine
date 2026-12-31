using System.Drawing;

using XEngine.Editor.GUI;
using XEngine.Editor.GUI.Popups;
using XEngine.OrigamiUI;

namespace XEngine.Editor.Theming;

/// <summary>Material preset picker glyphs — original single-colour line art (IP-A3.4, IP-A3.0
/// style B toolbar treatment): list rails, a 2x2 tile grid, a ruled table, a barred none-marker,
/// a create plus, sliders for a preset row and solid sort wedges. All follow the theme ink; the
/// returned tint keeps the consumer's draw signature and contributes only alpha.</summary>
internal static class EditorPresetPickerIcons
{
    private static readonly EditorChromeIcon ListView = ChromeGlyph.InkLine(
        ("M2.9 4.2 H13.1", 1.6f),
        ("M2.9 8 H13.1", 1.6f),
        ("M2.9 11.8 H13.1", 1.6f)).WithArtwork("Chrome.ListView");

    private static readonly EditorChromeIcon GridView = ChromeGlyph.InkFill(
        "M3.6 2.3 H6 Q7.3 2.3 7.3 3.6 V6 Q7.3 7.3 6 7.3 H3.6 Q2.3 7.3 2.3 6 V3.6 Q2.3 2.3 3.6 2.3 Z " +
        "M10 2.3 H12.4 Q13.7 2.3 13.7 3.6 V6 Q13.7 7.3 12.4 7.3 H10 Q8.7 7.3 8.7 6 V3.6 Q8.7 2.3 10 2.3 Z " +
        "M3.6 8.7 H6 Q7.3 8.7 7.3 10 V12.4 Q7.3 13.7 6 13.7 H3.6 Q2.3 13.7 2.3 12.4 V10 Q2.3 8.7 3.6 8.7 Z " +
        "M10 8.7 H12.4 Q13.7 8.7 13.7 10 V12.4 Q13.7 13.7 12.4 13.7 H10 Q8.7 13.7 8.7 12.4 V10 Q8.7 8.7 10 8.7 Z").WithArtwork("Chrome.GridView");

    private static readonly EditorChromeIcon TableView = ChromeGlyph.InkLine(
        ("M3.6 2.5 H12.4 Q14 2.5 14 4.1 V11.9 Q14 13.5 12.4 13.5 H3.6 Q2 13.5 2 11.9 V4.1 Q2 2.5 3.6 2.5 Z", 1.4f),
        ("M2 6.1 H14", 1.2f),
        ("M8.6 6.1 V13.5", 1.2f)).WithArtwork("Chrome.TableView");

    private static readonly EditorChromeIcon None = ChromeGlyph.InkLine(
        ("M1.7 8 A6.3 6.3 0 1 0 14.3 8 A6.3 6.3 0 1 0 1.7 8 Z", 1.5f),
        ("M4.5 11.5 L11.5 4.5", 1.5f)).WithArtwork("Chrome.Ban");

    private static readonly EditorChromeIcon Create = ChromeGlyph.InkLine(
        ("M8 3.2 V12.8", 1.8f),
        ("M3.2 8 H12.8", 1.8f)).WithArtwork("Chrome.FileCirclePlus");

    private static readonly EditorChromeIcon Preset = EditorChromeIcon.Builder.OfHue(ChromeHue.Ink, mono: true)
        .Stroke("M2.8 5.4 H13.2", ChromeSlot.Accent, 1.4f)
        .Stroke("M2.8 10.6 H13.2", ChromeSlot.Accent, 1.4f)
        .Fill("M8.5 5.4 A1.9 1.9 0 1 0 12.3 5.4 A1.9 1.9 0 1 0 8.5 5.4 Z " +
              "M3.7 10.6 A1.9 1.9 0 1 0 7.5 10.6 A1.9 1.9 0 1 0 3.7 10.6 Z", ChromeSlot.Accent)
        .ToIcon().WithArtwork("Chrome.EditorPreset");

    private static readonly EditorChromeIcon SortDown = ChromeGlyph.InkFill(
        "M7.67 11.9 Q8 12.4 8.33 11.9 L12.5 5.65 Q13 4.9 12.1 4.9 L3.9 4.9 Q3 4.9 3.5 5.65 Z").WithArtwork("Chrome.SortDown");
    private static readonly EditorChromeIcon SortUp = ChromeGlyph.InkFill(
        "M7.67 4.1 Q8 3.6 8.33 4.1 L12.5 10.35 Q13 11.1 12.1 11.1 L3.9 11.1 Q3 11.1 3.5 10.35 Z").WithArtwork("Chrome.SortUp");

    internal static (IOrigamiIcon Icon, Color Tint) View(MaterialPresetViewMode mode, float dpi)
        => mode == MaterialPresetViewMode.List ? (ListView, Color.White)
            : mode == MaterialPresetViewMode.Grid ? (GridView, Color.White)
            : (TableView, Color.White);

    internal static (IOrigamiIcon Icon, Color Tint) Item(int index, float dpi)
        => index == -1 ? (None, Color.White)
            : index == -3 ? (Create, Color.White)
            : (Preset, Color.White);

    internal static (IOrigamiIcon Icon, Color Tint) Sort(bool descending, float dpi)
        => descending ? (SortDown, Color.White) : (SortUp, Color.White);
}
