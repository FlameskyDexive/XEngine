// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Clay.Importer;
using XEngine.Clay.Internal.Intermediate;
using XEngine.Vector;

namespace XEngine.Clay.Formats.Fbx;

/// <summary>Attaches the FBX point, directional and spot light attributes to their Model nodes.</summary>
internal static class FbxLightMapper
{
    private const float DegreesToRadians = MathF.PI / 180f;
    private const float UnityDefaultLocalLightRange = 10f;
    private const float UnityDefaultSpotInnerAngle = 21.80208f;

    public static void MapAll(FbxDocument doc, FbxModelMapper.ModelMapping modelMapping,
        IntermediateScene scene, ImportContext ctx)
    {
        doc.Templates.TryGetValue("NodeAttribute", out FbxPropertyTable? template);
        foreach (var attribute in doc.Objects.Values)
        {
            if (attribute.ObjectType != "NodeAttribute" || attribute.Subtype != "Light") continue;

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
                ctx.Log.Warning($"Light '{attribute.Name}' is not connected to an imported Model node and was skipped.",
                    "FbxLightMapper");
                continue;
            }

            var node = modelMapping.NodesByFbxId[owner.Id];
            if (node.LightIndex >= 0)
            {
                ctx.Log.Warning($"Model '{owner.Name}' has more than one light attribute; keeping the first.",
                    "FbxLightMapper");
                continue;
            }

            int lightType = ReadInt(attribute.Properties, template, "LightType", 0);
            XEngine.Clay.LightType type;
            switch (lightType)
            {
                case 0: type = XEngine.Clay.LightType.Point; break;
                case 1: type = XEngine.Clay.LightType.Directional; break;
                case 2: type = XEngine.Clay.LightType.Spot; break;
                default:
                    ctx.Log.Warning($"Light '{attribute.Name}' has unsupported FBX light type {lightType}; it was skipped.",
                        "FbxLightMapper");
                    continue;
            }

            Color color = ReadColor(attribute.Properties, template);
            float intensity = PercentToUnityIntensity(ReadDouble(attribute.Properties, template, "Intensity", 100d));
            var light = new IntermediateLight
            {
                Name = attribute.Name,
                Type = type,
                Color = color,
                Intensity = intensity,
                Range = type == XEngine.Clay.LightType.Directional ? null : UnityDefaultLocalLightRange,
            };

            if (type == XEngine.Clay.LightType.Spot)
            {
                // FBX stores full cone angles; Clay's light model and XEngine's renderer use
                // half angles measured from the cone axis. Unity's FBX importer leaves the inner
                // angle at the Light component default rather than consuming FBX InnerAngle.
                float outerFullDegrees = PositiveFiniteOr(
                    ReadDouble(attribute.Properties, template, "OuterAngle", 45d), 45f);
                light.OuterConeAngleRadians = outerFullDegrees * 0.5f * DegreesToRadians;
                light.InnerConeAngleRadians = MathF.Min(
                    UnityDefaultSpotInnerAngle * 0.5f * DegreesToRadians,
                    light.OuterConeAngleRadians);
            }

            node.LightIndex = scene.Lights.Count;
            scene.Lights.Add(light);
        }
    }

    private static int ReadInt(FbxPropertyTable source, FbxPropertyTable? template, string name, int fallback)
    {
        if (source.TryGetInt(name, out int value)) return value;
        if (template?.TryGetInt(name, out value) == true) return value;
        return fallback;
    }

    private static double ReadDouble(FbxPropertyTable source, FbxPropertyTable? template,
        string name, double fallback)
    {
        if (source.TryGetDouble(name, out double value)) return value;
        if (template?.TryGetDouble(name, out value) == true) return value;
        return fallback;
    }

    private static Color ReadColor(FbxPropertyTable source, FbxPropertyTable? template)
    {
        if (!source.TryGetVec3("Color", out double r, out double g, out double b)
            && !(template?.TryGetVec3("Color", out r, out g, out b) ?? false))
            return Color.White;

        if (!double.IsFinite(r) || !double.IsFinite(g) || !double.IsFinite(b)
            || r < 0d || g < 0d || b < 0d
            || r > float.MaxValue || g > float.MaxValue || b > float.MaxValue)
            return Color.White;

        return new Color((float)r, (float)g, (float)b, 1f);
    }

    private static float PercentToUnityIntensity(double percent)
    {
        if (!double.IsFinite(percent) || percent < 0d) return 1f;
        double intensity = percent * 0.01d;
        return intensity <= float.MaxValue ? (float)intensity : 1f;
    }

    private static float PositiveFiniteOr(double value, float fallback) =>
        double.IsFinite(value) && value > 0d && value <= 180d ? (float)value : fallback;
}
