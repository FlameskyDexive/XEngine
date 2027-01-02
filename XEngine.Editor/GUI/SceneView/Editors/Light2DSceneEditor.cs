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
using XEngine.Vector.Geometry;

namespace XEngine.Editor.GUI.SceneView.Editors;

[SceneViewEditorFor(typeof(Light2D))]
public sealed class Light2DSceneEditor : ISceneViewEditor
{
    private Light2D? _light;
    private Undo.ComponentDrag? _edit;
    private int _active = -1, _hover = -1;
    private readonly Float2[] _screen = new Float2[4];
    private int _count;
    public int Priority => 25;
    public void OnActivate(GameObject target) => _light = target.GetComponent<Light2D>();
    public bool DrawToolbar(Paper paper, string id, Scribe.FontFile font) => false;
    public void OnDeactivate()
    {
        Finish(false);
        _light = null;
        _count = 0;
    }

    private void Finish(bool cancel)
    {
        _edit?.Complete(cancel);
        _edit = null;
        _active = -1;
    }

    public bool OnSceneInput(Camera camera, Scene scene, Rect viewport, Ray mouseRay, Float2 mousePos, bool viewportHovered)
    {
        _count = 0;
        _hover = -1;
        if (_light is not { IsDisposed: false, LightType: not Light2DType.Global } light ||
            SceneViewPanel.ActiveInstance?.Settings.ShowGizmos == false)
        {
            Finish(false);
            return false;
        }
        Float3 origin = light.Transform.Position;
        Quaternion rotation = light.Transform.Rotation;
        Float4x4 vp = camera.ProjectionMatrix * camera.ViewMatrix;
        _count = light.LightType == Light2DType.Spot ? 4 : 2;
        float best = 81;
        for (int i = 0; i < _count; i++)
        {
            float a = (i == 2 ? light.OuterAngle : i == 3 ? -light.InnerAngle : 0) * MathF.PI / 360;
            float r = i == 1 ? light.InnerRadius : light.OuterRadius;
            Float3 p = origin + rotation * new Float3(r * MathF.Cos(a), r * MathF.Sin(a), 0);
            _screen[i] = GizmoUtils.WorldToScreen(viewport, vp, p) ?? new Float2(-100, -100);
            float d = Float2.DistanceSquared(_screen[i], mousePos);
            if (d < best) { _hover = i; best = d; }
        }
        if (_active < 0)
        {
            if (!viewportHovered || Input.IsAltPressed || _hover < 0 || Input.GetMouseButton(1)) return false;
            if (!Input.GetMouseButtonDown(0)) return true;
            _active = _hover;
            _edit = new Undo.ComponentDrag(light, "Edit Light 2D");
        }
        if (Input.GetKeyDown(KeyCode.Escape)) { Finish(true); return true; }
        Float3 normal = rotation * Float3.UnitZ;
        float denominator = Float3.Dot(normal, mouseRay.Direction);
        if (MathF.Abs(denominator) > 1e-6f)
        {
            float t = Float3.Dot(normal, origin - mouseRay.Origin) / denominator;
            Float3 local = Quaternion.Inverse(rotation) * (mouseRay.Origin + mouseRay.Direction * t - origin);
            float radius = MathF.Sqrt(local.X * local.X + local.Y * local.Y);
            float angle = MathF.Abs(MathF.Atan2(local.Y, local.X)) * 360 / MathF.PI;
            switch (_active)
            {
                case 0: light.OuterRadius = MathF.Max(.01f, radius); light.InnerRadius = MathF.Min(light.InnerRadius, radius); break;
                case 1: light.InnerRadius = MathF.Min(radius, light.OuterRadius); break;
                case 2: light.OuterAngle = angle; break;
                case 3: light.InnerAngle = angle; break;
            }
            light.OnValidate();
        }
        if (!Input.GetMouseButton(0) || Input.GetMouseButtonUp(0)) Finish(false);
        return true;
    }

    public void DrawOverlay(Quill.Canvas canvas, Rect viewport)
    {
        for (int i = 0; i < _count; i++)
        {
            Float2 point = _screen[i];
            if (viewport.Contains(point)) canvas.CircleFilled(point.X, point.Y, 5,
                i == _active || i == _hover ? System.Drawing.Color.Gold : System.Drawing.Color.White);
        }
    }
}
