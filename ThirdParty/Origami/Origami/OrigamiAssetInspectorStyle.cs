using System;
using System.Drawing;

namespace XEngine.OrigamiUI;

/// <summary>
/// Host-owned asset Inspector chrome. Asset editors keep their import and preview behavior in the
/// editor host while this contract keeps their Unity 7 section, preview, and empty-state surfaces
/// visually consistent.
/// </summary>
public readonly record struct OrigamiAssetInspectorStyle(
    Color SectionBackground,
    Color SectionBorder,
    Color SectionText,
    Color SectionHover,
    Color PreviewBackground,
    Color PreviewBorder,
    Color EmptyBackground,
    Color EmptyText,
    float SectionHeight,
    float SectionRadius,
    float SectionPadding,
    float SectionTopGap,
    float SectionBottomGap,
    float PreviewRadius,
    float PreviewBorderWidth,
    float EmptyMinHeight)
{
    internal static OrigamiAssetInspectorStyle? Lerp(
        OrigamiAssetInspectorStyle? a, OrigamiAssetInspectorStyle? b, float t)
    {
        if (a is not { } from || b is not { } to) return t < .5f ? a : b;
        return new(
            OrigamiRamp.LerpColor(from.SectionBackground, to.SectionBackground, t),
            OrigamiRamp.LerpColor(from.SectionBorder, to.SectionBorder, t),
            OrigamiRamp.LerpColor(from.SectionText, to.SectionText, t),
            OrigamiRamp.LerpColor(from.SectionHover, to.SectionHover, t),
            OrigamiRamp.LerpColor(from.PreviewBackground, to.PreviewBackground, t),
            OrigamiRamp.LerpColor(from.PreviewBorder, to.PreviewBorder, t),
            OrigamiRamp.LerpColor(from.EmptyBackground, to.EmptyBackground, t),
            OrigamiRamp.LerpColor(from.EmptyText, to.EmptyText, t),
            LerpFloat(from.SectionHeight, to.SectionHeight, t),
            LerpFloat(from.SectionRadius, to.SectionRadius, t),
            LerpFloat(from.SectionPadding, to.SectionPadding, t),
            LerpFloat(from.SectionTopGap, to.SectionTopGap, t),
            LerpFloat(from.SectionBottomGap, to.SectionBottomGap, t),
            LerpFloat(from.PreviewRadius, to.PreviewRadius, t),
            LerpFloat(from.PreviewBorderWidth, to.PreviewBorderWidth, t),
            LerpFloat(from.EmptyMinHeight, to.EmptyMinHeight, t));
    }

    private static float LerpFloat(float a, float b, float t) => a + (b - a) * t;
}
