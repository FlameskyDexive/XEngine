// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using FairyGUI;

using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;

namespace XEngine.FairyGUI.Editor;

[CustomEditor(typeof(UIPanel))]
public sealed class UIPanelEditor : CustomEditor
{
    public override void OnGUI(Paper paper, string id, object target)
    {
        var panel = (UIPanel)target;
        Undo.SnapshotIfInteracting(panel);

        if (EditorTheme.DefaultFont != null)
            DrawDefaultInspector(paper, $"{id}_def", target);

        using (paper.Row($"{id}_actions").Height(26f).Enter())
        {
            Origami.Button(paper, $"{id}_browse", "Browse Packages", () =>
            {
                EditorApplication.Instance?.OpenPanel(typeof(PackagesWindow));
            }).Width(130f).Show();

            Origami.Button(paper, $"{id}_reload", "Rebuild UI", () =>
            {
                panel.CreateUI();
            }).Width(96f).Show();
        }

        string status = panel.ui != null
            ? $"Active: {panel.packageName}/{panel.componentName} ({panel.renderMode}, order {panel.sortingOrder}, {panel.ui.width:0}x{panel.ui.height:0})"
            : "Assign a FairyGUI package and component to display UI.";
        Origami.Label(paper, $"{id}_hint", status).Show();
    }
}
