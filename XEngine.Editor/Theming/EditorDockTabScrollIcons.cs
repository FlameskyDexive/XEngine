using XEngine.Editor.GUI;
using XEngine.OrigamiUI;

namespace XEngine.Editor.Theming;

/// <summary>Dock tab-bar scroll chevrons — original single-colour line glyphs (IP-A3.4). The
/// chevron follows the theme ink at draw time and stays crisp at every DPI, so the dpi scale is
/// accepted for the interface but no longer selects a separate bitmap.</summary>
internal sealed class EditorDockTabScrollIcons : IOrigamiDockTabScrollIcons
{
    internal static readonly EditorDockTabScrollIcons Instance = new();

    private static readonly EditorChromeIcon ScrollLeft = ChromeGlyph.InkLine(("M9.6 4.3 L5.8 8 L9.6 11.7", 1.8f)).WithArtwork("Chrome.ChevronLeft");
    private static readonly EditorChromeIcon ScrollRight = ChromeGlyph.InkLine(("M6.4 4.3 L10.2 8 L6.4 11.7", 1.8f)).WithArtwork("Chrome.ChevronRight");

    private EditorDockTabScrollIcons() { }

    public IOrigamiIcon? GetArrow(bool right, float dpiScale) => right ? ScrollRight : ScrollLeft;
}
