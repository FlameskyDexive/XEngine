// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using FairyGUI;

using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;

namespace XEngine.FairyGUI.Editor;

[CustomEditor(typeof(UIPainter))]
public sealed class UIPainterEditor : CustomEditor
{
    public override void OnGUI(Paper paper, string id, object target)
    {
        var painter = (UIPainter)target;
        Undo.SnapshotIfInteracting(painter);

        if (EditorTheme.DefaultFont != null)
            DrawDefaultInspector(paper, $"{id}_def", target);

        using (paper.Row($"{id}_actions").Height(26f).Enter())
        {
            Origami.Button(paper, $"{id}_browse", "Browse Packages", () =>
            {
                EditorApplication.Instance?.OpenPanel(typeof(PackagesWindow));
            }).Width(130f).Show();

            Origami.Button(paper, $"{id}_capture", "Capture Now", () =>
            {
                painter.CaptureNow();
            }).Width(104f).Show();
        }

        string status = painter.texture != null
            ? $"RenderTexture: {painter.texture.Width}x{painter.texture.Height} ({painter.packageName}/{painter.componentName})"
            : "Assign a package/component and a MeshRenderer to paint UI onto a surface.";
        Origami.Label(paper, $"{id}_hint", status).Show();
    }
}
