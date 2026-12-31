using XEngine.Editor.GUI;
using XEngine.OrigamiUI;

namespace XEngine.Editor.Theming;

/// <summary>Dropdown field arrow — an original single-colour chevron (IP-A3.4) that follows the
/// theme ink at draw time. The dpi scale is accepted for the interface; vector art is crisp at
/// every scale.</summary>
internal sealed class EditorPopupIcons : IOrigamiPopupIcons
{
    internal static readonly EditorPopupIcons Instance = new();

    private static readonly EditorChromeIcon Arrow = ChromeGlyph.InkLine(("M4.5 6.3 L8 9.8 L11.5 6.3", 1.7f)).WithArtwork("Chrome.CaretDown");

    private EditorPopupIcons() { }

    public IOrigamiIcon? GetArrow(float dpiScale) => Arrow;
}
