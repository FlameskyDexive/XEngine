// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.Panels;
using XEngine.OrigamiUI.Gizmo;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;
using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.SceneView.Editors;

/// <summary>Activated per component, so an object can host several joints and still edit its collider.</summary>
internal sealed class Joint2DSceneEditor(Joint2D joint) : ISceneViewEditor
{
    internal Joint2D Target { get; } = joint;
    public bool SuppressesTransformGizmo => true;
    public bool DrawToolbar(Paper paper, string id, Scribe.FontFile font) => false;
    internal Float3 Snap { get; set; }
    private Camera? _dragCamera;
    private Undo.ComponentDrag? _edit;
    private bool _connected;
    private Float2 _offset;
    private float _plane;
    internal bool OwnsDrag(Camera? camera) => _edit != null && _dragCamera == camera;
    public void OnDeactivate() => Finish(false);

    private void Finish(bool cancel)
    {
        _edit?.Complete(cancel);
        _edit = null;
        _dragCamera = null;
    }

    private Float2? Project(Camera camera, Rect viewport, bool connected)
    {
        Float2 a = connected ? Target.WorldConnectedAnchor : Target.WorldAnchor;
        var point = new Float3(a.X, a.Y, Target.Transform.Position.Z);
        float depth = Float3.Dot(point - camera.Transform.Position, camera.Transform.Forward);
        if (depth < camera.NearClipPlane || depth > camera.FarClipPlane) return null;
        return GizmoUtils.WorldToScreen(viewport, camera.ProjectionMatrix * camera.ViewMatrix, point);
    }

    private bool Hit(Ray ray, out Float2 p)
    {
        p = default;
        if (MathF.Abs(ray.Direction.Z) < 1e-6f) return false;
        float t = (_plane - ray.Origin.Z) / ray.Direction.Z;
        if (t < 0) return false;
        p = new(ray.Origin.X + t * ray.Direction.X, ray.Origin.Y + t * ray.Direction.Y);
        return true;
    }

    public bool OnSceneInput(Camera camera, Scene scene, Rect viewport, Ray mouseRay, Float2 mousePos, bool viewportHovered)
    {
        if (Target.IsDisposed || Target.ConnectedBody is { IsDisposed: true } || Application.IsPlaying)
        {
            SceneViewPanel.DeactivateSceneViewEditor();
            return false;
        }
        if (_edit?.Active == false) Finish(false);
        if (_edit != null && !OwnsDrag(camera)) return false;
        if ((_edit != null || viewportHovered) && Input.GetKeyDown(KeyCode.Escape))
        {
            if (_edit != null) Finish(true);
            else SceneViewPanel.DeactivateSceneViewEditor();
            return true;
        }
        if (_edit == null)
        {
            if (!viewportHovered || Input.IsAltPressed || !Input.GetMouseButtonDown(0)) return false;
            _plane = Target.Transform.Position.Z;
            if (!Hit(mouseRay, out Float2 start)) return false;
            float da = Project(camera, viewport, false) is { } a ? Float2.DistanceSquared(a, mousePos) : float.MaxValue;
            float db = Project(camera, viewport, true) is { } b ? Float2.DistanceSquared(b, mousePos) : float.MaxValue;
            if (MathF.Min(da, db) > 100) return false;
            // Shift chooses the opposite end even when the two markers coincide.
            _connected = db < da || (Input.IsShiftPressed && db <= 100);
            _offset = (_connected ? Target.WorldConnectedAnchor : Target.WorldAnchor) - start;
            _edit = new Undo.ComponentDrag(Target, "Move Joint 2D Anchor");
            _dragCamera = camera;
            return true;
        }
        if (Hit(mouseRay, out Float2 current))
        {
            current += _offset;
            if (Snap.X > 0) current.X = MathF.Round(current.X / Snap.X) * Snap.X;
            if (Snap.Y > 0) current.Y = MathF.Round(current.Y / Snap.Y) * Snap.Y;
            if (_connected)
            {
                if (Target is PivotJoint2D pivot) pivot.AutoConfigureConnectedAnchor = false;
                Target.ConnectedAnchor = Joint2D.ToLocal(Target.ConnectedBody?.Transform, current);
            }
            else Target.Anchor = Joint2D.ToLocal(Target.Transform, current);
        }
        if (!Input.GetMouseButton(0) || Input.GetMouseButtonUp(0)) Finish(false);
        return true;
    }

    internal void DrawOverlayForCamera(Quill.Canvas canvas, Rect viewport, Camera camera)
    {
        if (Target.IsDisposed || Target.ConnectedBody is { IsDisposed: true }) return;
        var first = Project(camera, viewport, false);
        var second = Project(camera, viewport, true);
        if (first is { } from && second is { } to && viewport.Contains(from) && viewport.Contains(to))
        {
            canvas.BeginPath();
            canvas.MoveTo(from.X, from.Y);
            canvas.LineTo(to.X, to.Y);
            canvas.SetStrokeColor(Color.Gold);
            canvas.SetStrokeWidth(1.5f);
            canvas.Stroke();
        }
        if (second is { } b && viewport.Contains(b)) canvas.CircleFilled(b.X, b.Y, 8, Color.Orange);
        if (first is { } a && viewport.Contains(a)) canvas.CircleFilled(a.X, a.Y, 5, Color.DeepSkyBlue);
    }
}
