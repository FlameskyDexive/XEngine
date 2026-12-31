using System;
using XEngine.Editor.GUI;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Runtime.GUI;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;

namespace XEngine.Editor.Core;

/// <summary>One offscreen game frame per request. No presentation surface or background rendering.</summary>
internal sealed class HeadlessGameCapture : IDisposable
{
    internal const int Width = 1920;
    internal const int Height = 1080;
    internal GraphicsBackend Backend { get; } = GraphicsBackendSelection.ResolveWindowedAuto(
        GraphicsBackendSelection.Preferred ?? GraphicsBackend.Auto);
    private readonly GameViewCameras _cameras = new();
    private RenderTexture? _target;
    private PaperRenderer? _renderer;
    private Paper? _paper;

    internal (byte[] rgba, int width, int height) Render()
    {
        // A single capture has no following render frames to resolve a missing material
        // or volume. Resolve on first use and restore the project's streaming policy.
        bool asyncEnabled = AssetLoadingConfig.AsyncEnabled;
        try
        {
            AssetLoadingConfig.AsyncEnabled = false;
            return RenderFrame();
        }
        finally
        {
            AssetLoadingConfig.AsyncEnabled = asyncEnabled;
            _cameras.Clear();
        }
    }

    private (byte[] rgba, int width, int height) RenderFrame()
    {
        var scene = Scene.Current ?? throw new InvalidOperationException("Open a scene before capturing.");
        var cameras = _cameras.Collect(scene, 0);
        if (cameras.Count == 0)
            throw new InvalidOperationException("No active camera for Display 1. Enable a camera with no target texture.");

        if (Graphics.IsHeadless)
        {
            // Require a scratch target for Initialize(null). Never substitute another driver.
            if (Backend is not (GraphicsBackend.Metal or GraphicsBackend.Vulkan
                or GraphicsBackend.Direct3D11 or GraphicsBackend.Direct3D12))
                throw new NotSupportedException("Headless screenshots require Metal, Vulkan, Direct3D 11 or Direct3D 12.");
            GraphicsBackendSelection.Preferred = Backend;
            Graphics.Initialize(false);
        }

        if (Graphics.IsDeviceLost)
            throw new InvalidOperationException("Graphics device lost. Restart the headless editor.");
        Graphics.BeginFrame();
        try
        {
            var format = RenderTargetPreview.CameraColorFormat;
            if (_target == null || _target.MainTexture.ImageFormat != format)
            {
                _target?.Dispose();
                _target = new RenderTexture(Width, Height, true, [format]);
                _target.SetDebugName("Headless Game View");
            }
            using (var clear = Graphics.GetCommandBuffer("Headless Game View Clear"))
            {
                clear.SetRenderTarget(_target.frameBuffer);
                clear.SetViewport(0, 0, Width, Height);
                clear.DisableScissor();
                clear.ClearRenderTarget(ClearFlags.Color | ClearFlags.Depth, Vector.Color.Black);
                Graphics.Submit(clear);
            }
            _target.MainTexture.Srgb = format == TextureImageFormat.Color4bSrgb;
            GameViewCameras.Render(cameras, _target, false);
            if (Application.IsPlaying) DrawGui(scene, _target);
        }
        finally
        {
            try
            {
                RenderTexture.UpdatePool();
                Graphics.FlushDeferredDisposes();
            }
            finally { Graphics.EndFrameAndWait(); }
        }

        var pixels = new byte[Width * Height * 4];
        _target.MainTexture.GetData<byte>(pixels);
        GameViewScreenshotColorSpace.PrepareCapturedRgbInPlace(pixels, _target.MainTexture.Srgb);
        return (pixels, Width, Height);
    }

    private void DrawGui(Scene scene, RenderTexture target)
    {
        if (_paper == null)
        {
            var renderer = new PaperRenderer();
            try
            {
                renderer.Initialize(Width, Height);
                renderer.UpdateProjection(Width, Height, RenderTargetPreview.RequiresYFlip);
                _paper = new Paper(renderer, Width, Height, new Quill.FontAtlasSettings());
                _renderer = renderer;
            }
            catch
            {
                renderer.Dispose();
                throw;
            }
        }
        _renderer!.SetRenderTarget(target.frameBuffer);
        _paper.BeginFrame(Time.DeltaTime, -1f);
        try { scene.OnGui(_paper); }
        finally { _paper.EndFrame(); }
    }

    internal void ReleasePlayGui()
    {
        EditorSurfaceHost.DisposePaper(_paper, _renderer);
        _paper = null;
        _renderer = null;
    }

    public void Dispose()
    {
        ReleasePlayGui();
        _target?.Dispose();
        _target = null;
    }
}
