using System.Drawing;

namespace XEngine.OrigamiUI;

/// <summary>
/// Host-owned Dock tab chrome. The state colors are kept together so a desktop
/// editor can match a reference editor without hard-coding palette values in the
/// docking layout.
/// </summary>
public readonly record struct OrigamiDockTabStyle(
    Color HoverBackground,
    Color InactiveText,
    Color HoverText,
    Color ActiveText,
    Color FocusIndicator,
    Color Divider,
    Color DragIndicator)
{
    internal static OrigamiDockTabStyle? Lerp(OrigamiDockTabStyle? a, OrigamiDockTabStyle? b, float t)
    {
        if (a is not { } from || b is not { } to) return t < .5f ? a : b;
        return new(
            OrigamiRamp.LerpColor(from.HoverBackground, to.HoverBackground, t),
            OrigamiRamp.LerpColor(from.InactiveText, to.InactiveText, t),
            OrigamiRamp.LerpColor(from.HoverText, to.HoverText, t),
            OrigamiRamp.LerpColor(from.ActiveText, to.ActiveText, t),
            OrigamiRamp.LerpColor(from.FocusIndicator, to.FocusIndicator, t),
            OrigamiRamp.LerpColor(from.Divider, to.Divider, t),
            OrigamiRamp.LerpColor(from.DragIndicator, to.DragIndicator, t));
    }
}
