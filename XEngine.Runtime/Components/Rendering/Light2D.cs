// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Echo;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>Shape of a 2D light (M22). Independent of 3D <see cref="Light"/> / LightBVH.</summary>
public enum Light2DType : byte
{
    Global = 0,
    Point = 1,
    Sprite = 2,
    Spot = 3,
}

/// <summary>
/// XY light for <see cref="RendererKind.Renderer2D"/>. Global fills the light texture; Point has
/// radial falloff; Spot applies a local +X cone; Sprite multiplies a cookie. Does not participate in LightBVH.
/// </summary>
[ExecuteAlways]
[AddComponentMenu("Rendering/Light 2D")]
[ComponentIcon("\uf0eb")]
public sealed class Light2D : MonoBehaviour
{
    [SerializeField] public Light2DType LightType = Light2DType.Point;
    [SerializeField] public Color Color = Color.White;
    [SerializeField] public float Intensity = 1f;
    [SerializeField] public float InnerRadius = 0.25f;
    [SerializeField] public float OuterRadius = 3f;
    [SerializeField] public float Falloff = 0.5f;
    /// <summary>Full cone angles in degrees. Local +X is the center of the beam.</summary>
    [SerializeField, ShowIf(nameof(LightType), Light2DType.Spot)] public float InnerAngle = 35;
    [SerializeField, ShowIf(nameof(LightType), Light2DType.Spot)] public float OuterAngle = 60;
    [SerializeField] public RenderingLayerMask ShadowLayers = RenderingLayerMask.Everything;
    [SerializeField] public bool CastShadows;
    [SerializeField] public float ShadowIntensity = 0.75f;
    [SerializeField] public AssetRef<Sprite> Cookie;
    [SerializeField] public int LightOrder;
    [SerializeField] public RenderingLayerMask RenderingLayers = RenderingLayerMask.Everything;

    public override void OnEnable() => Light2DSystem.Instance.Register(this);

    public override void OnDisable() => Light2DSystem.Instance.Unregister(this);

    public override void OnDispose()
    {
        // Direct Scene.Dispose can bypass OnDisable when the scene is already disposed.
        Light2DSystem.Instance.Unregister(this);
        base.OnDispose();
    }

    public override void OnValidate()
    {
        int type = (int)LightType;
        if (type < 0 || type > (int)Light2DType.Spot)
            LightType = Light2DType.Point;
        OuterAngle = float.IsFinite(OuterAngle) ? Maths.Clamp(OuterAngle, .1f, 360) : 60;
        InnerAngle = float.IsFinite(InnerAngle) ? Maths.Clamp(InnerAngle, 0, OuterAngle) : 35;
        if (!float.IsFinite(Intensity))
            Intensity = 1f;
        Intensity = MathF.Max(0f, Intensity);
        if (!float.IsFinite(InnerRadius))
            InnerRadius = 0.25f;
        InnerRadius = MathF.Max(0f, InnerRadius);
        if (!float.IsFinite(OuterRadius))
            OuterRadius = 3f;
        OuterRadius = MathF.Max(InnerRadius, OuterRadius);
        if (!float.IsFinite(Falloff))
            Falloff = 0.5f;
        Falloff = Maths.Clamp(Falloff, 0f, 1f);
        if (!float.IsFinite(ShadowIntensity))
            ShadowIntensity = 0.75f;
        ShadowIntensity = Maths.Clamp(ShadowIntensity, 0f, 1f);
    }

    /// <summary>
    /// CPU lighting used by tests and tools. Global ignores distance. Point/Sprite use radial
    /// falloff; Sprite cookies are 1 on CPU (GPU samples the sprite). Shadows share the rendered world boundaries.
    /// </summary>
    public Color EvaluateAt(Float3 worldPosition) => EvaluateAt(worldPosition, RenderingLayerMask.Everything);

    public Color EvaluateAt(Float3 worldPosition, RenderingLayerMask receiver)
    {
        if ((receiver.Mask & RenderingLayers.Mask) == 0) return Color.Black;
        OnValidate();
        Color lit = new(Color.R * Intensity, Color.G * Intensity, Color.B * Intensity, 1f);
        if (LightType == Light2DType.Global)
            return lit;

        Float2 origin = new(Transform.Position.X, Transform.Position.Y);
        Float2 sample = new(worldPosition.X, worldPosition.Y);
        float dist = Float2.Distance(origin, sample);
        float inner = InnerRadius;
        float outer = OuterRadius;
        float t;
        if (dist <= inner)
            t = 1f;
        else if (dist >= outer)
            t = 0f;
        else
        {
            float u = (dist - inner) / MathF.Max(outer - inner, 1e-4f);
            t = 1f - u;
            t = t * t * (3f - 2f * t);
            if (Falloff > 0f)
                t = MathF.Pow(t, 1f + Falloff * 3f);
        }

        if (LightType == Light2DType.Spot && dist > 1e-5f)
        {
            Float4 cone = SpotParams;
            float cosine = Float2.Dot(sample - origin, new Float2(cone.X, cone.Y)) / dist;
            float u = cosine >= cone.Z ? 1 : Maths.Clamp((cosine - cone.W) / MathF.Max(cone.Z - cone.W, 1e-6f), 0, 1);
            t *= u * u * (3 - 2 * u);
        }
        if (t <= 0f) return Color.Black;
        if (CastShadows && ShadowIntensity > 0 && ShadowCaster2DSystem.Instance.Occludes(origin, sample, ShadowLayers.Mask, Scene))
            t *= 1f - ShadowIntensity;
        return new Color(lit.R * t, lit.G * t, lit.B * t, 1f);
    }

    internal Float4 SpotParams
    {
        get
        {
            Float3 right = Transform.Right;
            return new(right.X, right.Y, MathF.Cos(InnerAngle * MathF.PI / 360), MathF.Cos(OuterAngle * MathF.PI / 360));
        }
    }

    public override void DrawGizmosSelected()
    {
        if (LightType == Light2DType.Global) return;
        Float3 center = Transform.Position;
        Quaternion rotation = Transform.Rotation;
        bool spot = LightType == Light2DType.Spot;
        Arc(OuterRadius, spot ? OuterAngle : 360);
        Arc(InnerRadius, spot ? InnerAngle : 360);
        void Arc(float radius, float degrees)
        {
            Float3 last = center;
            for (int i = 0; i <= 64; i++)
            {
                float a = (i / 64f - .5f) * degrees * MathF.PI / 180;
                var point = center + rotation * new Float3(MathF.Cos(a) * radius, MathF.Sin(a) * radius, 0);
                if (i != 0 || spot) Debug.DrawLine(last, point, Color);
                last = point;
            }
            if (spot) Debug.DrawLine(last, center, Color);
        }
    }
}
