// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Editor.Core;
using XEngine.OrigamiUI.Gizmo;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;
using XEngine.Vector.Geometry;

namespace XEngine.Editor.GUI.SceneView.Editors;

[SceneViewEditorFor(typeof(SpriteRenderer))]
public sealed class SpriteSceneEditor : ISceneViewEditor
{
    // Alternating corners and edge midpoints, counterclockwise from bottom left.
    private static readonly Float2[] Directions =
        [new(-1, -1), new(0, -1), new(1, -1), new(1, 0), new(1, 1), new(0, 1), new(-1, 1), new(-1, 0)];
    private readonly Float2[] _screen = new Float2[8];
    private SpriteRenderer? _renderer;
    private bool _visible;
    private int _hover = -1, _active = -1;
    private Float4x4 _startInverse;
    private Float2 _startHit, _startSize;
    private State _before;

    private readonly record struct State(Float2 Size, Float3 Position)
    {
        public static State Capture(SpriteRenderer renderer) => new(renderer.Size, renderer.Transform.LocalPosition);
        public void Apply(SpriteRenderer renderer)
        {
            renderer.Size = Size;
            renderer.Transform.LocalPosition = Position;
        }
    }

    public int Priority => 20;
    public void OnActivate(GameObject target) => _renderer = target.GetComponent<SpriteRenderer>();
    public void OnDeactivate()
    {
        Finish();
        _renderer = null;
        _visible = false;
        _hover = -1;
    }

    public bool DrawToolbar(Paper paper, string id, Scribe.FontFile font) => false;

    // Keep the ray parameter in world units even under a rotated, non-uniformly scaled parent.
    private static bool HitPlane(Float4x4 inverse, Ray ray, out Float2 point, out float distance)
    {
        Float3 origin = Float4x4.TransformPoint(ray.Origin, inverse);
        Float3 dir = Float4x4.TransformPoint(new Float4(ray.Direction, 0), inverse).XYZ;
        point = default;
        distance = 0;
        if (MathF.Abs(dir.Z) < 1e-7f) return false;
        distance = -origin.Z / dir.Z;
        if (!float.IsFinite(distance) || distance < 0) return false;
        point = new(origin.X + distance * dir.X, origin.Y + distance * dir.Y);
        return true;
    }

    internal static bool Raycast(SpriteRenderer renderer, Ray ray, out float distance)
    {
        distance = 0;
        if (renderer.Sprite.Res is not Sprite sprite ||
            !HitPlane(renderer.Transform.WorldToLocalMatrix, ray, out Float2 hit, out distance)) return false;
        Float2 size = renderer.GetDrawSize(sprite);
        Float2 offset = hit + sprite.Pivot * size;
        return offset.X >= 0 && offset.X <= size.X && offset.Y >= 0 && offset.Y <= size.Y;
    }

    public bool OnSceneInput(Camera camera, Scene scene, Rect viewport, Ray mouseRay, Float2 mousePos, bool viewportHovered)
    {
        _visible = false;
        _hover = -1;
        if (_renderer is not { IsDisposed: false, DrawMode: SpriteDrawMode.Sliced } renderer ||
            renderer.Sprite.Res is not { HasBorder: true } sprite || Selection.Selected.Count != 1 ||
            viewport.Size.X <= 0 || viewport.Size.Y <= 0)
        {
            Finish();
            return false;
        }

        if (_active >= 0)
        {
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                _before.Apply(renderer);
                _active = -1;
            }
            else
            {
                if (HitPlane(_startInverse, mouseRay, out Float2 hit, out _))
                    Resize(renderer, sprite, hit - _startHit);
                if (!Input.GetMouseButton(0) || Input.GetMouseButtonUp(0)) Finish();
            }
            Project(camera, viewport, renderer, sprite);
            return true;
        }

        Project(camera, viewport, renderer, sprite);
        if (!_visible || !viewportHovered || Input.IsAltPressed || Input.GetMouseButton(1) || Input.GetMouseButton(2))
            return false;
        float best = 9 * 9;
        for (int i = 0; i < _screen.Length; i++)
        {
            float d = Float2.LengthSquared(_screen[i] - mousePos);
            if (d < best) { _hover = i; best = d; }
        }
        // Give the dots priority, then allow a grab anywhere along a side.
        if (_hover < 0)
        {
            best = 5 * 5;
            for (int i = 0; i < _screen.Length; i += 2)
            {
                float d = Intersection.DistanceSqPointToLineSegment((Float3)_screen[i],
                    (Float3)_screen[(i + 2) % _screen.Length], (Float3)mousePos);
                if (d < best) { _hover = i + 1; best = d; }
            }
        }
        if (_hover < 0 || !Input.GetMouseButtonDown(0)) return false;
        _startInverse = renderer.Transform.WorldToLocalMatrix;
        if (!HitPlane(_startInverse, mouseRay, out _startHit, out _)) return false;
        _active = _hover;
        _before = State.Capture(renderer);
        _startSize = renderer.GetDrawSize(sprite);
        return true;
    }

    private void Resize(SpriteRenderer renderer, Sprite sprite, Float2 delta)
    {
        Float2 side = Directions[_active];
        Float4 b = sprite.Border;
        float ppu = sprite.PixelsPerUnit > 0 ? sprite.PixelsPerUnit : 100f;
        Float2 size = _startSize + side * delta;
        if (side.X != 0) size.X = MathF.Max(size.X, MathF.Max(1, b.X + b.Z) / ppu);
        if (side.Y != 0) size.Y = MathF.Max(size.Y, MathF.Max(1, b.Y + b.W) / ppu);
        if (size == _startSize) { _before.Apply(renderer); return; }

        // Move the pivot just enough to keep the opposite edge fixed. Scale stays untouched.
        Float2 shift = (size - _startSize) * (sprite.Pivot - (Float2.One - side) * 0.5f);
        Transform t = renderer.Transform;
        renderer.Size = size;
        t.LocalPosition = _before.Position + t.LocalRotation * (t.LocalScale * new Float3(shift.X, shift.Y, 0));
    }

    private void Finish()
    {
        if (_active < 0) return;
        _active = -1;
        if (_renderer is not { IsDisposed: false } renderer) return;
        var after = State.Capture(renderer);
        if (after == _before) return;
        Undo.RecordGameObjectChange(renderer.GameObject, "Resize Sprite", _before, after,
            static (go, state) => { if (go.GetComponent<SpriteRenderer>() is { } sr) state.Apply(sr); });
    }

    private void Project(Camera camera, Rect viewport, SpriteRenderer renderer, Sprite sprite)
    {
        _visible = false;
        Float4x4 mvp = camera.GetProjectionMatrix(viewport.Size.X / viewport.Size.Y) *
            camera.GetViewMatrix() * renderer.Transform.LocalToWorldMatrix;
        Float2 size = renderer.GetDrawSize(sprite);
        for (int i = 0; i < _screen.Length; i++)
        {
            Float2 p = ((Directions[i] + Float2.One) * 0.5f - sprite.Pivot) * size;
            if (GizmoUtils.WorldToScreen(viewport, mvp, new Float3(p.X, p.Y, 0)) is not Float2 screen) return;
            _screen[i] = screen;
        }
        _visible = true;
    }

    public void DrawOverlay(Quill.Canvas canvas, Rect viewport)
    {
        if (!_visible) return;
        Float2 origin = viewport.Min;
        var blue = new Color32(68, 163, 255, 255);
        var white = new Color32(255, 255, 255, 255);
        canvas.BeginPath();
        canvas.MoveTo(origin.X + _screen[0].X, origin.Y + _screen[0].Y);
        for (int i = 2; i < _screen.Length; i += 2)
            canvas.LineTo(origin.X + _screen[i].X, origin.Y + _screen[i].Y);
        canvas.ClosePath();
        canvas.SetStrokeColor(blue);
        canvas.SetStrokeWidth(1.5f);
        canvas.Stroke();
        int hot = _active >= 0 ? _active : _hover;
        if (hot >= 0 && hot % 2 == 1)
        {
            Float2 a = origin + _screen[hot - 1], b = origin + _screen[(hot + 1) % _screen.Length];
            canvas.BeginPath();
            canvas.MoveTo(a.X, a.Y);
            canvas.LineTo(b.X, b.Y);
            canvas.SetStrokeWidth(3);
            canvas.Stroke();
        }
        for (int i = 0; i < _screen.Length; i++)
        {
            Float2 p = origin + _screen[i];
            float r = i == hot ? 6 : 4;
            canvas.CircleFilled(p.X, p.Y, r + 1, white, 16);
            canvas.CircleFilled(p.X, p.Y, r, blue, 16);
        }
    }
}
