// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.Panels;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Rosetta;
using XEngine.Runtime;
using XEngine.Vector;

using static XEngine.Editor.GUI.SceneView.Editors.ColliderGeometry;

namespace XEngine.Editor.GUI.SceneView.Editors;

public partial class ColliderSceneEditor
{
    internal void DrawFields(Paper paper)
    {
        // Paper can submit a field after a tool change in the same frame.
        var component = Target;
        if (component == null || component.IsDisposed) return;
        using var fields = Undo.BeginNumericFields(component, paper);
        string id = "sv_collider_" + fields.Identity;
        void Row(string field, string label, Action draw) =>
            EditorGUI.Row(paper, id + field, Loc.Get(label), draw, labelWidth: 60, compact: true);

        var shape = Read(Target);
        if (Target is Collider c)
            Row("_center", "inspector.collider.center", () =>
                Origami.Float3Field(paper, id + "_xyz", c.Center, v =>
                {
                    c.Center = v;
                    c.OnValidate();
                }).Show());
        else if (Target is Collider2D c2)
            Row("_offset", "animator.offset", () =>
                Origami.Float2Field(paper, id + "_xy", c2.Offset, v => c2.Offset = v).Show());

        if (Target is BoxCollider box)
            Row("_size", "inspector.size", () =>
                Origami.Float3Field(paper, id + "_dimensions", box.Size, v => box.Size = v).Show());
        else if (Target is BoxCollider2D box2)
            Row("_size", "inspector.size", () =>
                Origami.Float2Field(paper, id + "_dimensions", box2.Size, v =>
                    box2.Size = new Float2(MathF.Max(v.X, MinSize), MathF.Max(v.Y, MinSize))).Show());
        else if (Target is PolygonCollider2D or EdgeCollider2D or ShadowCaster2D)
            Origami.Label(paper, id + "_path", Loc.Get("inspector.collider.points")).Show();
        else if (Target is not MeshCollider)
        {
            int radial = shape.HeightAxis == 0 ? 1 : 0;
            Row("_radius", "inspector.collider.radius", () =>
                Origami.NumericField(paper, id + "_r", shape.Size[radial] * 0.5f, value =>
                {
                    if (Target != component) return;
                    var current = Read(component);
                    current.Resize(component, radial, 1, value - current.Size[radial] * 0.5f, true).Apply(component);
                }).Show());
            if (shape.HeightAxis >= 0)
                Row("_height", "build.height", () =>
                    Origami.NumericField(paper, id + "_h", shape.Size[shape.HeightAxis], value =>
                    {
                        if (Target != component) return;
                        var current = Read(component);
                        int axis = current.HeightAxis;
                        float min = Target is CapsuleCollider or CapsuleCollider2D ? current.Size[1 - axis] : MinSize;
                        var size = current.Size;
                        size[axis] = MathF.Max(min, value);
                        (current with { Size = size }).Apply(component);
                    }).Show());
        }
        if (Target is not (PolygonCollider2D or EdgeCollider2D or ShadowCaster2D or MeshCollider))
            Origami.Label(paper, id + "_hint", Loc.Get("inspector.collider.symmetric")).Show();
        Origami.Button(paper, id + "_finish", Loc.Get("inspector.collider.finish"),
            () =>
            {
                if (ReferenceEquals(SceneViewPanel.ActiveSceneViewEditor, this))
                    SceneViewPanel.ToggleColliderEditor(component);
            }).Show();
    }
}
