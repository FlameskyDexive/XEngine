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

internal sealed class SpriteSkinSceneEditor(SpriteSkin skin) : ISceneViewEditor
{
    internal SpriteSkin Target { get; } = skin;
    private readonly SpriteRenderer _renderer = skin.GetComponent<SpriteRenderer>()!;
    public bool SuppressesTransformGizmo => true;
    public bool DrawToolbar(Paper paper, string id, Scribe.FontFile font) => false;
    internal int Bone;
    internal int Radius = 32;
    internal float Weight = 1;
    internal bool Paint;
    internal bool CanPaint => _renderer is { IsDisposed: false } && ReferenceEquals(_renderer.PreparedSkin, Target);
    private Camera? _owner;
    private Undo.ComponentDrag? _stroke;
    private GameObject? _parent;
    private Float3 _start, _end;
    private static readonly Float2 Offscreen = new(float.NegativeInfinity, float.NegativeInfinity);
    private Float2[] _screen = [];
    private Float2 _last, _pointer;
    private Camera? _hovered;
    internal bool OwnsDrag(Camera? camera) => _owner is not null && ReferenceEquals(_owner, camera);
    public void OnDeactivate() => Finish(false);

    private void Finish(bool cancel)
    {
        _stroke?.Complete(cancel);
        _stroke = null;
        _parent = null;
        _owner = null;
    }

    private Float3 Mirror(Float3 local)
        => new(_renderer.FlipX ? -local.X : local.X, _renderer.FlipY ? -local.Y : local.Y, local.Z);

    private bool Hit(Ray ray, out Float3 world)
    {
        var t = Target.Transform;
        world = default;
        float d = Float3.Dot(t.Forward, ray.Direction);
        if (MathF.Abs(d) < .00001f) return false;
        float distance = Float3.Dot(t.Forward, t.Position - ray.Origin) / d;
        if (distance < 0) return false;
        var p = Mirror(t.InverseTransformPoint(ray.Origin + ray.Direction * distance));
        world = t.TransformPoint(new(p.X, p.Y, 0));
        return true;
    }

    internal void CreateBone(GameObject parent, Float3 worldStart, Float3 worldEnd)
    {
        if (parent != Target.GameObject && !parent.IsChildOf(Target.GameObject)) return;
        var start = parent.Transform.InverseTransformPoint(worldStart);
        var delta = parent.Transform.InverseTransformPoint(worldEnd) - start;
        float length = Float2.Length(delta.XY);
        if (!(length > .0001f) || !float.IsFinite(length)) return;
        Undo.RegisterFullObjectHierarchyUndo(Target.GameObject, "Draw Bone 2D");
        int n = Target.Bones.Length + 1;
        while (parent.Transform.Find($"Bone{n}") != null) ++n;
        var obj = new GameObject($"Bone{n}");
        obj.SetParent(parent, false);
        obj.Transform.LocalPosition = start;
        obj.Transform.LocalEulerAngles = new(0, 0, MathF.Atan2(delta.Y, delta.X) * Maths.Rad2Deg);
        Bone = Target.Bones.Length;
        Array.Resize(ref Target.Bones, Bone + 1);
        Target.Bones[Bone] = obj.AddComponent<Bone2D>();
        Target.Bones[Bone].Length = length;
        Target.MarkDirty();
        EditorSceneManager.MarkSceneDirty(Target.Scene);
    }

    public bool OnSceneInput(Camera camera, Scene scene, Rect viewport, Ray mouseRay, Float2 mousePos, bool viewportHovered)
    {
        if (Target.IsDisposed || _renderer is not { IsDisposed: false } || Application.IsPlaying)
        {
            SceneViewPanel.DeactivateSceneViewEditor();
            return false;
        }
        if (viewportHovered)
        {
            _hovered = camera;
            _pointer = mousePos;
        }
        else if (ReferenceEquals(_hovered, camera)) _hovered = null;
        if (_stroke?.Active == false) Finish(false);
        if (_owner is not null && !OwnsDrag(camera)) return false;
        if ((_owner is not null || viewportHovered) && Input.GetKeyDown(KeyCode.Escape))
        {
            if (_owner is not null) Finish(true);
            else SceneViewPanel.DeactivateSceneViewEditor();
            return true;
        }
        if (_owner is null)
        {
            if (!viewportHovered || Input.IsAltPressed || !Input.GetMouseButtonDown(0)) return false;
            if (Paint)
            {
                if (!CanPaint || (uint)Bone >= Target.Bones.Length) return false;
                _stroke = new Undo.ComponentDrag(Target, "Paint Sprite Weights");
                _last = mousePos;
            }
            else
            {
                if (!Hit(mouseRay, out _start)) return false;
                _end = _start;
                _parent = Target.GameObject;
                if (!Input.IsShiftPressed && (uint)Bone < Target.Bones.Length && Target.Bones[Bone] is { IsDisposed: false } bone)
                {
                    _parent = bone.GameObject;
                    var tip = IKSolver2D.WorldTip(bone);
                    if (Float2.DistanceSquared(Project(camera, viewport, tip), mousePos) < 144) _start = tip;
                }
            }
            _owner = camera;
        }
        bool release = !Input.GetMouseButton(0) || Input.GetMouseButtonUp(0);
        if (_stroke != null && CanPaint)
        {
            ProjectVertices(camera, viewport);
            Float2 delta = mousePos - _last;
            float len2 = MathF.Max(.001f, Float2.Dot(delta, delta));
            for (int i = 0; i < _screen.Length; ++i)
            {
                if (!viewport.Contains(_screen[i])) continue;
                float along = Math.Clamp(Float2.Dot(_screen[i] - _last, delta) / len2, 0, 1);
                if (Float2.DistanceSquared(_screen[i], _last + delta * along) <= Radius * Radius)
                    Target.SetWeight(i, Bone, Input.IsShiftPressed ? 0 : Weight);
            }
            _last = mousePos;
        }
        else if (_parent is { IsDisposed: false } parent && Hit(mouseRay, out _end) && release)
            CreateBone(parent, _start, _end);
        if (release) Finish(false);
        SceneViewPanel.InvalidateAll();
        return true;
    }

    private Float2 Project(Camera camera, Rect viewport, Float3 world)
    {
        var t = Target.Transform;
        var mirrored = t.TransformPoint(Mirror(t.InverseTransformPoint(world)));
        return GizmoUtils.WorldToScreen(viewport, camera.ProjectionMatrix * camera.ViewMatrix, mirrored) ?? Offscreen;
    }

    private void ProjectVertices(Camera camera, Rect viewport)
    {
        var posed = CanPaint;
        var vertices = posed ? Target.Positions : Target.Vertices;
        var mvp = camera.ProjectionMatrix * camera.ViewMatrix * Target.Transform.LocalToWorldMatrix;
        if (_screen.Length != vertices.Length) _screen = new Float2[vertices.Length];
        for (int i = 0; i < vertices.Length; i++)
            _screen[i] = GizmoUtils.WorldToScreen(viewport, mvp, posed ? vertices[i] : Mirror(vertices[i])) ?? Offscreen;
    }

    internal void DrawOverlayForCamera(Quill.Canvas canvas, Rect viewport, Camera camera)
    {
        if (Target.IsDisposed || _renderer is not { IsDisposed: false }) return;
        var depth = Float3.Dot(Target.Transform.Position - camera.Transform.Position, camera.Transform.Forward);
        if (depth < camera.NearClipPlane || depth > camera.FarClipPlane) return;
        ProjectVertices(camera, viewport);
        canvas.BeginPath();
        var indices = Target.Triangles;
        for (int i = 0; i + 2 < indices.Length; i += 3)
        {
            uint a = indices[i], b = indices[i + 1], c = indices[i + 2];
            if (a >= _screen.Length || b >= _screen.Length || c >= _screen.Length) continue;
            if (!viewport.Contains(_screen[a]) || !viewport.Contains(_screen[b]) || !viewport.Contains(_screen[c])) continue;
            canvas.MoveTo(_screen[a].X, _screen[a].Y);
            canvas.LineTo(_screen[b].X, _screen[b].Y);
            canvas.LineTo(_screen[c].X, _screen[c].Y);
            canvas.LineTo(_screen[a].X, _screen[a].Y);
        }
        canvas.SetStrokeColor(Color.FromArgb(100, 150, 200, 235));
        canvas.SetStrokeWidth(1);
        canvas.Stroke();
        if (Paint)
        {
            for (int i = 0; i < _screen.Length; i++)
            {
                if (!viewport.Contains(_screen[i])) continue;
                int w = (int)(Math.Clamp(Target.GetWeight(i, Bone), 0, 1) * 255);
                canvas.CircleFilled(_screen[i].X, _screen[i].Y, 3, Color.FromArgb(255, w, 60, 255 - w));
            }
        }
        for (int i = 0; i < Target.Bones.Length; i++)
            if (Target.Bones[i] is { IsDisposed: false } bone)
                Segment(bone.Transform.Position, IKSolver2D.WorldTip(bone), i == Bone ? Color.Gold : Color.DeepSkyBlue);
        if (Paint && ReferenceEquals(_hovered, camera) && (_owner == null || OwnsDrag(camera)))
        {
            canvas.BeginPath();
            canvas.Circle((float)viewport.Min.X + _pointer.X, (float)viewport.Min.Y + _pointer.Y, Radius);
            canvas.SetStrokeColor(Input.IsShiftPressed ? Color.Orange : Color.White);
            canvas.SetStrokeWidth(1);
            canvas.Stroke();
        }
        if (_parent != null) Segment(_start, _end, Color.Lime);

        void Segment(Float3 a, Float3 b, Color color)
        {
            var from = Project(camera, viewport, a);
            var to = Project(camera, viewport, b);
            if (!viewport.Contains(from) || !viewport.Contains(to)) return;
            canvas.BeginPath();
            canvas.MoveTo(from.X, from.Y);
            canvas.LineTo(to.X, to.Y);
            canvas.SetStrokeWidth(3);
            canvas.SetStrokeColor(color);
            canvas.Stroke();
            canvas.CircleFilled(from.X, from.Y, 5, color);
            canvas.CircleFilled(to.X, to.Y, 3, color);
        }
    }
}
