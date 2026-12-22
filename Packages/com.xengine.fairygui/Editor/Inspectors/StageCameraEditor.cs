// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using FairyGUI;

using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;

namespace XEngine.FairyGUI.Editor;

[CustomEditor(typeof(StageCamera))]
public sealed class StageCameraEditor : CustomEditor
{
    public override void OnGUI(Paper paper, string id, object target)
    {
        var cam = (StageCamera)target;
        Undo.SnapshotIfInteracting(cam);

        if (EditorTheme.DefaultFont != null)
            DrawDefaultInspector(paper, $"{id}_def", target);

        Origami.Button(paper, $"{id}_refresh", "Refresh Camera Size", cam.ApplyModifiedProperties).Width(150f).Show();
        Origami.Label(paper, $"{id}_hint",
            $"unitsPerPixel: {cam.unitsPerPixel:0.#####}  |  constantSize: {cam.constantSize}").Show();
    }
}
