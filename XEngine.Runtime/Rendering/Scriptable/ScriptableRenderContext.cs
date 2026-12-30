// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Runtime.Resources;

namespace XEngine.Runtime.Rendering;

/// <summary>
/// Per-camera frame state shared by <see cref="RenderPass"/> implementations.
/// Owned and reused by <see cref="StandardRenderPipeline"/>; do not allocate per frame.
/// </summary>
public sealed class ScriptableRenderContext
{
    public Camera Camera = null!;
    public RenderingData RenderingData;
    public RenderPipeline.CameraSnapshot Snapshot;
    public RenderTexture? Target;
    public RenderTexture? ColorRT;
    public RenderTexture? Prepass;
    internal RenderTexture? CameraMotion;
    /// <summary>Object and camera velocity on MRT, camera reprojection otherwise.</summary>
    public Texture2D? MotionVectors => Prepass != null && Prepass.InternalTextures.Length > 1
        ? Prepass.InternalTextures[1] : CameraMotion?.MainTexture;
    public RenderTexture? OpaqueColor;
    public List<IRenderable> Renderables = null!;
    public List<IRenderableLight> Lights = null!;
    // Resolve before editor object-light overrides so navigation cannot move the sun.
    internal XEngine.Vector.Float3 SkyboxSunDirection;
    public bool[] CulledRenderableIndices = Array.Empty<bool>();
    public SceneLightSystem? LightSystem;
    public bool IsHdr;
    internal bool UseSrgbLdrTarget;
    public RenderFeatureRequirements RequiredFeatures;
    internal bool OpaqueCopyConditionalOnShader;
    internal bool AnyVisibleRequiresOpaqueTexture;

    public void ClearFrameTargets()
    {
        Target = null;
        ColorRT = null;
        Prepass = null;
        CameraMotion = null;
        OpaqueColor = null;
        LightSystem = null;
        Camera = null!;
        CulledRenderableIndices = Array.Empty<bool>();
        OpaqueCopyConditionalOnShader = false;
        AnyVisibleRequiresOpaqueTexture = false;
    }
}
