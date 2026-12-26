// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Collections.Generic;

using XEngine.Echo;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime;

public enum ShadowQuality
{
    Hard = 0,
    Soft = 1
}

/// <summary>
/// How a light participates in lightmap baking.
/// </summary>
public enum LightBakeMode
{
    /// <summary>Not baked. Lit entirely in realtime; never written into a lightmap or probe.</summary>
    Realtime = 0,
    /// <summary>Direct lighting + shadows are realtime; the light's indirect (bounced) GI is baked
    /// into lightmaps/probes. (Baked-Indirect; the light still uploads as a realtime light.)</summary>
    Mixed = 1,
    /// <summary>Fully baked (direct + indirect + shadows) into lightmaps/probes. Excluded from the
    /// realtime light set, so it only affects lightmapped static geometry (and probes).</summary>
    Baked = 2,
}

/// <summary>Which shadow casters a shadow render pass draws. The layered static/dynamic shadow
/// cache builds the static layer once (StaticOnly), then re-draws only dynamic casters per frame
/// (DynamicOnly) into tiles reserved by the static build (reuseTiles).</summary>
public enum ShadowCasterSet
{
    All,
    StaticOnly,
    DynamicOnly,
}

[ComponentIcon("\uf185")] // Sun
public abstract class Light : MonoBehaviour, IRenderableLight
{

    public Color Color = Color.White;
    public float Intensity = 1.0f;
    /// <summary>Photometric unit for <see cref="Intensity"/>.
    /// Defaults to <see cref="LightUnit.Unitless"/> to preserve legacy scenes verbatim.</summary>
    public LightUnit Unit = LightUnit.Unitless;
    /// <summary>Reference distance in meters used when authoring a punctual light in <see cref="LightUnit.Lux"/>.</summary>
    public float LuxAtDistance = 1.0f;
    public float ShadowStrength = 1.0f;
    public float ShadowBias = 0.001f;
    public float ShadowNormalBias = 0.0f;
    public bool CastShadows = true;
    public ShadowQuality ShadowQuality = ShadowQuality.Soft;

    /// <summary>When true, replaces or augments raster shadow maps with ray-traced area shadows (RT-5a).</summary>
    [SerializeField] public bool UseRayTracedShadows = false;

    /// <summary>Sun/directional angular diameter in degrees controlling ray-traced soft penumbra width.</summary>
    [SerializeField] public float AngularDiameter = 0.53f;

    /// <summary>Physical emitter radius (meters) for point/spot soft ray-traced shadows.</summary>
    [SerializeField] public float ShapeRadius = 0.25f;

    /// <summary>Number of shadow rays traced per pixel before penumbra denoising (1..16).</summary>
    [SerializeField] public int RayTracedShadowSamples = 1;

    /// <summary>How this light is baked. <see cref="LightBakeMode.Baked"/> lights are excluded from
    /// the realtime light set by <see cref="Rendering.SceneLightSystem"/> (they live entirely in the
    /// lightmap/probes); Mixed and Realtime lights light in realtime as usual.</summary>
    public LightBakeMode BakeMode = LightBakeMode.Realtime;

    /// <summary>Optional RGB cookie. Directional lights sample this as a dedicated projection;
    /// point and spot lights are packed into the local cookie atlas.</summary>
    [SerializeField] public AssetRef<Texture2D> Cookie;

    /// <summary>Ortho width/height in world units for directional cookies.</summary>
    [SerializeField] public float CookieSize = 10f;

    /// <summary>Blend of white (0) to the cookie sample (1).</summary>
    [SerializeField] public float CookieIntensity = 1f;

    public Texture2D? ResolvedCookie => Cookie.Res;

    /// <summary>Which rendering layers this light illuminates. Independent of <see cref="GameObject.LayerIndex"/>.</summary>
    public RenderingLayerMask RenderingLayers = RenderingLayerMask.Everything;

    /// <summary>
    /// Slot index into the per-light shadow arrays (point: <c>_PointShadowMatrices</c>,
    /// spot: <c>_SpotShadowMatrices</c>). -1 if no shadow data was uploaded for this light
    /// this frame. Directional lights store shadow data in the cascade arrays instead;
    /// for them this remains -1 even when shadows are active.
    /// Owned and populated by <see cref="Rendering.SceneLightSystem"/> during reconcile.
    /// </summary>
    public int ShadowSlot { get; internal set; } = -1;


    public override void OnRenderCollect(Camera camera, List<IRenderable> renderables, List<IRenderableLight> lights)
    {
        lights.Add(this);
    }

    public virtual int GetLayer() => GameObject.LayerIndex;
    public uint GetRenderingLayerMask() => RenderingLayers.Mask;
    public virtual int GetLightID() => InstanceID;
    public abstract LightType GetLightType();
    public virtual Float3 GetLightPosition() => Transform.Position;
    public virtual Float3 GetLightDirection() => Transform.Forward;
    public virtual bool DoCastShadows() => CastShadows;

    /// <summary>
    /// Returns <see cref="Intensity"/> converted to the native physical unit for <see cref="GetLightType"/>,
    /// or verbatim when <see cref="Unit"/> is <see cref="LightUnit.Unitless"/>.
    /// </summary>
    public float ResolvePhysicalIntensity(float outerSpotAngleDegrees = 45f, bool spotReflector = false)
        => LightUnitUtils.ResolveRadiantIntensity(Intensity, Unit, GetLightType(), LuxAtDistance, outerSpotAngleDegrees, spotReflector);

    /// <summary>
    /// Renders this light's shadow map into the shadow atlas.
    /// Called by the render pipeline during shadow pass.
    /// </summary>
    /// <param name="pipeline">The current render pipeline</param>
    /// <param name="cameraPosition">Position of the camera in world space</param>
    /// <param name="renderables">List of all renderables that could cast shadows</param>
    /// <summary>Render this light's shadow map(s) into the shared shadow atlas.
    ///
    /// <para>
    /// Implementations rent and submit their own <see cref="CommandBuffer"/> per face
    /// (point lights), cascade (directional), or single tile (spot). They CANNOT share
    /// a CB across multiple faces because each face calls <see cref="RenderPipeline.AssignCameraMatrices"/>
    /// which uploads view/proj into the single GlobalUniforms UBO sharing a CB would
    /// queue all the face draws to execute against whatever matrices the LAST face
    /// uploaded.
    /// </para>
    ///
    /// <para>
    /// The shadow atlas itself has already been bound + cleared by the caller in a
    /// separate setup CB before this method runs.
    /// </para>
    /// </summary>
    public abstract void RenderShadows(RenderPipeline pipeline, Float3 cameraPosition,
        System.Collections.Generic.IReadOnlyList<IRenderable> renderables,
        ShadowCasterSet casterSet = ShadowCasterSet.All, bool reuseTiles = false);

    public abstract ForwardLightData GetForwardLightData();
}
