// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Editor.Core;
using XEngine.Editor.GUI.SceneView;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Editor.TwoD;

/// <summary>Drag the extent in local XY or a world-space circle radius.</summary>
[SceneViewEditorFor(typeof(Hitbox2D))]
public sealed class HitboxSceneEditor : ISceneViewEditor
{
    private const string Id = "combat2d_extent";
    private Hitbox2D? _box;
    public void OnActivate(GameObject target) => _box = target.GetComponent<Hitbox2D>();
    public void OnDeactivate() { _box = null; Handles.Forget(Id); }
    public bool DrawToolbar(Paper paper, string id, Scribe.FontFile font) => false;
    public void DrawOverlay(Quill.Canvas canvas, Rect viewport) => Handles.Draw(canvas);

    public bool OnSceneInput(Camera camera, Scene scene, Rect viewport, Ray mouseRay, Float2 mousePos, bool viewportHovered)
    {
        if (_box is not { IsDisposed: false } box || Application.IsPlaying || box.Shape == AttackShape2D.Polygon) return false;
        var pivot = box.Hilt is { IsDisposed: false } hilt ? hilt.Transform : box.Transform;
        bool radius = box.Shape == AttackShape2D.Circle ||
            (box.Shape is AttackShape2D.Blade or AttackShape2D.Capsule && box.Tip is { IsDisposed: false });
        bool rectangle = box.Shape == AttackShape2D.Box;
        Float3 p = radius ? pivot.Position + Float3.UnitY * box.Radius :
            pivot.TransformPoint(rectangle ? new Float3(box.Size.X * .5f, box.Size.Y * .5f, 0) : new Float3(box.Size.X, 0, 0));
        if (Handles.PositionHandle(Id, camera, viewport, mouseRay, mousePos, ref p, out bool hot))
        {
            Undo.Snapshot(box);
            var local = pivot.InverseTransformPoint(p);
            if (radius) box.Radius = MathF.Max(.001f, Float2.Distance(p.XY, pivot.Position.XY));
            else box.Size = rectangle ? new(MathF.Abs(local.X) * 2, MathF.Abs(local.Y) * 2) : new(MathF.Max(.001f, local.X), box.Size.Y);
            EditorSceneManager.MarkDirty();
        }
        return hot;
    }
}
