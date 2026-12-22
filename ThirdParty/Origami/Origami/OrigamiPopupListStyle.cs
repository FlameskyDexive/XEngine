using System.Drawing;

namespace XEngine.OrigamiUI;

/// <summary>Optional open dropdown presentation, independent of closed fields and
/// context menus. Menu supplies row/font/palette tokens; its MinimumWidth is not
/// used. Explicit builder sizes and custom row bodies remain caller-owned.</summary>
public readonly record struct OrigamiPopupListStyle(
    OrigamiMenuStyle Menu,
    float FramePaddingX, float FramePaddingY, float FrameBorderWidth,
    float RowPaddingLeft, float RowPaddingRight, float ContentGap,
    float CheckGutterWidth, float CheckSize, float IconSize, float RowCornerRadius)
{
    internal float ResolveItemHeight(float requested, bool explicitlySet)
        => explicitlySet ? requested : Menu.RowHeight;
    internal Color Background(bool highlighted, bool enabled)
        => enabled && highlighted ? Menu.HoverBackground : Color.Transparent;
    internal Color Text(bool highlighted, bool enabled)
        => !enabled ? Menu.DisabledText : highlighted ? Menu.HoverText : Menu.Text;

    // Keep geometry and marker presentation in sync during a theme transition.
    internal static OrigamiPopupListStyle? Lerp(OrigamiPopupListStyle? a, OrigamiPopupListStyle? b, float t)
        => t < .5f ? a : b;
}
