using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.Quill;
using XEngine.Vector;
using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.SceneView;

internal enum SceneDrawModeIcon { Wireframe, ShadedWireframe, Unlit, Shaded, Debug }

/// <summary>Original monochrome vector draw-mode glyphs (Resources/Icons/svg/Chrome),
/// cached per mode; the caller tints — the active mode uses the theme colour.</summary>
internal static class SceneDrawModeIcons
{
    private static readonly IOrigamiIcon?[] Icons = new IOrigamiIcon?[10];
    internal static string ResourceName(SceneDrawModeIcon kind, bool active, float dpi)
        => "Chrome." + kind + (active ? "Active" : "");

    internal static IOrigamiIcon Get(SceneDrawModeIcon kind, bool active, float dpi)
    {
        int slot = (int)kind * 2 + (active ? 1 : 0);
        return Icons[slot] ??= Create(kind, active);
    }

    private static IOrigamiIcon Create(SceneDrawModeIcon kind, bool active)
    {
        string name = kind switch
        {
            SceneDrawModeIcon.Wireframe => "DrawWireframe",
            SceneDrawModeIcon.ShadedWireframe => "DrawShadedWireframe",
            SceneDrawModeIcon.Unlit => "DrawUnlit",
            SceneDrawModeIcon.Shaded => "DrawShaded",
            _ => "DrawDebug",
        };
        return EditorVectorIcon.TryLoad("Chrome." + name, EditorTheme.Ink400)
            ?? SceneViewIcons.Glyph(EditorIcons.Cube);
    }
}
