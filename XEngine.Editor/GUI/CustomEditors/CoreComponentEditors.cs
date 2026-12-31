// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.
//
// ★ M10 — Inspectors for the core components (Camera / Light / Collider / MeshRenderer).
// Each one draws the default reflected fields and then adds the checks and one-click fixes Unity
// offers for that component. The actual edits live in static helpers so they can be unit-tested and
// driven from the MCP REPL without a UI.

using System;

using XEngine.Editor.Core;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.GUI.SceneView.Editors;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Rosetta;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Vector;

namespace XEngine.Editor.GUI.CustomEditors;

/// <summary>Camera inspector: clipping-plane sanity plus a read-only frustum summary.</summary>
[CustomEditor(typeof(Camera))]
public class CameraEditor : CustomEditor
{
    public const float MinNearClip = 0.01f;

    /// <summary>True when the clip planes are unusable (non-positive near, or near at/behind far).</summary>
    public static bool HasInvalidClipPlanes(Camera camera)
        => camera.NearClipPlane < MinNearClip || camera.FarClipPlane <= camera.NearClipPlane;

    /// <summary>Clamps the clip planes back into a valid range. Returns true if anything changed.</summary>
    public static bool FixClipPlanes(Camera camera)
    {
        float near = camera.NearClipPlane;
        float far = camera.FarClipPlane;
        if (near < MinNearClip) near = MinNearClip;
        if (far <= near) far = near * 1000f;
        if (MathF.Abs(near - camera.NearClipPlane) < 1e-6f && MathF.Abs(far - camera.FarClipPlane) < 1e-6f)
            return false;
        camera.NearClipPlane = near;
        camera.FarClipPlane = far;
        return true;
    }

    /// <summary>Vertical extent of the frustum at <paramref name="distance"/> (ortho is distance-independent).</summary>
    public static float FrustumHeightAt(Camera camera, float distance)
        => camera.ProjectionMode == Camera.ProjectionType.Orthographic
            ? camera.OrthographicSize * 2f
            : 2f * distance * MathF.Tan(camera.FieldOfView * 0.5f * (MathF.PI / 180f));

    public override void OnGUI(Paper paper, string id, object target)
    {
        var camera = (Camera)target;
        Undo.SnapshotIfInteracting(camera, paper);
        DrawDefaultInspector(paper, id, camera);

        Origami.Separator(paper, id + "_cam_sep").Show();
        Origami.Header(paper, id + "_cam_hdr", XEngine.Rosetta.Loc.Get("inspector.camera.frustum")).Underline().Show();

        string projection = camera.ProjectionMode == Camera.ProjectionType.Orthographic
            ? "Orthographic — height " + (camera.OrthographicSize * 2f).ToString("F2")
            : "Perspective — " + camera.FieldOfView.ToString("F1") + "° vertical";
        Origami.Label(paper, id + "_cam_proj", projection).Show();

        float ratio = camera.FarClipPlane / MathF.Max(camera.NearClipPlane, 1e-6f);
        Origami.Label(paper, id + "_cam_clip",
            "Clip " + camera.NearClipPlane.ToString("F3") + " → " + camera.FarClipPlane.ToString("F1")
            + "  (ratio " + ratio.ToString("F0") + ":1)").Show();
        Origami.Label(paper, id + "_cam_h10",
            "View height at 10m: " + FrustumHeightAt(camera, 10f).ToString("F2")).Show();

        if (HasInvalidClipPlanes(camera))
        {
            Origami.Label(paper, id + "_cam_warn", XEngine.Rosetta.Loc.Get("inspector.camera.invalid_clip_planes")).Show();
            Origami.Button(paper, id + "_cam_fix", XEngine.Rosetta.Loc.Get("inspector.camera.fix_clip_planes"), () =>
            {
                Undo.Snapshot(camera);
                FixClipPlanes(camera);
            }).Show();
        }
    }
}

/// <summary>Light inspector: keeps the spot cone angles consistent and points at the scene handles.</summary>
[CustomEditor(typeof(Light))]
public class LightEditor : CustomEditor
{
    /// <summary>Clamps a spot light's inner cone inside its outer cone. Returns true if it changed.</summary>
    public static bool ClampSpotAngles(SpotLight spot)
    {
        if (spot.InnerSpotAngle <= spot.SpotAngle) return false;
        spot.InnerSpotAngle = spot.SpotAngle;
        return true;
    }

    public override void OnGUI(Paper paper, string id, object target)
    {
        var light = (Light)target;
        Undo.SnapshotIfInteracting(light, paper);
        DrawDefaultInspector(paper, id, light);

        Origami.Separator(paper, id + "_light_sep").Show();

        if (light.UseRayTracedShadows)
        {
            string rtShadowInfo = light is DirectionalLight
                ? $"Ray-Traced Soft Shadows: angular diameter {light.AngularDiameter:F1}°, {light.RayTracedShadowSamples} spp"
                : $"Ray-Traced Soft Shadows: radius {light.ShapeRadius:F2}m, {light.RayTracedShadowSamples} spp";
            Origami.Label(paper, id + "_light_rt", rtShadowInfo).Show();
        }

        switch (light)
        {
            case SpotLight spot:
                if (spot.InnerSpotAngle > spot.SpotAngle)
                {
                    Origami.Label(paper, id + "_light_warn", XEngine.Rosetta.Loc.Get("inspector.light.inner_cone_warn")).Show();
                    Origami.Button(paper, id + "_light_fix", XEngine.Rosetta.Loc.Get("inspector.light.clamp_inner_angle"), () =>
                    {
                        Undo.Snapshot(spot);
                        ClampSpotAngles(spot);
                    }).Show();
                }
                Origami.Label(paper, id + "_light_hint",
                    "Scene view: drag the range handle along the cone axis, or the rim handle to set the angle.").Show();
                break;
            case PointLight:
                Origami.Label(paper, id + "_light_hint", "Scene view: drag the range handle to resize the light.").Show();
                break;
            default:
                Origami.Label(paper, id + "_light_hint", "Directional light — rotation sets the direction.").Show();
                break;
        }
    }
}

/// <summary>Shared collider tools sit above the normal reflected fields.</summary>
[CustomEditor(typeof(Collider))]
public class ColliderEditor : CustomEditor
{
    /// <summary>
    /// Sizes the collider to the mesh on the same GameObject (Unity's default collider sizing).
    /// Returns false when there is no mesh to measure or the shape is not one we can fit.
    /// </summary>
    public static bool FitToMesh(Collider collider)
    {
        var renderer = collider.GameObject?.GetComponent<MeshRenderer>();
        var mesh = renderer?.Mesh.Res;
        if (mesh == null) return false;

        AABB bounds = mesh.bounds;
        Float3 size = bounds.Max - bounds.Min;
        Float3 center = (bounds.Max + bounds.Min) * 0.5f;
        if (size.X <= 0f && size.Y <= 0f && size.Z <= 0f) return false;

        switch (collider)
        {
            case BoxCollider box:
                box.Center = center;
                box.Size = size;
                return true;
            case SphereCollider sphere:
                sphere.Center = center;
                sphere.Radius = MathF.Max(MathF.Max(size.X, size.Y), size.Z) * 0.5f;
                return true;
            case CapsuleCollider capsule:
                capsule.Center = center;
                capsule.Radius = MathF.Max(size.X, size.Z) * 0.5f;
                capsule.Height = size.Y;
                return true;
            case CylinderCollider cylinder:
                cylinder.Center = center;
                cylinder.Radius = MathF.Max(size.X, size.Z) * 0.5f;
                cylinder.Height = size.Y;
                return true;
            case ConeCollider cone:
                cone.Center = center - Float3.UnitY * (size.Y * 0.25f);
                cone.Radius = MathF.Max(size.X, size.Z) * 0.5f;
                cone.Height = size.Y;
                return true;
            default:
                return false;
        }
    }

    public override void OnGUI(Paper paper, string id, object target)
    {
        var collider = (Collider)target;
        Undo.SnapshotIfInteracting(collider, paper);
        DrawTools(paper, id, collider);
        DrawDefaultInspector(paper, id, collider);
    }

    // A one-pixel stroke keeps the small handle squares open at normal inspector DPI.
    private sealed class ToolIcon(string path) : IStableOrigamiIcon
    {
        private readonly SvgIcon _icon = new(path);
        public object? PaintDependency => null;
        public void Draw(Quill.Canvas canvas, Rect rect, System.Drawing.Color color, float strokeWidth = 1f) =>
            _icon.Draw(canvas, Rect.FromCenterAndSize(rect.Center, new Float2(16, 16)), color, 1f);
    }

    internal static readonly IOrigamiIcon EditIcon = (IOrigamiIcon?)EditorRasterIcon.TryLoad("Chrome.EditCollider") ?? new ToolIcon(
        "M1.5 10.5 H4.5 V13.5 H1.5 Z M6.5 2.5 H9.5 V5.5 H6.5 Z M11.5 10.5 H14.5 V13.5 H11.5 Z M3.5 10.5 L6.5 5.5 M9.5 5.5 L12.5 10.5");
    private static readonly IOrigamiIcon FitIcon = (IOrigamiIcon?)EditorRasterIcon.TryLoad("Chrome.FitCollider") ?? new ToolIcon(
        "M1.5 5.5 V2.5 H4.5 M11.5 2.5 H14.5 V5.5 M14.5 10.5 V13.5 H11.5 M4.5 13.5 H1.5 V10.5 M4.5 5.5 H11.5 V10.5 H4.5 Z");

    internal static void DrawTools(Paper paper, string id, MonoBehaviour component)
    {
        if (!ColliderSceneEditor.CanEdit(component)) return;
        bool editing = SceneViewPanel.ActiveSceneViewEditor is ColliderSceneEditor active && active.Target == component;
        string label = Loc.Get("inspector.collider.edit");
        EditorGUI.Row(paper, id + "_col_tools", label, () =>
        {
            using var buttons = paper.Row(id + "_col_buttons").Height(22).RowBetween(4).Enter();
            var edit = Origami.IconButton(paper, id + "_col_edit", EditIcon,
                    () => SceneViewPanel.ToggleColliderEditor(component))
                .Width(32).Height(22).Rounding(3).Shadow(false)
                .Tooltip(editing ? Loc.Get("inspector.collider.finish") : label)
                .Disabled(Selection.Count != 1 || !Selection.IsSelected(component.GameObject));
            if (editing) edit.Primary();
            edit.Show();

            // A mesh collider already uses its mesh directly and has no size fields.
            if (component is MeshCollider) return;
            bool sprite = component is Collider2D;
            bool canFit = sprite
                ? Collider2DEditor.CanFitToSprite((Collider2D)component)
                : component.GameObject?.GetComponent<MeshRenderer>()?.Mesh.Res != null;
            Origami.IconButton(paper, id + "_col_fit", FitIcon, () =>
            {
                Undo.Snapshot(component);
                if (component is Collider2D collider2D) Collider2DEditor.FitToSprite(collider2D);
                else FitToMesh((Collider)component);
            }).Width(32).Height(22).Rounding(3).Shadow(false)
                .Tooltip(Loc.Get(sprite ? "inspector.collider.fit_to_sprite" : "inspector.collider.fit_to_mesh"))
                .Disabled(!canFit).Show();
        }, minHeight: 26);
    }
}

/// <summary>Scene edit controls and sprite fitting for supported 2D colliders.</summary>
[CustomEditor(typeof(Collider2D))]
public class Collider2DEditor : CustomEditor
{
    public override void OnGUI(Paper paper, string id, object target)
    {
        ColliderEditor.DrawTools(paper, id, (Collider2D)target);
        DrawDefaultInspector(paper, id, target);
    }

    internal static bool CanFitToSprite(Collider2D collider) =>
        TryGetSpriteBounds(collider, out _, out _, out _);

    // Match SpriteRenderer's native mesh or generated quad in local, pivot-relative units.
    private static bool TryGetSpriteBounds(Collider2D collider, out Float2 center, out Float2 size, out Float2[][]? paths)
    {
        center = size = default;
        paths = null;
        var renderer = collider.GameObject?.GetComponent<SpriteRenderer>();
        if (renderer?.Sprite.Res is not { IsDisposed: false } sprite ||
            sprite.Rect.Width <= 0 || sprite.Rect.Height <= 0) return false;
        if (renderer.DrawMode == SpriteDrawMode.Simple && renderer.Size.X <= 0 && renderer.Size.Y <= 0 &&
            sprite.BoundsMax.X > sprite.BoundsMin.X && sprite.BoundsMax.Y > sprite.BoundsMin.Y)
        {
            size = sprite.BoundsMax - sprite.BoundsMin;
            center = (sprite.BoundsMax + sprite.BoundsMin) * 0.5f;
            paths = sprite.PhysicsShape;
        }
        else
        {
            float ppu = sprite.PixelsPerUnit > 0 ? sprite.PixelsPerUnit : 100f;
            size = new Float2(renderer.Size.X > 0 ? renderer.Size.X : sprite.Rect.Width / ppu,
                renderer.Size.Y > 0 ? renderer.Size.Y : sprite.Rect.Height / ppu);
            center = (new Float2(0.5f, 0.5f) - sprite.Pivot) * size;
        }
        // A single edge chain cannot represent disconnected contours.
        return !(collider is EdgeCollider2D && paths is { Length: > 1 });
    }

    /// <summary>Fit to the local sprite geometry, returning false if the shape cannot represent it.</summary>
    public static bool FitToSprite(Collider2D collider)
    {
        if (!TryGetSpriteBounds(collider, out var center, out var size, out var paths)) return false;
        switch (collider)
        {
            case BoxCollider2D box:
                box.Offset = center;
                box.Size = size;
                return true;
            case CircleCollider2D circle:
                circle.Offset = center;
                circle.Radius = MathF.Max(size.X, size.Y) * 0.5f;
                return true;
            case CapsuleCollider2D capsule:
                capsule.Offset = center;
                capsule.Direction = size.X > size.Y ? CapsuleDirection2D.Horizontal : CapsuleDirection2D.Vertical;
                capsule.Radius = MathF.Min(size.X, size.Y) * 0.5f;
                capsule.Height = MathF.Max(size.X, size.Y);
                return true;
            case PolygonCollider2D or EdgeCollider2D:
                if (paths is not { Length: > 0 })
                {
                    Float2 min = center - size * 0.5f, max = center + size * 0.5f;
                    paths = [[min, new Float2(max.X, min.Y), max, new Float2(min.X, max.Y)]];
                }
                foreach (var path in paths)
                    if (path is not { Length: >= 3 }) return false;
                collider.Offset = Float2.Zero;
                if (collider is PolygonCollider2D polygon)
                {
                    var copy = new Float2[paths.Length][];
                    for (int i = 0; i < paths.Length; i++) copy[i] = (Float2[])paths[i].Clone();
                    polygon.SetPaths(copy);
                }
                else
                {
                    var path = paths[0];
                    ((EdgeCollider2D)collider).Points = path[0] == path[^1] ? (Float2[])path.Clone() : [.. path, path[0]];
                }
                return true;
            default:
                return false;
        }
    }
}

/// <summary>Mesh renderer inspector: flags a material-slot count that does not match the submeshes.</summary>
[CustomEditor(typeof(MeshRenderer))]
public class MeshRendererEditor : CustomEditor
{
    /// <summary>Submesh count of the assigned mesh, or 0 when there is no mesh.</summary>
    public static int SubmeshCount(MeshRenderer renderer)
    {
        var mesh = renderer.Mesh.Res;
        return mesh?.SubMeshCount ?? 0;
    }

    /// <summary>
    /// Grows or trims the material list to one slot per submesh, padding with the first material.
    /// Returns true when the list changed.
    /// </summary>
    public static bool MatchSubmeshCount(MeshRenderer renderer)
    {
        int want = SubmeshCount(renderer);
        if (want <= 0) return false;
        var list = renderer.Materials;
        if (list.Count == want) return false;

        while (list.Count > want) list.RemoveAt(list.Count - 1);
        while (list.Count < want) list.Add(list.Count > 0 ? list[0] : default);
        return true;
    }

    public override void OnGUI(Paper paper, string id, object target)
    {
        var renderer = (MeshRenderer)target;
        Undo.SnapshotIfInteracting(renderer, paper);
        DrawDefaultInspector(paper, id, renderer);

        Origami.Separator(paper, id + "_mr_sep").Show();
        Origami.Header(paper, id + "_mr_hdr", XEngine.Rosetta.Loc.Get("inspector.mesh.title")).Underline().Show();

        var mesh = renderer.Mesh.Res;
        if (mesh == null)
        {
            Origami.Label(paper, id + "_mr_nomesh", XEngine.Rosetta.Loc.Get("inspector.mesh.none_assigned")).Show();
            return;
        }

        int submeshes = SubmeshCount(renderer);
        AABB b = mesh.bounds;
        Float3 size = b.Max - b.Min;
        Origami.Label(paper, id + "_mr_stats",
            submeshes + " submesh(es) · " + renderer.Materials.Count + " material slot(s)").Show();
        Origami.Label(paper, id + "_mr_bounds",
            "Bounds " + size.X.ToString("F2") + " × " + size.Y.ToString("F2") + " × " + size.Z.ToString("F2")).Show();

        if (renderer.Materials.Count != submeshes)
        {
            Origami.Label(paper, id + "_mr_warn",
                renderer.Materials.Count < submeshes
                    ? "Fewer materials than submeshes — the extra submeshes fall back to the first material."
                    : "More materials than submeshes — the extra slots are unused.").Show();
            Origami.Button(paper, id + "_mr_match", XEngine.Rosetta.Loc.Get("inspector.mesh.match_submesh_count"), () =>
            {
                Undo.Snapshot(renderer);
                MatchSubmeshCount(renderer);
            }).Show();
        }
    }
}
