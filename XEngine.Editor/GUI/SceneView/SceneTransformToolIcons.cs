using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.Quill;
using XEngine.Vector;
using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.SceneView;

internal enum SceneTransformToolIcon { Move, Rotate, Scale, Rect, Transform, Hand }

/// <summary>Original monochrome vector transform-tool glyphs (Resources/Icons/svg/Chrome),
/// cached per state; the caller tints — active tools use the theme accent.</summary>
internal static class SceneTransformToolIcons
{
    private static readonly IOrigamiIcon?[] Icons = new IOrigamiIcon?[12];
    internal static string ResourceName(SceneTransformToolIcon tool, bool active, float dpi)
        => tool == SceneTransformToolIcon.Hand ? "Chrome.HandTool" : "Chrome." + tool + "Tool";

    internal static IOrigamiIcon Get(SceneTransformToolIcon tool, bool active, float dpi)
    {
        int slot = (int)tool * 2 + (active ? 1 : 0);
        return Icons[slot] ??= Create(tool);
    }

    private static IOrigamiIcon Create(SceneTransformToolIcon tool)
    {
        if (tool == SceneTransformToolIcon.Hand)
            return EditorRasterIcon.TryLoad("Chrome.HandTool") ?? SceneViewIcons.Glyph(EditorIcons.Hand);
        string name = tool switch
        {
            SceneTransformToolIcon.Move => "MoveTool",
            SceneTransformToolIcon.Rotate => "RotateTool",
            SceneTransformToolIcon.Scale => "ScaleTool",
            SceneTransformToolIcon.Rect => "RectTool",
            _ => "TransformTool",
        };
        return EditorVectorIcon.TryLoad("Chrome." + name, EditorTheme.Ink300)
            ?? SceneViewIcons.Glyph(EditorIcons.ArrowsUpDownLeftRight);
    }
}
