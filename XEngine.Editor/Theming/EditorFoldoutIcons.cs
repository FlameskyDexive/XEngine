using XEngine.Editor.GUI;
using XEngine.OrigamiUI;

namespace XEngine.Editor.Theming;

/// <summary>Inspector foldout disclosure chevrons — original line glyphs (IP-A3.4). Six states:
/// collapsed points right, expanded points down; pressed and focused take the accent hue (pressed
/// draws heavier), normal states the theme ink. Hover intentionally mirrors normal because the
/// foldout's GUIStyle has no hover art.</summary>
internal sealed class EditorFoldoutIcons : IOrigamiDpiAwareFoldoutIcons
{
    internal static readonly EditorFoldoutIcons Instance = new();

    private const string Collapsed = "M6.1 4.1 L10 8 L6.1 11.9";
    private const string Expanded = "M4.1 6.1 L8 10 L11.9 6.1";

    private static readonly EditorChromeIcon[] States =
    {
        ChromeGlyph.Line(ChromeHue.Ink, (Collapsed, 1.7f)).WithArtwork("Chrome.ChevronRight"), // normal
        ChromeGlyph.Line(ChromeHue.Blue, (Collapsed, 2.1f)).WithArtwork("Chrome.ChevronRight"), // active (pressed)
        ChromeGlyph.Line(ChromeHue.Blue, (Collapsed, 1.7f)).WithArtwork("Chrome.ChevronRight"), // focus
        ChromeGlyph.Line(ChromeHue.Ink, (Expanded, 1.7f)).WithArtwork("Chrome.ChevronDown"), // on
        ChromeGlyph.Line(ChromeHue.Blue, (Expanded, 2.1f)).WithArtwork("Chrome.ChevronDown"), // active-on
        ChromeGlyph.Line(ChromeHue.Blue, (Expanded, 1.7f)).WithArtwork("Chrome.ChevronDown"), // focus-on
    };

    private EditorFoldoutIcons() { }

    public IOrigamiIcon? GetIcon(bool expanded, bool pressed, bool focused)
        => GetIcon(expanded, pressed, focused, 1f);

    public IOrigamiIcon? GetIcon(bool expanded, bool pressed, bool focused, float dpiScale)
        => States[Index(expanded, pressed, focused)];

    private static int Index(bool expanded, bool pressed, bool focused)
        => (expanded ? 1 : 0) * 3 + (pressed ? 1 : focused ? 2 : 0);
}
