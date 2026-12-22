using System.Drawing;

namespace XEngine.OrigamiUI;

/// <summary>
/// Host-owned Game view toolbar chrome. Rendering and play state remain in the host; this record
/// only carries the Unity-style surface, hover, checked and toolbar metrics.
/// </summary>
public readonly record struct OrigamiGameViewStyle(
    Color ToolbarBackground,
    Color ToolbarHover,
    Color ToolbarChecked,
    float ToolbarHeight,
    float ControlHeight)
{
    internal static OrigamiGameViewStyle? Lerp(OrigamiGameViewStyle? a,
        OrigamiGameViewStyle? b, float t)
    {
        if (a is not { } from || b is not { } to) return t < .5f ? a : b;
        return new(
            OrigamiRamp.LerpColor(from.ToolbarBackground, to.ToolbarBackground, t),
            OrigamiRamp.LerpColor(from.ToolbarHover, to.ToolbarHover, t),
            OrigamiRamp.LerpColor(from.ToolbarChecked, to.ToolbarChecked, t),
            LerpFloat(from.ToolbarHeight, to.ToolbarHeight, t),
            LerpFloat(from.ControlHeight, to.ControlHeight, t));
    }

    private static float LerpFloat(float a, float b, float t) => a + (b - a) * t;
}
