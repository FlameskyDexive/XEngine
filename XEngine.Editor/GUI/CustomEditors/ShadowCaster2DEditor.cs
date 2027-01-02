// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Editor.Core;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.GUI.SceneView.Editors;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;

namespace XEngine.Editor.GUI.CustomEditors;

[CustomEditor(typeof(ShadowCaster2D))]
public sealed class ShadowCaster2DEditor : CustomEditor
{
    public override void OnGUI(Paper paper, string id, object target)
    {
        var caster = (ShadowCaster2D)target;
        Undo.SnapshotIfInteracting(caster, paper);
        DrawDefaultInspector(paper, id, caster);
        bool editing = SceneViewPanel.ActiveSceneViewEditor is ColliderSceneEditor active && active.Target == caster;
        string action = caster.Shape != ShadowShape2D.Polygon ? "Bake Editable Polygon" :
            editing ? "Finish Editing" : "Edit Shadow Outline";
        Origami.Button(paper, id + "_shadow_outline", action, () =>
        {
            if (caster.Shape != ShadowShape2D.Polygon)
            {
                Undo.Snapshot(caster);
                if (!caster.BakePolygon()) return;
            }
            SceneViewPanel.ToggleColliderEditor(caster);
        }).Show();
        if (editing) Origami.Label(paper, id + "_shadow_help", "Drag a vertex or midpoint. Ctrl-click a vertex to remove it.").Show();
    }
}
