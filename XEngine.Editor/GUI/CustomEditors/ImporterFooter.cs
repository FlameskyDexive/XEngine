// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;

namespace XEngine.Editor.Inspector;

/// <summary>
/// The footer of an importer's Inspector, as Unity's <c>AssetImporterEditor.ApplyRevertGUI</c> draws it:
/// a space, then Revert and Apply right-aligned as two plain buttons, both disabled while nothing is
/// changed.
/// </summary>
internal static class ImporterFooter
{
    /// <summary>Draws the footer. The buttons call <paramref name="revert"/> and <paramref name="apply"/>
    /// only while <paramref name="dirty"/> is true.</summary>
    public static void Draw(Paper paper, string id, bool dirty, Action revert, Action apply)
    {
        var m = Origami.Current.Metrics;
        using (paper.Row($"{id}_footer").Height(UnitValue.Auto)
            .Margin(m.PaddingLarge, m.PaddingLarge, m.SpacingLarge, m.SpacingLarge)
            .RowBetween(m.SpacingMedium).Enter())
        {
            paper.Box($"{id}_footer_spacer").Width(UnitValue.Stretch()).Height(1).IsNotInteractable();
            Origami.Button(paper, $"{id}_revert", "Revert", () => { if (dirty) revert(); })
                .Width(50).Height(22).Disabled(!dirty).Show();
            Origami.Button(paper, $"{id}_apply", "Apply", () => { if (dirty) apply(); })
                .Width(50).Height(22).Disabled(!dirty).Show();
        }
    }
}
