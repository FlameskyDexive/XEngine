// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Clay.Importer;
using XEngine.Clay.Internal.Intermediate;

namespace XEngine.Clay.Formats.Fbx;

/// <summary>Attaches static FBX camera lenses to their owning Model nodes.</summary>
internal static class FbxCameraMapper
{
    private const float DegreesToRadians = MathF.PI / 180f;

    public static void MapAll(FbxDocument doc, FbxModelMapper.ModelMapping modelMapping,
        IntermediateScene scene, ImportContext ctx)
    {
        foreach (var attribute in doc.Objects.Values)
        {
            if (attribute.ObjectType != "NodeAttribute" || attribute.Subtype != "Camera") continue;

            FbxObject? owner = null;
            if (doc.ConnectionsBySource.TryGetValue(attribute.Id, out var connections))
            {
                foreach (var connection in connections)
                {
                    if (connection.Type != "OO"
                        || !doc.Objects.TryGetValue(connection.Destination, out var destination)
                        || destination.ObjectType != "Model"
                        || !modelMapping.NodesByFbxId.ContainsKey(destination.Id))
                        continue;
                    owner = destination;
                    break;
                }
            }

            if (owner is null)
            {
                ctx.Log.Warning($"Camera '{attribute.Name}' is not connected to an imported Model node and was skipped.",
                    "FbxCameraMapper");
                continue;
            }

            var node = modelMapping.NodesByFbxId[owner.Id];
            if (node.CameraIndex >= 0)
            {
                ctx.Log.Warning($"Model '{owner.Name}' has more than one camera attribute; keeping the first.",
                    "FbxCameraMapper");
                continue;
            }

            if (!TryCreateCamera(attribute, out var camera, out string? reason))
            {
                ctx.Log.Warning($"Camera '{attribute.Name}' was skipped: {reason}", "FbxCameraMapper");
                continue;
            }

            node.CameraIndex = scene.Cameras.Count;
            scene.Cameras.Add(camera);
        }
    }

    private static bool TryCreateCamera(FbxObject attribute, out IntermediateCamera camera, out string? reason)
    {
        var p = attribute.Properties;
        int projectionType = p.GetIntOr("CameraProjectionType",
            p.GetIntOr("ProjectionType", p.GetIntOr("Type", 0)));

        float near = PositiveFiniteOr(p.GetDoubleOr("NearPlane", 10d), 10f);
        double farValue = p.GetDoubleOr("FarPlane", 4000d);
        float? far = double.IsFinite(farValue) && farValue > near && farValue <= float.MaxValue
            ? (float)farValue : null;

        float? aspect = ReadAspect(p);
        if (projectionType == 1)
        {
            // FBX OrthoZoom is a viewport-dependent magnification factor, not a world-space
            // orthographic size. Clay's public Camera model has no FBX viewport dimensions, so
            // avoid baking a plausible-looking but incorrect world size.
            camera = null!;
            reason = "orthographic camera zoom depends on viewport dimensions and cannot yet be mapped to a world-space size.";
            return false;
        }

        float verticalFov = ReadVerticalFieldOfView(p, aspect);
        if (!float.IsFinite(verticalFov) || verticalFov <= 0f || verticalFov >= MathF.PI)
        {
            camera = null!;
            reason = "the perspective field of view is missing or outside the supported range.";
            return false;
        }

        camera = new IntermediateCamera
        {
            Name = attribute.Name,
            Projection = CameraProjection.Perspective,
            VerticalFovRadians = verticalFov,
            AspectRatio = aspect,
            NearPlane = near,
            FarPlane = far,
        };
        reason = null;
        return true;
    }

    private static float? ReadAspect(FbxPropertyTable p)
    {
        double width = p.GetDoubleOr("AspectWidth", p.GetDoubleOr("AspectW", 0d));
        double height = p.GetDoubleOr("AspectHeight", p.GetDoubleOr("AspectH", 0d));
        double ratio = width > 0d && height > 0d ? width / height : p.GetDoubleOr("FilmAspectRatio", 0d);
        return double.IsFinite(ratio) && ratio > 0d && ratio <= float.MaxValue ? (float)ratio : null;
    }

    private static float ReadVerticalFieldOfView(FbxPropertyTable p, float? aspect)
    {
        if (TryReadFovRadians(p, "FieldOfViewY", out float vertical)) return vertical;

        if (TryReadFovRadians(p, "FieldOfView", out float fieldOfView))
        {
            int apertureMode = p.GetIntOr("ApertureMode", 2); // FBX SDK default: vertical.
            if (apertureMode == 1 && aspect is > 0f) // Horizontal aperture.
                return 2f * MathF.Atan(MathF.Tan(fieldOfView * 0.5f) / aspect.Value);
            return fieldOfView;
        }

        if (TryReadFovRadians(p, "FieldOfViewX", out float horizontal) && aspect is > 0f)
            return 2f * MathF.Atan(MathF.Tan(horizontal * 0.5f) / aspect.Value);

        return float.NaN;
    }

    private static bool TryReadFovRadians(FbxPropertyTable p, string name, out float value)
    {
        if (p.TryGetDouble(name, out double degrees) && double.IsFinite(degrees)
            && degrees is > 0d and < 180d && degrees <= float.MaxValue)
        {
            value = (float)degrees * DegreesToRadians;
            return true;
        }
        value = 0f;
        return false;
    }

    private static float PositiveFiniteOr(double value, float fallback) =>
        double.IsFinite(value) && value > 0d && value <= float.MaxValue ? (float)value : fallback;
}
