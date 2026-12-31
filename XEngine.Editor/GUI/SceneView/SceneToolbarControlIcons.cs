using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.Quill;
using XEngine.Vector;
using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.SceneView;

internal enum SceneToolbarControl { TwoD, Audio, Effects, Grid, Snap, Increment, Angle, Scale }

/// <summary>Monochrome toolbar controls,
/// cached per state; the caller tints — active toggles use the theme colour.</summary>
internal static class SceneToolbarControlIcons
{
    private static readonly IOrigamiIcon?[] Icons = new IOrigamiIcon?[16];
    private static readonly IOrigamiIcon?[] LightingIcons = new IOrigamiIcon?[2];

    internal static string ResourceName(SceneToolbarControl control, bool active, float dpi)
        => control switch
        {
            SceneToolbarControl.TwoD => "Chrome.TwoD",
            SceneToolbarControl.Audio => active ? "Chrome.AudioOn" : "Chrome.AudioOff",
            SceneToolbarControl.Effects => "Chrome.Effects",
            SceneToolbarControl.Grid => "Chrome.Grid",
            SceneToolbarControl.Snap => "Chrome.Snap",
            SceneToolbarControl.Increment => "Chrome.Increment",
            SceneToolbarControl.Angle => "Chrome.Angle",
            _ => "Chrome.Scale",
        };

    internal static IOrigamiIcon Get(SceneToolbarControl control, bool active, float dpi)
    {
        int slot = (int)control * 2 + (active ? 1 : 0);
        return Icons[slot] ??= Create(control, active);
    }

    private static IOrigamiIcon Create(SceneToolbarControl control, bool active)
    {
        return EditorVectorIcon.TryLoad(ResourceName(control, active, 1f), EditorTheme.Ink400)
            ?? SceneViewIcons.Glyph(control switch {
                SceneToolbarControl.Audio => active ? EditorIcons.VolumeHigh : EditorIcons.VolumeXmark,
                SceneToolbarControl.Grid => EditorIcons.BorderAll,
                _ => EditorIcons.Magnet });
    }

    internal static IOrigamiIcon GetLighting(bool active, float dpi)
    {
        int slot = active ? 1 : 0;
        return LightingIcons[slot] ??=
            EditorVectorIcon.TryLoad("Chrome.Lighting", EditorTheme.Ink400)
            ?? SceneViewIcons.Glyph(EditorIcons.Lightbulb);
    }
}
