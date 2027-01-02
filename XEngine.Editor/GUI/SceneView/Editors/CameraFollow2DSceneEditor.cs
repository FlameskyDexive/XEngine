// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.CustomEditors;
using XEngine.OrigamiUI.Gizmo;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;
using XEngine.Vector.Geometry;

namespace XEngine.Editor.GUI.SceneView.Editors;

[SceneViewEditorFor(typeof(CameraFollow2D))]
public sealed class CameraFollow2DSceneEditor : ISceneViewEditor
{
    private readonly Float2[] _points = new Float2[15];
    private CameraFollow2D? _follow;
    private int _active = -1, _hot = -1, _handles;
    private bool _visible, _limits;
    private State _before;
    private Float2 _hit, _view;
    private float _plane;

    private readonly record struct State(Float2 Offset, Float2 Zone, Float2 Min, Float2 Max)
    {
        public static State Read(CameraFollow2D f) => new(f.Offset, f.DeadZone, f.LimitMin, f.LimitMax);
        public void Apply(CameraFollow2D f) =>
            (f.Offset, f.DeadZone, f.LimitMin, f.LimitMax) = (Offset, Zone, Min, Max);
    }

    public bool SuppressesTransformGizmo => _active >= 0 || _hot >= 0;
    public bool DrawToolbar(Paper paper, string id, Scribe.FontFile font) => false;
    public void OnActivate(GameObject target) => _follow = target.GetComponent<CameraFollow2D>();
    public void OnDeactivate()
    {
        Finish();
        _follow = null;
        _visible = false;
        _hot = -1;
    }

    public bool OnSceneInput(Camera camera, Scene scene, Rect viewport, Ray mouseRay, Float2 mousePos, bool viewportHovered)
    {
        _hot = -1;
        _visible = false;
        if (_follow is not { IsDisposed: false } f || f.GetComponent<Camera>() is not { } game ||
            viewport.Size.X <= 0 || viewport.Size.Y <= 0)
        {
            Finish();
            return false;
        }
        var (w, h) = CameraFollow2DEditor.OutputSize(game);
        _view = f.GetViewSize(w, h);
        if (_view.X <= 0 || _view.Y <= 0) return false;
        Float3 anchor = f.Follow is { IsDisposed: false } actor ? actor.Transform.Position :
            new Float3(f.Transform.Position.X, f.Transform.Position.Y, 0);
        _plane = anchor.Z;
        bool dragging = _active >= 0;
        if (dragging)
        {
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                _before.Apply(f);
                _active = -1;
            }
            else
            {
                if (Hit(mouseRay, out var current)) Drag(f, _active, _view, current - _hit);
                if (!Input.GetMouseButton(0) || Input.GetMouseButtonUp(0)) Finish();
            }
        }

        Float4x4 mvp = camera.GetProjectionMatrix(viewport.Size.X / viewport.Size.Y) * camera.GetViewMatrix();
        Float2 center = Application.IsPlaying ? new Float2(game.Transform.Position.X, game.Transform.Position.Y)
            : new Float2(anchor.X, anchor.Y) + f.Offset;
        Float2 radius = _view * new Float2(Math.Clamp(f.DeadZone.X, 0, 1), Math.Clamp(f.DeadZone.Y, 0, 1)) * .5f;
        Float2 half = _view * .5f;
        _limits = f.TryGetLimits(out var min, out var max);
        bool automatic = f.BoundsSource?.GetComponent<GridLayer2D>() is { } grid && grid.TryGetWorldBounds(out _, out _);
        _handles = _limits && !automatic ? 7 : 3;
        _visible = Project(0, center) && Project(1, center + new Float2(radius.X, 0)) &&
            Project(2, center + new Float2(0, radius.Y)) && Box(7, center - radius, center + radius) &&
            Box(11, center - half, center + half);
        if (_limits) _limits = Box(3, min, max);
        if (!_limits) _handles = 3;
        if (dragging || !_visible || !viewportHovered || Application.IsPlaying || Input.IsAltPressed ||
            Input.GetMouseButton(1) || Input.GetMouseButton(2)) return dragging;

        // Keep a collapsed axis draggable even when its handle would coincide with the center.
        if (Float2.LengthSquared(_points[1] - _points[0]) < 144) _points[1] = _points[0] + new Float2(14, 0);
        if (Float2.LengthSquared(_points[2] - _points[0]) < 144) _points[2] = _points[0] - new Float2(0, 14);
        float best = 100;
        for (int i = 0; i < _handles; i++)
        {
            float d = Float2.LengthSquared(_points[i] - mousePos);
            if (d < best) { _hot = i; best = d; }
        }
        if (_hot < 0 || !Input.GetMouseButtonDown(0) || !Hit(mouseRay, out _hit)) return false;
        _active = _hot;
        _before = State.Read(f);
        return true;

        bool Box(int i, Float2 a, Float2 b) => Project(i, a) && Project(i + 1, new(b.X, a.Y)) &&
            Project(i + 2, b) && Project(i + 3, new(a.X, b.Y));

        bool Project(int i, Float2 point)
        {
            if (GizmoUtils.WorldToScreen(viewport, mvp, new Float3(point.X, point.Y, _plane)) is not Float2 p)
                return false;
            _points[i] = p;
            return true;
        }
    }

    private bool Hit(Ray ray, out Float2 point)
    {
        point = default;
        if (MathF.Abs(ray.Direction.Z) < 1e-6f) return false;
        float t = (_plane - ray.Origin.Z) / ray.Direction.Z;
        if (t < 0 || !float.IsFinite(t)) return false;
        point = new(ray.Origin.X + ray.Direction.X * t, ray.Origin.Y + ray.Direction.Y * t);
        return true;
    }

    private void Drag(CameraFollow2D f, int handle, Float2 view, Float2 delta)
    {
        if (handle == 0) f.Offset = _before.Offset + delta;
        else if (handle == 1) f.DeadZone.X = Math.Clamp(_before.Zone.X + 2 * delta.X / view.X, 0, 1);
        else if (handle == 2) f.DeadZone.Y = Math.Clamp(_before.Zone.Y + 2 * delta.Y / view.Y, 0, 1);
        else
        {
            Float2 min = new(MathF.Min(_before.Min.X, _before.Max.X), MathF.Min(_before.Min.Y, _before.Max.Y));
            Float2 max = new(MathF.Max(_before.Max.X, _before.Min.X), MathF.Max(_before.Max.Y, _before.Min.Y));
            if (handle is 3 or 6) min.X = MathF.Min(max.X, min.X + delta.X);
            else max.X = MathF.Max(min.X, max.X + delta.X);
            if (handle is 3 or 4) min.Y = MathF.Min(max.Y, min.Y + delta.Y);
            else max.Y = MathF.Max(min.Y, max.Y + delta.Y);
            f.LimitMin = min;
            f.LimitMax = max;
        }
    }

    private void Finish()
    {
        if (_active < 0) return;
        _active = -1;
        if (_follow is not { IsDisposed: false } f) return;
        State after = State.Read(f);
        if (_before != after) Undo.RecordGameObjectChange(f.GameObject, "Edit Camera Follow 2D", _before, after,
            static (go, state) => { if (go.GetComponent<CameraFollow2D>() is { } c) state.Apply(c); });
    }

    public void DrawOverlay(Quill.Canvas canvas, Rect viewport)
    {
        if (!_visible) return;
        Float2 origin = viewport.Min;
        Color32 orange = new(252, 168, 77, 255), blue = new(68, 163, 255, 255), white = new(245, 245, 245, 255);
        Outline(11, white);
        Outline(7, blue);
        if (_limits) Outline(3, orange);
        if (Application.IsPlaying) return;
        for (int i = 0; i < _handles; i++)
        {
            var p = origin + _points[i];
            float r = i == (_active >= 0 ? _active : _hot) ? 6 : 4;
            canvas.CircleFilled(p.X, p.Y, r + 1, white, 16);
            canvas.CircleFilled(p.X, p.Y, r, i >= 3 ? orange : blue, 16);
        }

        void Outline(int start, Color32 color)
        {
            canvas.BeginPath();
            canvas.MoveTo(origin.X + _points[start].X, origin.Y + _points[start].Y);
            for (int i = start + 1; i < start + 4; i++)
                canvas.LineTo(origin.X + _points[i].X, origin.Y + _points[i].Y);
            canvas.ClosePath();
            canvas.SetStrokeColor(color);
            canvas.SetStrokeWidth(1.5f);
            canvas.Stroke();
        }
    }
}
