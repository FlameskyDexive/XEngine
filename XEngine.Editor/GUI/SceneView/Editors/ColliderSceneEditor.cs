// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Editor.Core;
using XEngine.Editor.GUI.Panels;
using XEngine.OrigamiUI.Gizmo;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

using Color = System.Drawing.Color;
using static XEngine.Editor.GUI.SceneView.Editors.ColliderGeometry;

namespace XEngine.Editor.GUI.SceneView.Editors;

/// <summary>Scene handles for one collider selected from the Inspector or Scene tools.</summary>
public partial class ColliderSceneEditor : ISceneViewEditor
{
    internal static bool CanEdit(MonoBehaviour component) => !component.IsDisposed &&
        component is BoxCollider or SphereCollider or CapsuleCollider or ConeCollider or CylinderCollider
            or MeshCollider or BoxCollider2D or CircleCollider2D or CapsuleCollider2D or PolygonCollider2D or EdgeCollider2D
            or ShadowCaster2D { Shape: ShadowShape2D.Polygon };

    /// <summary>For hosts that activate the editor with <see cref="OnActivate"/>.</summary>
    public ColliderSceneEditor() { }
    internal ColliderSceneEditor(MonoBehaviour target) => Target = target;
    internal MonoBehaviour Target { get; private set; } = null!;
    internal Float3 Snap { get; set; }
    public int Priority => 10;
    /// <inheritdoc/>
    public bool SuppressesTransformGizmo => Target != null;
    public void OnActivate(GameObject target)
    {
        OnDeactivate();
        Target = target.GetComponent<Collider>();
    }
    public bool DrawToolbar(Paper paper, string id, Scribe.FontFile font) => false;

    private enum Kind { Center, Face, Corner, Vertex, Insert, Remove }
    private readonly record struct Handle(Kind Kind, int Axis = 0, int Sign = 0, int Path = 0, int Index = 0);
    private readonly List<(Handle Handle, Float2 Screen, Float3 World)> _points = new();
    private Handle? _hover;
    private Camera? _hoverCamera;
    private Camera? _lastCamera;
    private Camera? _cancelledPress;
    private Drag? _drag;

    private sealed record Drag(Camera Camera, Undo.ComponentDrag Edit, Handle Handle, ColliderGeometry Shape,
        Quaternion Rotation, Float3 Scale, Float3 Normal, Float3 PlanePoint, Float3 Start, Float2 Vertex);

    internal bool OwnsDrag(Camera? camera) => _drag != null && _drag.Camera == camera;

    public void OnDeactivate()
    {
        _drag?.Edit.Complete(cancel: false);
        _drag = null;
        Target = null!;
        _lastCamera = _hoverCamera = _cancelledPress = null;
        _hover = null;
        _points.Clear();
    }

    public bool OnSceneInput(Camera camera, Scene scene, Rect viewport, Ray mouseRay, Float2 mousePos, bool viewportHovered)
    {
        if (Target == null || Target.IsDisposed) return false;
        _lastCamera = camera;
        if (_cancelledPress == camera)
        {
            if (!Input.GetMouseButton(0)) _cancelledPress = null;
            return true;
        }
        if (_drag?.Edit.Active == false) _drag = null;
        bool ownsDrag = OwnsDrag(camera);
        if (_hoverCamera == camera) _hover = null;
        if ((ownsDrag || viewportHovered && _drag == null && EditorApplication.Instance?.PaperInstance?.WantsCaptureKeyboard != true)
            && Input.GetKeyDown(KeyCode.Escape))
        {
            if (_drag == null)
            {
                if (ReferenceEquals(SceneViewPanel.ActiveSceneViewEditor, this)) SceneViewPanel.DeactivateSceneViewEditor();
                else OnDeactivate();
            }
            else
            {
                _drag.Edit.Complete(cancel: true);
                if (Input.GetMouseButton(0)) _cancelledPress = camera;
                _drag = null;
                _points.Clear();
            }
            return true;
        }

        bool down = Input.GetMouseButtonDown(0);
        bool released = Input.GetMouseButtonUp(0);
        if (ownsDrag && _drag != null)
        {
            if (_drag.Handle.Kind != Kind.Remove && (Input.GetMouseButton(0) || released)) Move(_drag, mouseRay);
            if (released || !Input.GetMouseButton(0))
            {
                _drag.Edit.Complete(cancel: false);
                _drag = null;
            }
        }

        if (ownsDrag || _drag != null) return ownsDrag;
        if (!viewportHovered || Input.IsAltPressed || Input.GetMouseButton(1) || Input.GetMouseButton(2))
            return false;

        // Hit test in the same logical pixels used for drawing, including orthographic views.
        _hoverCamera = camera;
        _hover = null;
        var (shape, rotation, scale) = BuildHandles(camera, viewport);
        float best = 9 * 9;
        Float3 world = default;
        foreach (var p in _points)
        {
            float distance = Float2.DistanceSquared(p.Screen, mousePos);
            if (distance >= best) continue;
            best = distance;
            _hover = p.Handle;
            world = p.World;
        }
        if (_hover is not { } handle || !down) return false;

        Float3 normal = Target is Collider2D or ShadowCaster2D ? rotation * Float3.UnitZ : camera.Transform.Forward;
        if (handle.Kind == Kind.Face)
        {
            // A fixed plane containing the axis avoids jumps when an off-centre press
            // or perspective changes the ray's closest point along the axis.
            Float3 axis = rotation * Unit(handle.Axis);
            normal = mouseRay.Direction - axis * Float3.Dot(mouseRay.Direction, axis);
        }
        if (!Intersect(mouseRay, world, normal, out var start)) return true;
        Float2 vertex = default;
        var edit = new Undo.ComponentDrag(Target);
        if (handle.Kind is Kind.Vertex or Kind.Insert)
        {
            Float2[] path = GetPath(handle.Path);
            int index = handle.Index;
            if (handle.Kind == Kind.Insert)
            {
                vertex = (path[index - 1] + path[index % path.Length]) * 0.5f;
                var expanded = new List<Float2>(path);
                expanded.Insert(index, vertex);
                SetPath(handle.Path, expanded.ToArray());
                handle = handle with { Kind = Kind.Vertex };
            }
            else if (Input.IsCtrlPressed)
            {
                if (path.Length > (Target is PolygonCollider2D or ShadowCaster2D ? 3 : 2))
                {
                    var reduced = new List<Float2>(path);
                    reduced.RemoveAt(index);
                    SetPath(handle.Path, reduced.ToArray());
                }
                handle = handle with { Kind = Kind.Remove };
            }
            else vertex = path[index];
        }
        _drag = new(camera, edit, handle, shape, rotation, scale, normal, world, start, vertex);
        return true;
    }

    private static Float3 Unit(int axis) => axis == 0 ? Float3.UnitX : axis == 1 ? Float3.UnitY : Float3.UnitZ;

    private static bool Intersect(Ray ray, Float3 point, Float3 normal, out Float3 hit)
    {
        hit = default;
        float d = Float3.Dot(ray.Direction, normal);
        if (MathF.Abs(d) < 0.005f) return false;
        float distance = Float3.Dot(point - ray.Origin, normal) / d;
        if (distance < 0 || !float.IsFinite(distance)) return false;
        hit = ray.Origin + ray.Direction * distance;
        return true;
    }

    private void Move(Drag drag, Ray ray)
    {
        if (!Intersect(ray, drag.PlanePoint, drag.Normal, out var hit)) return;
        Float3 delta = Target is ShadowCaster2D caster
            ? caster.Transform.InverseTransformPoint(hit) - caster.Transform.InverseTransformPoint(drag.Start)
            : (Quaternion.Inverse(drag.Rotation) * (hit - drag.Start)) / drag.Scale;
        for (int i = 0; i < 3; i++)
            if (Snap[i] > 0) delta[i] = MathF.Round(delta[i] / Snap[i]) * Snap[i];
        if (Target is Collider2D or ShadowCaster2D) delta.Z = 0;

        var shape = drag.Shape;
        var h = drag.Handle;
        bool symmetric = Input.IsAltPressed;
        bool uniform = Input.IsShiftPressed;
        switch (h.Kind)
        {
            case Kind.Vertex:
                var path = GetPath(h.Path);
                Float2 point = drag.Vertex + XY(delta);
                if (path[h.Index] == point) return;
                path = (Float2[])path.Clone();
                path[h.Index] = point;
                SetPath(h.Path, path);
                return;
            case Kind.Center:
                shape = shape with { Center = shape.Center + delta };
                break;
            case Kind.Face:
                shape = shape.Resize(Target, h.Axis, h.Sign, delta[h.Axis], symmetric, uniform);
                break;
            case Kind.Corner:
                if (uniform)
                {
                    var diagonal = new Float3(h.Axis * shape.Size.X, h.Sign * shape.Size.Y, 0);
                    float lengthSquared = Float3.LengthSquared(diagonal);
                    if (lengthSquared < 1e-8f) return;
                    delta = diagonal * (Float3.Dot(diagonal, delta) / lengthSquared);
                }
                shape = shape.Resize(Target, 0, h.Axis, delta.X, symmetric)
                             .Resize(Target, 1, h.Sign, delta.Y, symmetric);
                break;
        }
        shape.Apply(Target);
    }

    private Float2[] GetPath(int index) => Target switch
    {
        PolygonCollider2D p => p.GetPath(index),
        ShadowCaster2D s => index == 0 ? s.Points : s.AdditionalPaths[index - 1],
        _ => ((EdgeCollider2D)Target).Points
    };
    private void SetPath(int index, Float2[] path)
    {
        if (Target is PolygonCollider2D p) p.SetPath(index, path);
        else if (Target is ShadowCaster2D caster)
        {
            if (index == 0) caster.Points = path;
            else caster.AdditionalPaths[index - 1] = path;
        }
        else ((EdgeCollider2D)Target).Points = path;
    }

    private (ColliderGeometry, Quaternion, Float3) BuildHandles(Camera camera, Rect viewport)
    {
        _points.Clear();
        var shape = Read(Target);
        var t = Target.Transform;
        Float3 position = t.Position;
        Quaternion rotation = Target is Collider collider ? t.Rotation * Quaternion.FromEuler(collider.Rotation) : t.Rotation;
        Float3 scale = t.LossyScale;
        for (int i = 0; i < 3; i++)
            if (MathF.Abs(scale[i]) < 0.0001f) scale[i] = scale[i] < 0 ? -0.0001f : 0.0001f;
        Float4x4 vp = camera.ProjectionMatrix * camera.ViewMatrix;
        Float3 eye = camera.Transform.Position, forward = camera.Transform.Forward;
        void Add(Handle handle, Float3 local)
        {
            Float3 world = Target is ShadowCaster2D ? t.TransformPoint(local) : position + rotation * (local * scale);
            float depth = Float3.Dot(world - eye, forward);
            if (depth < camera.NearClipPlane || depth > camera.FarClipPlane) return;
            if (GizmoUtils.WorldToScreen(viewport, vp, world) is not { } screen ||
                !viewport.Contains(screen)) return;
            _points.Add((handle, screen, world));
        }

        if (Target is PolygonCollider2D or EdgeCollider2D or ShadowCaster2D)
        {
            int count = Target is PolygonCollider2D polygon ? polygon.PathCount :
                Target is ShadowCaster2D s ? 1 + s.AdditionalPaths.Count : 1;
            for (int i = 0; i < count; i++)
            {
                var path = GetPath(i);
                if (path == null) continue;
                for (int j = 0; j < path.Length; j++)
                {
                    Add(new(Kind.Vertex, Path: i, Index: j), shape.Center + XYZ(path[j]));
                    if (j + 1 == path.Length && Target is EdgeCollider2D) continue;
                    Float2 midpoint = (path[j] + path[(j + 1) % path.Length]) * 0.5f;
                    Add(new(Kind.Insert, Path: i, Index: j + 1), shape.Center + XYZ(midpoint));
                }
            }
            return (shape, rotation, scale);
        }

        Add(new(Kind.Center), shape.Center);
        if (Target is MeshCollider) return (shape, rotation, scale);
        for (int axis = 0; axis < (Target is Collider2D or ShadowCaster2D ? 2 : 3); axis++)
        {
            // Do not let an end-on axis cover the center in a front/side view.
            if (MathF.Abs(Float3.Dot(rotation * Unit(axis), forward)) > 0.999f) continue;
            for (int sign = -1; sign <= 1; sign += 2)
                Add(new(Kind.Face, axis, sign), shape.Face(axis, sign, Target is ConeCollider));
        }
        if (Target is BoxCollider2D)
            for (int x = -1; x <= 1; x += 2)
                for (int y = -1; y <= 1; y += 2)
                    Add(new(Kind.Corner, x, y), shape.Center + shape.Size * new Float3(x, y, 0) * 0.5f);
        return (shape, rotation, scale);
    }

    public void DrawOverlay(Quill.Canvas canvas, Rect viewport)
    {
        if (_lastCamera != null) DrawOverlayForCamera(canvas, viewport, _lastCamera);
    }

    internal void DrawOverlayForCamera(Quill.Canvas canvas, Rect viewport, Camera camera)
    {
        if (Target == null || Target.IsDisposed || Target.GameObject == null || camera == null) return;
        BuildHandles(camera, viewport);
        foreach (var (handle, screen, _) in _points)
        {
            Float2 p = screen;
            bool hot = _drag != null ? _drag.Handle == handle : _hoverCamera == camera && _hover == handle;
            Color fill = hot ? Color.Gold : handle.Kind == Kind.Insert ? Color.White : Color.FromArgb(96, 247, 143);
            float radius = hot ? 5 : handle.Kind == Kind.Insert ? 3 : 4;
            if (handle.Kind == Kind.Center)
            {
                canvas.RectFilled(p.X - 6, p.Y - 6, 12, 12, Color.Black);
                canvas.RectFilled(p.X - 5, p.Y - 5, 10, 10, fill);
                canvas.RectFilled(p.X - 3, p.Y - 3, 6, 6, Color.Black);
            }
            else
            {
                canvas.CircleFilled(p.X, p.Y, radius + 1, Color.Black);
                canvas.CircleFilled(p.X, p.Y, radius, fill);
            }
        }
    }
}
