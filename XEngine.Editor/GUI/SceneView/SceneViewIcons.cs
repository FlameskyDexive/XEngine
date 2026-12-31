// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Editor.Theming;
using XEngine.OrigamiUI;

namespace XEngine.Editor.GUI.SceneView;

/// <summary>Original scene controls. Each overlay has its own silhouette even when collapsed.</summary>
internal static class SceneViewIcons
{
    private const string Chrome = "Chrome.";

    public static IOrigamiIcon Pivot => Vector("HandlePivot");
    public static IOrigamiIcon Center => Vector("HandleCenter");
    public static IOrigamiIcon Local => Vector("HandleLocal");
    public static IOrigamiIcon Global => Vector("HandleGlobal");
    public static IOrigamiIcon Grid => Vector("Grid");
    public static IOrigamiIcon Snap => Vector("Snap");
    public static IOrigamiIcon Audio => Vector("AudioOn");
    public static IOrigamiIcon Overlays => Vector("OverlayMenu");
    public static IOrigamiIcon Tools => Vector("SceneViewTools");
    public static IOrigamiIcon ToolSettings => Vector("ToolSettings");
    public static IOrigamiIcon ViewOptions => Vector("ViewOptions");
    public static IOrigamiIcon DrawModes => Vector("DrawShaded");
    public static IOrigamiIcon GridAndSnap => Vector("GridAndSnap");
    public static IOrigamiIcon CameraPreview => Vector("CameraPreview");
    public static IOrigamiIcon Caret => Vector("Caret");
    public static IOrigamiIcon Move => Vector("MoveTool");
    public static IOrigamiIcon Rotate => Vector("RotateTool");
    public static IOrigamiIcon Scale => Vector("ScaleTool");
    internal static string UniversalResourceName(bool active, float dpi)
        => SceneTransformToolIcons.ResourceName(SceneTransformToolIcon.Transform, active, dpi);
    public static IOrigamiIcon Universal(bool active, float dpi)
        => SceneTransformToolIcons.Get(SceneTransformToolIcon.Transform, active, dpi);
    public static IOrigamiIcon Camera => Vector("Camera");
    public static IOrigamiIcon Fx => Vector("Effects");
    public static IOrigamiIcon Ellipsis => Glyph(EditorIcons.EllipsisVertical);
    public static IOrigamiIcon Grip => Vector("Grip");
    public static IOrigamiIcon ChevronUp => Glyph(EditorIcons.ChevronUp);
    public static IOrigamiIcon ChevronDown => Glyph(EditorIcons.ChevronDown);

    private static IOrigamiIcon Vector(string name)
        => EditorVectorIcon.TryLoad(Chrome + name, EditorTheme.Ink400) ?? Glyph(EditorIcons.Cube);

    public static IOrigamiIcon Glyph(string glyph) => new EditorGlyphIcon(glyph, weight: GlyphWeight.Solid);
}
