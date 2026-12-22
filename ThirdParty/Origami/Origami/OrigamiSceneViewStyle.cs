using System.Drawing;

namespace XEngine.OrigamiUI;

/// <summary>
/// Host-owned Scene view chrome. The palette and compact metrics are kept together so the
/// editor can match Unity's Scene toolbar without baking editor colors into Origami widgets.
/// </summary>
public readonly record struct OrigamiSceneViewStyle(
    Color ToolbarBackground,
    Color ButtonNormal,
    Color ButtonHover,
    Color ButtonChecked,
    Color ButtonCheckedHover,
    Color DisabledIcon,
    float ControlHeight,
    float ToolbarPadding,
    float ControlGap)
{
    internal static OrigamiSceneViewStyle? Lerp(OrigamiSceneViewStyle? a,
        OrigamiSceneViewStyle? b, float t)
    {
        if (a is not { } from || b is not { } to) return t < .5f ? a : b;
        return new(
            OrigamiRamp.LerpColor(from.ToolbarBackground, to.ToolbarBackground, t),
            OrigamiRamp.LerpColor(from.ButtonNormal, to.ButtonNormal, t),
            OrigamiRamp.LerpColor(from.ButtonHover, to.ButtonHover, t),
            OrigamiRamp.LerpColor(from.ButtonChecked, to.ButtonChecked, t),
            OrigamiRamp.LerpColor(from.ButtonCheckedHover, to.ButtonCheckedHover, t),
            OrigamiRamp.LerpColor(from.DisabledIcon, to.DisabledIcon, t),
            LerpFloat(from.ControlHeight, to.ControlHeight, t),
            LerpFloat(from.ToolbarPadding, to.ToolbarPadding, t),
            LerpFloat(from.ControlGap, to.ControlGap, t));
    }

    private static float LerpFloat(float a, float b, float t) => a + (b - a) * t;
}
