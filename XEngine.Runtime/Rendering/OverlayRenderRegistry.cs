// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering;

/// <summary>
/// Context passed to registered <see cref="IOverlayRenderLayer"/> implementations during
/// <see cref="StandardRenderPipeline"/>'s final overlay stage (after scene cameras, post-processing,
/// and XGUI's <see cref="UI.UISurface.Overlay"/> pass).
/// </summary>
public readonly struct OverlayRenderContext
{
    public Scene? Scene { get; }
    public Camera? Camera { get; }
    public RenderTexture? Target { get; }
    public int ViewportX { get; }
    public int ViewportY { get; }
    public uint ViewportWidth { get; }
    public uint ViewportHeight { get; }
    public bool IsPresentation { get; }
    public bool IsSceneView { get; }
    public bool SkipUI { get; }
    public Float4x4 CameraView { get; }
    public Float4x4 CameraProjection { get; }

    public OverlayRenderContext(
        Scene? scene,
        Camera? camera,
        RenderTexture? target,
        int viewportX,
        int viewportY,
        uint viewportWidth,
        uint viewportHeight,
        bool isPresentation,
        bool isSceneView,
        bool skipUI,
        Float4x4 cameraView,
        Float4x4 cameraProjection)
    {
        Scene = scene;
        Camera = camera;
        Target = target;
        ViewportX = viewportX;
        ViewportY = viewportY;
        ViewportWidth = viewportWidth;
        ViewportHeight = viewportHeight;
        IsPresentation = isPresentation;
        IsSceneView = isSceneView;
        SkipUI = skipUI;
        CameraView = cameraView;
        CameraProjection = cameraProjection;
    }

    /// <summary>
    /// Updates <see cref="GlobalUniforms"/> view/projection matrices (and their inverses) and
    /// uploads the global UBO so subsequent <see cref="CommandBuffer"/> draws use them.
    /// </summary>
    public void SetCameraMatrices(Float4x4 view, Float4x4 projection)
    {
        Float4x4 viewProj = projection * view;
        GlobalUniforms.SetMatrixV(view);
        GlobalUniforms.SetMatrixIV(view.Invert());
        GlobalUniforms.SetMatrixP(projection);
        GlobalUniforms.SetMatrixVP(viewProj);
        GlobalUniforms.SetMatrixIP(projection.Invert());
        GlobalUniforms.SetMatrixIVP(viewProj.Invert());
        GlobalUniforms.Upload();
    }
}

/// <summary>
/// Optional package-owned overlay rendering layer (e.g. FairyGUI ScreenSpaceOverlay) invoked by
/// <see cref="StandardRenderPipeline"/> after scene rendering and post-processing.
/// </summary>
public interface IOverlayRenderLayer
{
    /// <summary>Lower values render first.</summary>
    int Priority { get; }

    /// <summary>Records and submits any overlay draw calls for the active frame.</summary>
    void RenderOverlay(in OverlayRenderContext context);
}

/// <summary>
/// Global registry of optional <see cref="IOverlayRenderLayer"/> renderers. Zero overhead when empty.
/// </summary>
public static class OverlayRenderRegistry
{
    private static readonly List<IOverlayRenderLayer> s_layers = new();
    private static bool s_dirty;

    /// <summary>True when at least one overlay layer is registered.</summary>
    public static bool HasLayers => s_layers.Count > 0;

    public static void Register(IOverlayRenderLayer layer)
    {
        if (layer == null)
            return;

        for (int i = 0; i < s_layers.Count; i++)
        {
            if (ReferenceEquals(s_layers[i], layer))
                return;
        }

        s_layers.Add(layer);
        s_dirty = true;
    }

    public static void Unregister(IOverlayRenderLayer layer)
    {
        if (layer == null)
            return;

        if (s_layers.Remove(layer))
            s_dirty = true;
    }

    public static void Clear()
    {
        s_layers.Clear();
        s_dirty = false;
    }

    [OnAssemblyUnload]
    internal static void ClearForReload() => Clear();

    internal static void RenderAll(in OverlayRenderContext context)
    {
        if (s_layers.Count == 0)
            return;

        if (s_dirty)
        {
            s_layers.Sort(static (a, b) => a.Priority.CompareTo(b.Priority));
            s_dirty = false;
        }

        for (int i = 0; i < s_layers.Count; i++)
        {
            try
            {
                s_layers[i].RenderOverlay(in context);
            }
            catch (Exception ex)
            {
                Debug.LogError($"OverlayRenderLayer '{s_layers[i].GetType().Name}' failed: {ex.Message}");
            }
        }
    }
}
