using System.Drawing;

namespace XEngine.OrigamiUI;

/// <summary>
/// Host-owned Project content chrome. Keeping the grid/list state colors together
/// lets an editor match Unity's asset browser without scattering palette literals
/// through the content renderer.
/// </summary>
public readonly record struct OrigamiProjectContentStyle(
    Color Background,
    Color ThumbnailBackground,
    Color SelectionBackground,
    Color HoverBackground,
    Color DropTargetBackground,
    Color FocusBorder,
    Color LabelText,
    Color SelectedText,
    Color SubAssetText,
    Color SubAssetBackground,
    Color EmptyText)
{
    internal static OrigamiProjectContentStyle? Lerp(OrigamiProjectContentStyle? a,
        OrigamiProjectContentStyle? b, float t)
    {
        if (a is not { } from || b is not { } to) return t < .5f ? a : b;
        return new(
            OrigamiRamp.LerpColor(from.Background, to.Background, t),
            OrigamiRamp.LerpColor(from.ThumbnailBackground, to.ThumbnailBackground, t),
            OrigamiRamp.LerpColor(from.SelectionBackground, to.SelectionBackground, t),
            OrigamiRamp.LerpColor(from.HoverBackground, to.HoverBackground, t),
            OrigamiRamp.LerpColor(from.DropTargetBackground, to.DropTargetBackground, t),
            OrigamiRamp.LerpColor(from.FocusBorder, to.FocusBorder, t),
            OrigamiRamp.LerpColor(from.LabelText, to.LabelText, t),
            OrigamiRamp.LerpColor(from.SelectedText, to.SelectedText, t),
            OrigamiRamp.LerpColor(from.SubAssetText, to.SubAssetText, t),
            OrigamiRamp.LerpColor(from.SubAssetBackground, to.SubAssetBackground, t),
            OrigamiRamp.LerpColor(from.EmptyText, to.EmptyText, t));
    }
}
