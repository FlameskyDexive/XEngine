using System.Drawing;

namespace XEngine.OrigamiUI;

/// <summary>
/// Host-owned Hierarchy chrome. Keeping the table surfaces and prefab text in one
/// contract lets the editor retint the complete Unity-style tree without making
/// the Origami tree widget know about editor-specific colors.
/// </summary>
public readonly record struct OrigamiHierarchyStyle(
    Color FirstObjectRow,
    Color NextObjectRow,
    Color SceneRow,
    Color ColumnHeader,
    Color HeaderDivider,
    Color HoverRow,
    Color PrefabText,
    Color MissingPrefabText)
{
    internal static OrigamiHierarchyStyle? Lerp(OrigamiHierarchyStyle? a,
        OrigamiHierarchyStyle? b, float t)
    {
        if (a is not { } from || b is not { } to) return t < .5f ? a : b;
        return new(
            OrigamiRamp.LerpColor(from.FirstObjectRow, to.FirstObjectRow, t),
            OrigamiRamp.LerpColor(from.NextObjectRow, to.NextObjectRow, t),
            OrigamiRamp.LerpColor(from.SceneRow, to.SceneRow, t),
            OrigamiRamp.LerpColor(from.ColumnHeader, to.ColumnHeader, t),
            OrigamiRamp.LerpColor(from.HeaderDivider, to.HeaderDivider, t),
            OrigamiRamp.LerpColor(from.HoverRow, to.HoverRow, t),
            OrigamiRamp.LerpColor(from.PrefabText, to.PrefabText, t),
            OrigamiRamp.LerpColor(from.MissingPrefabText, to.MissingPrefabText, t));
    }
}
