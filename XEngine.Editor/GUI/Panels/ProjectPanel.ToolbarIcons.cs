using XEngine.Editor.Theming;
using XEngine.OrigamiUI;

namespace XEngine.Editor.GUI.Panels;

/// <summary>ProjectBrowser's FilterByType/FilterByLabel toolbar glyphs (IP-A3.5a): original vector
/// glyphs from the shared catalog, tinted by the theme at draw time. One artwork serves every DPI,
/// and each glyph aspect-fits and centres itself in whatever slot the toolbar gives it.</summary>
internal static class ProjectFilterToolbarIcons
{
    internal static IOrigamiIcon Get(bool label, float dpi)
        => label ? EditorProjectIcons.FilterByLabel : EditorProjectIcons.FilterByType;
}
