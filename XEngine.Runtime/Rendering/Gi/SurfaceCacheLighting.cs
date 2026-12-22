// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Vector;

namespace XEngine.Runtime.Rendering;

public enum SurfaceCacheLightType : byte
{
    Directional,
    Point,
    Spot,
}

/// <summary>World-space light payload shared by the software and GPU Surface Cache paths.</summary>
public readonly struct SurfaceCacheLight
{
    public readonly SurfaceCacheLightType Type;
    public readonly Float3 Position;
    /// <summary>Direction from a shaded point toward the light for directional lights.</summary>
    public readonly Float3 DirectionToLight;
    public readonly Float3 Color;
    public readonly float Intensity;
    public readonly float Range;
    public readonly float OuterSpotAngle;
    public readonly float InnerSpotAngle;
    public readonly bool CastShadows;

    public SurfaceCacheLight(SurfaceCacheLightType type, Float3 color, float intensity,
        Float3 position = default, Float3 directionToLight = default, float range = 10f,
        float outerSpotAngle = 45f, float innerSpotAngle = 30f, bool castShadows = true)
    {
        Type = type;
        Position = position;
        DirectionToLight = Float3.NormalizeSafe(directionToLight, Float3.UnitY);
        Color = new Float3(MathF.Max(color.X, 0f), MathF.Max(color.Y, 0f), MathF.Max(color.Z, 0f));
        Intensity = MathF.Max(intensity, 0f);
        Range = MathF.Max(range, 0.001f);
        OuterSpotAngle = Math.Clamp(outerSpotAngle, 1f, 179f);
        InnerSpotAngle = Math.Clamp(innerSpotAngle, 0f, OuterSpotAngle);
        CastShadows = castShadows;
    }
}

/// <summary>
/// Deterministic world-space irradiance reference. The GPU implementation must match this
/// contract for visibility, material energy and bounce ordering before it can replace it.
/// </summary>
public sealed class SurfaceCacheLightingIntegrator
{
    private static readonly Float3[] BounceDirections =
    [
        new(0.57735026f, 0.57735026f, 0.57735026f),
        new(-0.57735026f, 0.57735026f, 0.57735026f),
        new(0.57735026f, -0.57735026f, 0.57735026f),
        new(-0.57735026f, -0.57735026f, 0.57735026f),
        new(0.57735026f, 0.57735026f, -0.57735026f),
        new(-0.57735026f, 0.57735026f, -0.57735026f),
        new(0.57735026f, -0.57735026f, -0.57735026f),
        new(-0.57735026f, -0.57735026f, -0.57735026f),
    ];

    private readonly SurfaceCacheRayScene _scene;

    public SurfaceCacheLightingIntegrator(SurfaceCacheRayScene scene)
    {
        _scene = scene ?? throw new ArgumentNullException(nameof(scene));
    }

    public Float3 EvaluateDirect(Float3 position, Float3 normal, Float3 albedo,
        ReadOnlySpan<SurfaceCacheLight> lights, Float3 skyColor, float skyIntensity)
    {
        Float3 n = Float3.NormalizeSafe(normal, Float3.UnitY);
        Float3 result = new Float3(MathF.Max(skyColor.X, 0f), MathF.Max(skyColor.Y, 0f), MathF.Max(skyColor.Z, 0f))
            * MathF.Max(skyIntensity, 0f) * albedo;
        for (int i = 0; i < lights.Length; i++)
        {
            SurfaceCacheLight light = lights[i];
            Float3 toLight;
            float attenuation;
            float maxDistance;
            if (light.Type == SurfaceCacheLightType.Directional)
            {
                toLight = light.DirectionToLight;
                attenuation = 1f;
                maxDistance = float.PositiveInfinity;
            }
            else
            {
                Float3 delta = light.Position - position;
                float distance = Float3.Length(delta);
                if (distance <= 1e-5f || distance > light.Range) continue;
                toLight = delta / distance;
                // Smooth URP punctual distance window (Unity 7000.0.0b1 UUM-160166 parity):
                // eliminates harsh edge darkening near range boundary and corner self-shadowing.
                float distSq = distance * distance;
                float rangeSq = light.Range * light.Range;
                float ratio = distSq / MathF.Max(rangeSq, 1e-6f);
                float smooth = Math.Clamp(1f - ratio * ratio, 0f, 1f);
                attenuation = (smooth * smooth) / MathF.Max(distSq, 0.01f);
                maxDistance = MathF.Max(distance - 0.004f, 0.001f);
                if (light.Type == SurfaceCacheLightType.Spot)
                {
                    float cos = Float3.Dot(-toLight, light.DirectionToLight);
                    float outer = MathF.Cos(light.OuterSpotAngle * 0.5f * MathF.PI / 180f);
                    float inner = MathF.Cos(light.InnerSpotAngle * 0.5f * MathF.PI / 180f);
                    attenuation *= Math.Clamp((cos - outer) / MathF.Max(inner - outer, 1e-4f), 0f, 1f);
                }
            }
            float cosine = Float3.Dot(n, toLight);
            if (cosine <= 0f || attenuation <= 0f) continue;
            float shadowBias = light.Type == SurfaceCacheLightType.Directional
                ? 0.005f
                : Math.Clamp(maxDistance * 0.004f, 0.005f, 0.04f);
            if (light.CastShadows && _scene.IsOccluded(new SurfaceCacheRay(
                    position + n * shadowBias, toLight, 0.001f, maxDistance))) continue;
            result += albedo * light.Color * (light.Intensity * attenuation * cosine);
        }
        return Sanitize(result);
    }

    public Float3 EvaluateIrradiance(Float3 position, Float3 normal, Float3 albedo,
        ReadOnlySpan<SurfaceCacheLight> lights, Float3 skyColor, float skyIntensity,
        bool multiBounce, float bounceStrength = 0.5f)
    {
        Float3 direct = EvaluateDirect(position, normal, albedo, lights, skyColor, skyIntensity);
        Float3 result = direct;
        Float3 n = Float3.NormalizeSafe(normal, Float3.UnitY);
        for (int i = 0; i < BounceDirections.Length; i++)
        {
            Float3 direction = BounceDirections[i];
            if (Float3.Dot(direction, n) <= 0f) continue;
            if (!_scene.TryTrace(new SurfaceCacheRay(position + n * 0.003f, direction, 0.001f, float.PositiveInfinity), out SurfaceCacheHit hit))
                continue;
            Float3 incoming = hit.Emission;
            if (multiBounce)
                incoming += EvaluateDirect(hit.Position, hit.Normal, hit.Albedo, lights, skyColor, skyIntensity);
            result += albedo * incoming * (MathF.Max(Float3.Dot(n, direction), 0f) * MathF.Max(bounceStrength, 0f) / BounceDirections.Length);
        }
        return Sanitize(result);
    }

    /// <summary>Updates temporal and stable irradiance with a bounded confidence-weighted EMA.</summary>
    public void UpdatePatch(ref SurfaceCachePatch patch, ReadOnlySpan<SurfaceCacheLight> lights,
        Float3 skyColor, float skyIntensity, bool multiBounce, float bounceStrength = 0.5f)
    {
        Float3 sample = EvaluateIrradiance(patch.Position, patch.Normal, Float3.One,
            lights, skyColor, skyIntensity, multiBounce, bounceStrength);
        float response = patch.Confidence <= 0f ? 1f : 0.2f;
        patch.FastIrradiance = patch.FastIrradiance * (1f - response) + sample * response;
        float stableResponse = patch.Confidence <= 0f ? 1f : 0.08f;
        patch.StableIrradiance = patch.StableIrradiance * (1f - stableResponse) + sample * stableResponse;
        patch.Confidence = MathF.Min(1f, patch.Confidence + 0.1f);
        patch.Age = 0;
    }

    private static Float3 Sanitize(Float3 value)
    {
        return new Float3(
            Math.Clamp(float.IsFinite(value.X) ? value.X : 0f, 0f, 64f),
            Math.Clamp(float.IsFinite(value.Y) ? value.Y : 0f, 0f, 64f),
            Math.Clamp(float.IsFinite(value.Z) ? value.Z : 0f, 0f, 64f));
    }
}
