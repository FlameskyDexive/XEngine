using System.Drawing;

namespace XEngine.OrigamiUI;

/// <summary>Theme-owned Unity 7 Animation/Animator window surfaces and shared geometry.</summary>
public readonly record struct OrigamiAnimationChromeStyle(
    Color Panel, Color Canvas, Color Raised, Color TimeAreaHeader,
    Color PreviewModeHeader, Color RecordingHeader, Color PreviewHeader,
    Color PreviewHeaderBorder, Color PreviewTitleText, Color PreviewEmpty,
    Color ModelPreviewEmpty, Color Splitter, Color Selection, Color Text,
    Color TextBright, Color TextMuted, float ToolbarHeight, float RulerHeight,
    float EventTrackHeight, float EventInspectorHeight, float RowHeight,
    float SidebarWidth, float InspectorHeight, float FontSize, float FontSizeSmall)
{
    internal static OrigamiAnimationChromeStyle? Lerp(OrigamiAnimationChromeStyle? a,
        OrigamiAnimationChromeStyle? b, float t)
    {
        if (a is not { } from || b is not { } to) return t < .5f ? a : b;
        return new(
            OrigamiRamp.LerpColor(from.Panel, to.Panel, t), OrigamiRamp.LerpColor(from.Canvas, to.Canvas, t),
            OrigamiRamp.LerpColor(from.Raised, to.Raised, t), OrigamiRamp.LerpColor(from.TimeAreaHeader, to.TimeAreaHeader, t),
            OrigamiRamp.LerpColor(from.PreviewModeHeader, to.PreviewModeHeader, t), OrigamiRamp.LerpColor(from.RecordingHeader, to.RecordingHeader, t),
            OrigamiRamp.LerpColor(from.PreviewHeader, to.PreviewHeader, t), OrigamiRamp.LerpColor(from.PreviewHeaderBorder, to.PreviewHeaderBorder, t),
            OrigamiRamp.LerpColor(from.PreviewTitleText, to.PreviewTitleText, t), OrigamiRamp.LerpColor(from.PreviewEmpty, to.PreviewEmpty, t),
            OrigamiRamp.LerpColor(from.ModelPreviewEmpty, to.ModelPreviewEmpty, t), OrigamiRamp.LerpColor(from.Splitter, to.Splitter, t),
            OrigamiRamp.LerpColor(from.Selection, to.Selection, t), OrigamiRamp.LerpColor(from.Text, to.Text, t),
            OrigamiRamp.LerpColor(from.TextBright, to.TextBright, t), OrigamiRamp.LerpColor(from.TextMuted, to.TextMuted, t),
            LerpFloat(from.ToolbarHeight, to.ToolbarHeight, t), LerpFloat(from.RulerHeight, to.RulerHeight, t),
            LerpFloat(from.EventTrackHeight, to.EventTrackHeight, t), LerpFloat(from.EventInspectorHeight, to.EventInspectorHeight, t),
            LerpFloat(from.RowHeight, to.RowHeight, t), LerpFloat(from.SidebarWidth, to.SidebarWidth, t),
            LerpFloat(from.InspectorHeight, to.InspectorHeight, t), LerpFloat(from.FontSize, to.FontSize, t),
            LerpFloat(from.FontSizeSmall, to.FontSizeSmall, t));
    }

    private static float LerpFloat(float a, float b, float t) => a + (b - a) * t;
}
