// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Runtime.Resources;

namespace XEngine.Runtime.Rendering;

/// <summary>
/// Provides access to rendering resources for image effects.
/// Passed to effects during rendering to give access to all necessary buffers and state.
/// </summary>
public sealed class RenderContext : IDisposable
{
    /// <summary>Unified prepass. InternalDepth = depth, InternalTextures[0] = view-space normals,
    /// InternalTextures[1] = motion (.rg) + roughness (.b) + metallic (.a).</summary>
    public RenderTexture DepthNormals { get; set; }

    /// <summary>Per-pixel screen-space motion vectors in .rg (roughness/metallic packed in .ba).
    /// This is attachment 1 of the unified prepass and is always produced.</summary>
    public Texture2D MotionVectors { get; set; }

    /// <summary>The scene color buffer (forward-rendered opaques + skybox).</summary>
    public RenderTexture SceneColor { get; set; }

    /// <summary>Real-time GI albedo capture: rgb = linear albedo, a = AO. Forward renders the
    /// GiAlbedo LightMode pass; deferred reuses the GBuffer albedo attachment. Null when the
    /// realtime GI effect is inactive.</summary>
    public Texture2D GiAlbedoTexture { get; set; }

    public Camera Camera { get; set; }
    /// <summary>Renderables and lights collected for this camera frame. Surface Cache uses these
    /// lists to seed world-space patch updates without walking the scene a second time.</summary>
    public IReadOnlyList<IRenderable>? Renderables { get; set; }
    public IReadOnlyList<IRenderableLight>? Lights { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }

    /// <summary>Whether the camera target is the editor/player presentation surface. Post-process
    /// row-origin handling differs for an offscreen capture target.</summary>
    public bool PublishTargetColorEncoding { get; set; }

    /// <summary>Whether post-processing preserves destination alpha instead of forcing opaque alpha = 1.</summary>
    public bool AllowPostProcessAlphaOutput { get; set; }

    public RenderStage CurrentStage { get; set; }

    private readonly List<RenderTexture> _replacedRTs = new();

    /// <summary>
    /// Replaces the scene color buffer with a new one (e.g., for HDR to LDR conversion).
    /// Only allowed during PostProcess stage. Preserves incoming color encoding across pooled
    /// buffers; an effect that encodes RGB must set the returned texture's Srgb flag afterwards.
    /// </summary>
    public RenderTexture ReplaceSceneColor(RenderTexture newBuffer)
    {
        if (CurrentStage != RenderStage.PostProcess)
            throw new InvalidOperationException("ReplaceSceneColor can only be called during PostProcess stage");

        if (SceneColor != null)
        {
            newBuffer.MainTexture.Srgb = SceneColor.MainTexture.Srgb;
            if (!_replacedRTs.Contains(SceneColor))
                _replacedRTs.Add(SceneColor);
        }

        SceneColor = newBuffer;
        return newBuffer;
    }

    internal List<RenderTexture> GetReplacedRTs() => _replacedRTs;

    public void Dispose()
    {
        _replacedRTs.Clear();
        DepthNormals = null!;
        MotionVectors = null!;
        SceneColor = null!;
        GiAlbedoTexture = null;
        Camera = null!;
        Renderables = null;
        Lights = null;
        Width = 0;
        Height = 0;
        PublishTargetColorEncoding = false;
        AllowPostProcessAlphaOutput = false;
    }
}
