using System;

using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.GUI.SceneView;

/// <summary>
/// Renders a scene <see cref="Camera"/> into its own small render target so the Scene view can show
/// what that camera actually sees. The source camera keeps its identity; this view owns independent
/// pipeline targets/history and restores the source's derived render state after every invocation.
/// </summary>
internal sealed class CameraPreview : IDisposable
{
    private RenderTexture? _renderTarget;
    private CameraRenderView? _view;

    /// <summary>The camera rendered by the most recent <see cref="Render"/> call.</summary>
    public Camera? LastCamera { get; private set; }

    public Texture2D? Texture
    {
        get
        {
            if (_renderTarget == null || _renderTarget.IsDisposed) return null;
            Texture2D texture = _renderTarget.MainTexture;
            return texture.IsDisposed ? null : texture;
        }
    }

    public void Render(Camera camera, int width, int height)
    {
        if (width <= 0 || height <= 0) return;
        if (camera.IsDisposed || camera.GameObject == null) return;

        EnsureRenderTarget(width, height);
        if (_renderTarget == null) return;

        try
        {
            if (_view == null || _view.IsDisposed)
                _view = new CameraRenderView();
            _view.Render(camera, _renderTarget, new RenderingData
            {
                PublishTargetColorEncoding = true,
                PreserveShadowCache = true,
            });
            LastCamera = camera;
        }
        catch (Exception exception)
        {
            // A broken camera must not take the Scene view down with it; drop the preview instead.
            Debug.LogError($"[SceneView] Camera preview render failed: {exception.Message}");
            LastCamera = null;
        }
    }

    private void EnsureRenderTarget(int width, int height)
    {
        TextureImageFormat format = RenderTargetPreview.CameraColorFormat;
        if (_renderTarget != null && !_renderTarget.IsDisposed
            && _renderTarget.Width == width && _renderTarget.Height == height
            && _renderTarget.MainTexture.ImageFormat == format)
            return;

        if (_renderTarget != null)
            Graphics.DeferDispose(_renderTarget);
        _renderTarget = new RenderTexture(width, height, true, new[] { format });
        _renderTarget.SetDebugName("Camera preview");
        // Initialize newly allocated target memory so a failed/skipped preview never exposes
        // undefined GPU contents on Vulkan/DX12.
        using var commands = Graphics.GetCommandBuffer("CameraPreview.Clear");
        commands.SetRenderTarget(_renderTarget.frameBuffer);
        commands.SetViewport(0, 0, (uint)_renderTarget.Width, (uint)_renderTarget.Height);
        commands.DisableScissor();
        commands.ClearRenderTarget(ClearFlags.Color | ClearFlags.Depth, new XEngine.Vector.Color(0, 0, 0, 1));
        Graphics.Submit(commands);
        _renderTarget.MainTexture.Srgb = _renderTarget.MainTexture.ImageFormat == TextureImageFormat.Color4bSrgb;
    }

    public void Dispose()
    {
        _view?.Dispose();
        _view = null;
        if (_renderTarget != null)
            Graphics.DeferDispose(_renderTarget);
        _renderTarget = null;
        LastCamera = null;
    }
}
