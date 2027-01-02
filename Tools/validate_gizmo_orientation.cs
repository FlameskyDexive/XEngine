#!/usr/bin/env dotnet
#:project ../ThirdParty/Origami/Origami/Origami.csproj
#:property PublishAot=false

// dotnet run --file Tools/validate_gizmo_orientation.cs -c Release
using XEngine.OrigamiUI.Gizmo;
using XEngine.Vector;
using Orientation = XEngine.OrigamiUI.Gizmo.TransformGizmo.GizmoOrientation;

var gizmo = new TransformGizmo(TransformGizmoMode.Translate);
var rotation = Quaternion.FromEuler(0, 0, 90);
var axes = new[]
{
    (GizmoDirection.X, TransformGizmoMode.TranslateX, Float3.UnitX),
    (GizmoDirection.Y, TransformGizmoMode.TranslateY, Float3.UnitY),
    (GizmoDirection.Z, TransformGizmoMode.TranslateZ, Float3.UnitZ),
};

// The identity projection gives a constant handle size while the pivot crosses the camera planes.
const int width = 1000;
gizmo.UpdateCamera(new Rect(0, 0, width, width), Float4x4.Identity, Float4x4.Identity,
    Float3.UnitY, Float3.UnitZ, Float3.UnitX, Float3.Zero);
float halfLength = gizmo.GizmoSize / width;

foreach (var orientation in new[] { Orientation.Global, Orientation.Local })
foreach (float offset in new[] { -0.01f, 0f, 0.01f })
{
    var pivot = Float3.One * offset;
    gizmo.Orientation = orientation;
    gizmo.SetTransform(pivot, rotation, Float3.One);
    var basis = orientation == Orientation.Local ? rotation : Quaternion.Identity;
    foreach (var (direction, mode, unit) in axes)
    {
        var axis = basis * unit;
        var perpendicular = basis * GizmoUtils.PlaneTangent(direction);
        Ray Through(Float3 point) => new(point - perpendicular, perpendicular);
        var positive = Through(pivot + axis * halfLength);
        var negative = Through(pivot - axis * halfLength);
        if (!GizmoUtils.PickArrow(gizmo, positive, direction, mode).Picked ||
            GizmoUtils.PickArrow(gizmo, negative, direction, mode).Picked)
            throw new InvalidOperationException($"{orientation} {direction} arrow reversed at {pivot}");

        var planeCenter = pivot + basis * (Float3.One - unit) * halfLength;
        if (!GizmoUtils.PickPlane(gizmo, new Ray(planeCenter - axis, axis), direction).Picked)
            throw new InvalidOperationException($"{orientation} plane normal to {direction} moved at {pivot}");
    }
}
Console.WriteLine("PASS Local and Global gizmo axes and planes across the origin");
