using System;
using System.Collections.Generic;

using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering;

/// <summary>
/// One auxiliary view of an existing camera. Keeps pipeline resources and motion state separate
/// without replacing the camera seen by effects, scripts or render extensions. Explicitly owned
/// by the view and also retired when its source camera is destroyed. Never keyed by target size.
/// </summary>
internal sealed class CameraRenderView : IDisposable
{
    private Camera? _camera;
    private RenderPipeline? _pipeline;
    private List<RenderPipeline>? _resourceOwners;
    private Float4x4 _previous;
    private bool _hasPrevious;
    private uint _width, _height;
    private bool _rendering;
    private bool _disposed;

    internal bool IsDisposed => _disposed;

    internal void RegisterRenderResourceOwner(RenderPipeline pipeline)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _resourceOwners ??= new List<RenderPipeline>(1);
        if (!_resourceOwners.Contains(pipeline))
            _resourceOwners.Add(pipeline);
    }

    internal void Render(Camera camera, RenderTexture target, in RenderingData data)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ObjectDisposedException.ThrowIf(camera.IsDisposed, camera);
        if (_rendering)
            throw new InvalidOperationException("A camera view cannot render recursively.");

        RenderPipeline pipeline = camera.Pipeline ?? StandardRenderPipeline.Default;
        if (!ReferenceEquals(_camera, camera) || !ReferenceEquals(_pipeline, pipeline))
        {
            ReleaseResources();
            _camera?.UnregisterRenderView(this);
            _camera = camera;
            _pipeline = pipeline;
            camera.RegisterRenderView(this);
        }

        var state = new Camera.RenderState(camera);
        CameraRenderView? previousView = camera.RenderViewOverride;
        _rendering = true;
        try
        {
            camera.RenderViewOverride = this;
            camera.Target = target;
            camera.UpdateRenderData();
            if (_width != camera.PixelWidth || _height != camera.PixelHeight)
                _hasPrevious = false;
            _width = camera.PixelWidth;
            _height = camera.PixelHeight;
            camera.SetPreviousRenderMatrix(_previous, _hasPrevious);
            pipeline.Render(camera, data);
            _previous = camera.PreviousViewProjectionMatrix;
            _hasPrevious = camera.HasPreviousViewProjectionMatrix;
        }
        catch
        {
            _hasPrevious = false;
            throw;
        }
        finally
        {
            state.Restore(camera);
            camera.RenderViewOverride = previousView;
            _rendering = false;
        }
    }

    private void ReleaseResources()
    {
        if (_resourceOwners != null)
        {
            for (int i = 0; i < _resourceOwners.Count; i++)
            {
                try { _resourceOwners[i].ReleaseCameraViewResources(this); }
                catch (Exception exception) { Debug.LogError($"Camera view cleanup failed: {exception.Message}"); }
            }
            _resourceOwners.Clear();
        }
        _hasPrevious = false;
        _width = _height = 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ReleaseResources();
        _camera?.UnregisterRenderView(this);
        _camera = null;
        _pipeline = null;
    }
}
