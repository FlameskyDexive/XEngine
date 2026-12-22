// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using FairyGUI;

using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;

namespace XEngine.FairyGUI.Editor;

[CustomEditor(typeof(UIContentScaler))]
public sealed class UIContentScalerEditor : CustomEditor
{
    public override void OnGUI(Paper paper, string id, object target)
    {
        var scaler = (UIContentScaler)target;
        Undo.SnapshotIfInteracting(scaler);

        if (EditorTheme.DefaultFont != null)
            DrawDefaultInspector(paper, $"{id}_def", target);

        Origami.Button(paper, $"{id}_apply", "Apply Scale Now", scaler.ApplyChange).Width(130f).Show();
        Origami.Label(paper, $"{id}_hint",
            $"Active scaleFactor: {UIContentScaler.scaleFactor:0.###} (mode: {scaler.scaleMode})").Show();
    }
}
