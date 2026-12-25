// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Echo;
using XEngine.Runtime.Rendering;
using XEngine.Vector;

namespace XEngine.Runtime;

[AddComponentMenu("Light/Directional Light")]
[GenerateSerializer]
public partial class DirectionalLight : Light
{
    public enum Resolution : int
    {
        _512 = 512,
        _1024 = 1024,
        _2048 = 2048,
        _4096 = 4096,
    }

    public enum CascadeCount : int
    {
        One = 1,
        Two = 2,
        Four = 4,
    }

    public enum CascadeSplitMode : int
    {
        /// <summary>Uniform linear splits (1/N, 2/N, ..., 1). Preserves existing scene tuning.</summary>
        Linear = 0,
        /// <summary>Custom split ratios (Cascade2Split / Cascade4Splits, e.g. 0.06 / 0.20 / 0.46).</summary>
        Custom = 1,
    }

    public Resolution ShadowResolution = Resolution._2048;
    public CascadeCount Cascades = CascadeCount.Two;

    public float ShadowDistance = 70f;

    /// <summary>Selects uniform linear vs custom cascade split ratios.</summary>
    [SerializeField] public CascadeSplitMode SplitMode = CascadeSplitMode.Linear;

    /// <summary>First cascade split ratio in (0, 1) when <see cref="Cascades"/> is <see cref="CascadeCount.Two"/> and <see cref="SplitMode"/> is <see cref="CascadeSplitMode.Custom"/>.</summary>
    [SerializeField] public float Cascade2Split = 0.25f;

    /// <summary>First three cascade split ratios in (0, 1) when <see cref="Cascades"/> is <see cref="CascadeCount.Four"/> and <see cref="SplitMode"/> is <see cref="CascadeSplitMode.Custom"/> (default matches Desktop High / jws2: 0.06 / 0.20 / 0.46).</summary>
    [SerializeField] public Float3 Cascade4Splits = new(0.06f, 0.20f, 0.46f);

    /// <summary>Smooth cascade transition width as a fraction [0..0.5] of each cascade span. 0 disables blending.</summary>
    [SerializeField] public float CascadeBlendWidth = 0.10f;

    /// <summary>Fraction [0..0.5] at the far edge of ShadowDistance over which directional shadows smoothly fade out (or crossfade to ShadowMask). 0 disables distance fade.</summary>
    [SerializeField] public float ShadowFadeFraction = 0.15f;

    /// <summary>Minimum light-space depth span (meters) for directional shadow frustums so tall upstream casters never get near-plane clipped.</summary>
    [SerializeField] public float ShadowPancakeDepth = 150f;

    // Cascade data (max 4 cascades)
    private static readonly string[] s_cascadeCommandBufferNames =
        ["DirectionalLightCascade0", "DirectionalLightCascade1", "DirectionalLightCascade2", "DirectionalLightCascade3"];

    private Float4x4[] _cascadeShadowMatrices = new Float4x4[4];
    // Per-cascade view/proj stash: the layered shadow cache re-draws dynamic casters into the
    // tiles the static build reserved, with the exact matrices of that build (the fit follows
    // the continuous camera position, so recomputing would diverge from the cached depth).
    private readonly Float4x4[] _cascadeViews = new Float4x4[4];
    private readonly Float4x4[] _cascadeProjs = new Float4x4[4];
    private Float4[] _cascadeAtlasParams = new Float4[4]; // xy = atlas pos, z = atlas size, w = split distance
    private int _activeCascades = 0;
    private float _effectiveShadowDistance = 0f;

    public override void OnRenderCollect(Camera camera, List<IRenderable> renderables, List<IRenderableLight> lights)
    {
        lights.Add(this);
    }

    public override void DrawGizmos()
    {
        var icon = Resources.Texture2D.LoadDefault(Resources.DefaultTexture.IconLight);
        if (icon != null) Debug.DrawIcon(icon, Transform.Position, 0.5f, Color.White);
    }

    public override void DrawGizmosSelected()
    {
        Debug.DrawArrow(Transform.Position, -Transform.Forward, Color.Yellow);
        Debug.DrawWireCircle(Transform.Position, Transform.Forward, 0.5f, Color.Yellow);

        //// Create and Draw each Frustum
        //foreach (var cascade in _cascadeShadowMatrices)
        //{
        //    Frustum frustum = Frustum.FromMatrix(cascade);
        //    var corners = frustum.GetCorners();
        //
        //    // Corner indices from GetCorners():
        //    // 0: Near-Left-Bottom,  1: Near-Right-Bottom,  2: Near-Left-Top,  3: Near-Right-Top
        //    // 4: Far-Left-Bottom,   5: Far-Right-Bottom,   6: Far-Left-Top,   7: Far-Right-Top
        //
        //    Debug.DrawLine(corners[0], corners[1], Color.Cyan);
        //    Debug.DrawLine(corners[1], corners[3], Color.Cyan);
        //    Debug.DrawLine(corners[3], corners[2], Color.Cyan);
        //    Debug.DrawLine(corners[2], corners[0], Color.Cyan);
        //
        //    Debug.DrawLine(corners[4], corners[5], Color.Cyan);
        //    Debug.DrawLine(corners[5], corners[7], Color.Cyan);
        //    Debug.DrawLine(corners[7], corners[6], Color.Cyan);
        //    Debug.DrawLine(corners[6], corners[4], Color.Cyan);
        //
        //    Debug.DrawLine(corners[0], corners[4], Color.Cyan);
        //    Debug.DrawLine(corners[1], corners[5], Color.Cyan);
        //    Debug.DrawLine(corners[2], corners[6], Color.Cyan);
        //    Debug.DrawLine(corners[3], corners[7], Color.Cyan);
        //}
    }


    public override LightType GetLightType() => LightType.Directional;

    private void GetShadowMatrix(Float3 cameraPosition, int shadowResolution, float cascadeDistance, out Float4x4 view, out Float4x4 projection)
    {
        Float3 forward = -Transform.Forward;
        // cascadeDistance is the world-space radius covered around cameraPosition, so the
        // orthographic box spans [-cascadeDistance, +cascadeDistance] (width = 2 * cascadeDistance).
        // Extend light-space depth span to ShadowPancakeDepth so tall upstream casters (mountains,
        // roofs, canopies) stay inside the frustum even for tight near cascades; anything still
        // upstream is clamped onto the near plane by ApplyShadowPancakeClamp in ShadowCaster VS.
        float orthoExtent = cascadeDistance * 2.0f;
        float halfDepth = Maths.Max(cascadeDistance, Maths.Max(0f, ShadowPancakeDepth) * 0.5f);
        projection = Float4x4.CreateOrtho(orthoExtent, orthoExtent, -halfDepth, halfDepth);

        // Calculate exact texel size in world units so snapping eliminates sub-texel swimming.
        float texelSize = orthoExtent / shadowResolution;

        // Build orthonormal basis for light space
        Float3 lightUp = Float3.Normalize(Transform.Up);
        Float3 lightRight = Float3.Normalize(Float3.Cross(lightUp, forward));
        lightUp = Float3.Normalize(Float3.Cross(forward, lightRight)); // Recompute to ensure orthogonality

        // Project camera position onto light space axes
        float x = Float3.Dot(cameraPosition, lightRight);
        float y = Float3.Dot(cameraPosition, lightUp);
        float z = Float3.Dot(cameraPosition, forward); // KEEP the Z component! god damnit lost so much time to this

        // Snap only X and Y to texel grid in light space
        x = Maths.Round(x / texelSize) * texelSize;
        y = Maths.Round(y / texelSize) * texelSize;

        // Reconstruct the snapped position (X and Y snapped, Z preserved)
        Float3 snappedPosition = (lightRight * x) + (lightUp * y) + (forward * z);

        // Position the shadow map at the snapped position
        view = Float4x4.CreateLookTo(snappedPosition, forward, Transform.Up);
    }

    public override void RenderShadows(RenderPipeline pipeline, Float3 cameraPosition,
        System.Collections.Generic.IReadOnlyList<IRenderable> renderables,
        ShadowCasterSet casterSet = ShadowCasterSet.All, bool reuseTiles = false)
    {
        if (!DoCastShadows())
        {
            // No shadows
            _activeCascades = 0;
            return;
        }

        float effectiveShadowDistance = Maths.Min(Maths.Max(0f, ShadowDistance), QualitySettings.ShadowDistance);
        _effectiveShadowDistance = effectiveShadowDistance;
        if (effectiveShadowDistance <= 0f)
        {
            _activeCascades = 0;
            return;
        }

        // Determine number of cascades
        int numCascades = Maths.Min(QualitySettings.SnapShadowCascades((int)Cascades), QualitySettings.MaxShadowCascades);
        _activeCascades = numCascades;

        // Resolve per-cascade split distances (linear or custom monotonic ratios).
        Span<float> splitDistances = stackalloc float[4];
        ResolveCascadeDistances(effectiveShadowDistance, numCascades, splitDistances);

        // Leave room for every cascade even in the smaller editor-preview atlas. Letting the
        // first cascade consume the whole atlas leaves farther Game-camera receivers unshadowed.
        ShadowAtlas.TryInitialize();
        int atlasSize = ShadowAtlas.GetSize();
        int baseResolution = Maths.Min((int)ShadowResolution,
            numCascades > 1 ? atlasSize / 2 : atlasSize);


        // Light direction vectors
        Float3 forward = -Transform.Forward;
        Float3 right = Transform.Right;
        Float3 up = Transform.Up;

        // Render each cascade
        for (int cascadeIndex = 0; cascadeIndex < numCascades; cascadeIndex++)
        {
            float cascadeDistance = splitDistances[cascadeIndex];

            // Get shadow resolution per cascade
            int res = baseResolution;
            // Half resolution for each cascade beyond the first
            if (cascadeIndex > 0)
                res /= cascadeIndex + 1;


            int atlasX;
            int atlasY;
            Float4x4 view;
            Float4x4 proj;
            bool haveTile;
            if (reuseTiles)
            {
                // Overlay pass: reuse the tile + matrices stashed by the static build.
                Float4 cached = _cascadeAtlasParams[cascadeIndex];
                haveTile = cached.Z > 0f;
                atlasX = (int)cached.X;
                atlasY = (int)cached.Y;
                res = (int)cached.Z;
                view = _cascadeViews[cascadeIndex];
                proj = _cascadeProjs[cascadeIndex];
            }
            else
            {
                // Reserve space in shadow atlas for this cascade
                Int2? slot = ShadowAtlas.ReserveTiles(res, res, GetLightID() + cascadeIndex);
                haveTile = slot != null;
                atlasX = slot?.X ?? 0;
                atlasY = slot?.Y ?? 0;
                GetShadowMatrix(cameraPosition, res, cascadeDistance, out view, out proj);
            }

            if (haveTile)
            {
                Frustum frustum = Frustum.FromMatrix(proj * view);

                bool[] culledRenderableIndices = pipeline.CullRenderables(renderables, frustum, LayerMask.Everything);
                RenderPipeline.FilterCulledByCasterSet(culledRenderableIndices, renderables, casterSet);

                bool hasAnyCaster = false;
                for (int ri = 0; ri < renderables.Count; ri++)
                {
                    if (!culledRenderableIndices[ri])
                    {
                        hasAnyCaster = true;
                        break;
                    }
                }

                if (hasAnyCaster)
                {
                    // Upload this cascade's matrices BEFORE its CB encodes draws. Each
                    // cascade is its own submitted CB so all four don't get batched and
                    // executed against just the last cascade's matrices.
                    pipeline.AssignCameraMatrices(view, proj);

                    using var cmd = Graphics.GetCommandBuffer(s_cascadeCommandBufferNames[cascadeIndex]);
                    cmd.SetRenderTarget(ShadowAtlas.GetAtlas().frameBuffer);
                    cmd.SetViewport(atlasX, atlasY, (uint)res, (uint)res);
                    pipeline.DrawRenderables(cmd, renderables, "LightMode", "ShadowCaster", new ViewerData(GetLightPosition(), forward, right, up), culledRenderableIndices, false);
                    Graphics.Submit(cmd);
                }

                if (!reuseTiles)
                {
                    // Store cascade data for shader (even when empty, the tile is cleared to far depth).
                    _cascadeShadowMatrices[cascadeIndex] = proj * view;
                    _cascadeAtlasParams[cascadeIndex] = new Float4(atlasX, atlasY, res, cascadeDistance);
                    _cascadeViews[cascadeIndex] = view;
                    _cascadeProjs[cascadeIndex] = proj;
                }
            }
            else if (!reuseTiles)
            {
                // Failed to reserve atlas space for this cascade
                _cascadeAtlasParams[cascadeIndex] = new Float4(-1, -1, 0, cascadeDistance);
            }
        }
    }

    public override ForwardLightData GetForwardLightData()
    {
        return new ForwardLightData
        {
            Type = LightType.Directional,
            Position = Transform.Position,
            Direction = Transform.Forward,
            Color = new Float3(this.Color.R, this.Color.G, this.Color.B),
            Intensity = ResolvePhysicalIntensity(),
            Range = 0,
            SpotAngle = 0,
            InnerSpotAngle = 0,

            ShadowEnabled = CastShadows && _activeCascades > 0,
            ShadowBias = ShadowBias,
            ShadowNormalBias = ShadowNormalBias,
            ShadowStrength = ShadowStrength,
            ShadowQuality = (float)ShadowQuality,

            CascadeCount = _activeCascades,
            CascadeShadowMatrices = _cascadeShadowMatrices,
            CascadeAtlasParams = _cascadeAtlasParams,
            CascadeBlendWidth = Maths.Clamp(CascadeBlendWidth, 0f, 0.5f),
            ShadowFadeParams = ComputeShadowFadeParams(_effectiveShadowDistance, ShadowFadeFraction),
        };
    }

    internal void ResolveCascadeDistances(float effectiveShadowDistance, int numCascades, Span<float> dst)
    {
        if (numCascades <= 1)
        {
            dst[0] = effectiveShadowDistance;
            return;
        }

        if (SplitMode == CascadeSplitMode.Custom)
        {
            if (numCascades == 2)
            {
                float s0 = Maths.Clamp(Cascade2Split, 0.01f, 0.95f);
                dst[0] = effectiveShadowDistance * s0;
                dst[1] = effectiveShadowDistance;
                return;
            }
            if (numCascades >= 4)
            {
                float s0 = Maths.Clamp(Cascade4Splits.X, 0.01f, 0.90f);
                float s1 = Maths.Clamp(Cascade4Splits.Y, s0 + 0.01f, 0.94f);
                float s2 = Maths.Clamp(Cascade4Splits.Z, s1 + 0.01f, 0.98f);
                dst[0] = effectiveShadowDistance * s0;
                dst[1] = effectiveShadowDistance * s1;
                dst[2] = effectiveShadowDistance * s2;
                dst[3] = effectiveShadowDistance;
                return;
            }
        }

        float cascadeInterval = effectiveShadowDistance / numCascades;
        for (int i = 0; i < numCascades; i++)
            dst[i] = cascadeInterval * (i + 1);
    }

    internal static Float4 ComputeShadowFadeParams(float effectiveShadowDistance, float fadeFraction)
    {
        if (effectiveShadowDistance <= 0f)
            return Float4.Zero;
        float clampedFade = Maths.Clamp(fadeFraction, 0f, 0.5f);
        if (clampedFade <= 0.0001f)
            return new Float4(effectiveShadowDistance, effectiveShadowDistance, 1e4f, 0f);
        float fadeStart = effectiveShadowDistance * (1f - clampedFade);
        float invRange = 1f / Maths.Max(effectiveShadowDistance - fadeStart, 1e-4f);
        return new Float4(effectiveShadowDistance, fadeStart, invRange, 0f);
    }
}
