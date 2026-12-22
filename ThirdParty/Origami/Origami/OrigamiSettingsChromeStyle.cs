using System.Drawing;

namespace XEngine.OrigamiUI;

/// <summary>
/// Shared Unity 7 chrome for settings and package-management windows.
/// Keeping the rail, toolbar and empty-state surfaces together prevents each
/// editor window from growing a slightly different dark-theme implementation.
/// </summary>
public readonly record struct OrigamiSettingsChromeStyle(
    Color WindowBackground,
    Color RailBackground,
    Color RailHeaderBackground,
    Color ToolbarBackground,
    Color ContentBackground,
    Color SelectionBackground,
    Color HoverBackground,
    Color Divider,
    Color SearchBackground,
    Color SearchBorder,
    Color Text,
    Color MutedText,
    Color EmptyBackground,
    Color EmptyText,
    float ToolbarHeight,
    float RailWidth,
    float RailPadding,
    float RailRowHeight,
    float SectionHeaderHeight,
    float CompactBreakpoint)
{
    internal static OrigamiSettingsChromeStyle? Lerp(
        OrigamiSettingsChromeStyle? a, OrigamiSettingsChromeStyle? b, float t)
    {
        if (a is not { } from || b is not { } to) return t < .5f ? a : b;
        return new(
            OrigamiRamp.LerpColor(from.WindowBackground, to.WindowBackground, t),
            OrigamiRamp.LerpColor(from.RailBackground, to.RailBackground, t),
            OrigamiRamp.LerpColor(from.RailHeaderBackground, to.RailHeaderBackground, t),
            OrigamiRamp.LerpColor(from.ToolbarBackground, to.ToolbarBackground, t),
            OrigamiRamp.LerpColor(from.ContentBackground, to.ContentBackground, t),
            OrigamiRamp.LerpColor(from.SelectionBackground, to.SelectionBackground, t),
            OrigamiRamp.LerpColor(from.HoverBackground, to.HoverBackground, t),
            OrigamiRamp.LerpColor(from.Divider, to.Divider, t),
            OrigamiRamp.LerpColor(from.SearchBackground, to.SearchBackground, t),
            OrigamiRamp.LerpColor(from.SearchBorder, to.SearchBorder, t),
            OrigamiRamp.LerpColor(from.Text, to.Text, t),
            OrigamiRamp.LerpColor(from.MutedText, to.MutedText, t),
            OrigamiRamp.LerpColor(from.EmptyBackground, to.EmptyBackground, t),
            OrigamiRamp.LerpColor(from.EmptyText, to.EmptyText, t),
            LerpFloat(from.ToolbarHeight, to.ToolbarHeight, t),
            LerpFloat(from.RailWidth, to.RailWidth, t),
            LerpFloat(from.RailPadding, to.RailPadding, t),
            LerpFloat(from.RailRowHeight, to.RailRowHeight, t),
            LerpFloat(from.SectionHeaderHeight, to.SectionHeaderHeight, t),
            LerpFloat(from.CompactBreakpoint, to.CompactBreakpoint, t));
    }

    private static float LerpFloat(float a, float b, float t) => a + (b - a) * t;
}
