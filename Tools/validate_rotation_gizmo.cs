#!/usr/bin/env dotnet
#:project ../ThirdParty/Origami/Origami/Origami.csproj
#:property PublishAot=false

// dotnet run --file Tools/validate_rotation_gizmo.cs -c Release
using XEngine.OrigamiUI.Gizmo;
using XEngine.Vector;
using Orientation = XEngine.OrigamiUI.Gizmo.TransformGizmo.GizmoOrientation;

const int width = 1000;
var viewport = new Rect(0, 0, width, width);
var projection = Float4x4.CreateOrtho(2, 2, 0.1f, 10);
var gizmo = new TransformGizmo(TransformGizmoMode.Rotate);
float radius = 2f * gizmo.GizmoSize / width;
var rotation = Quaternion.FromEuler(23, 35, 17);
int misses = 0;

foreach (var orientation in new[] { Orientation.Global, Orientation.Local })
foreach (var direction in new[] { GizmoDirection.X, GizmoDirection.Y, GizmoDirection.Z })
{
    gizmo.Orientation = orientation;
    gizmo.SetTransform(Float3.Zero, rotation, Float3.One);
    var ring = new RotationSubGizmo(gizmo, new() { Direction = direction });
    var basis = orientation == Orientation.Local ? rotation : Quaternion.Identity;
    var normal = basis * GizmoUtils.GizmoLocalNormal(gizmo, direction);
    var u = basis * GizmoUtils.PlaneTangent(direction);
    var v = Float3.Cross(normal, u);

    foreach (float side in new[] { 1f, -1f })
    foreach (float tilt in new[] { 0f, 0.05f, 0.12f, 0.5f })
    {
        var forward = Float3.Normalize(normal * side - u * tilt);
        var eye = -forward * 2;
        var view = Float4x4.CreateLookTo(eye, forward, v);
        gizmo.UpdateCamera(viewport, view, projection, v, forward, Float3.Cross(v, forward), eye);
        bool Hit(Float3 p) => ring.Pick(new Ray(p - forward * 2, forward),
            GizmoUtils.WorldToScreen(viewport, projection * view, p)!.Value, out _);

        if (Hit(u * (radius * 1.5f)) || Hit(u * (radius * 0.5f)))
            throw new InvalidOperationException($"Off-ring hit on {direction}");

        if (tilt >= 0.12f)
        {
            // Intermediate and half arcs must still exclude the hidden back of the ring.
            if (!Hit(u * radius) || Hit(-u * radius))
                throw new InvalidOperationException($"Incorrect arc clipping on {direction} at tilt {tilt}");
            continue;
        }

        for (int degrees = 0; degrees < 360; degrees++)
        {
            float angle = degrees * GizmoUtils.Deg2Rad;
            if (!Hit((u * MathF.Cos(angle) + v * MathF.Sin(angle)) * radius)) misses++;
        }
    }
}
if (misses != 0) throw new InvalidOperationException($"Missed {misses} points on full rotation rings");
Console.WriteLine("PASS XYZ rotation rings, both sides, Local/Global, hidden arcs and off-ring rejection");
