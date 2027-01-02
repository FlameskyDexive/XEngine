using System.Collections.Generic;
using XEngine.Editor.GUI;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Runtime.SceneManagement;

namespace XEngine.Editor.Core;

/// <summary>Display camera selection and stack rendering shared by the panel and offscreen captures.</summary>
internal sealed class GameViewCameras
{
    /// <summary>
    /// Collect scene cameras for Game View without LINQ. Reads the scene's enabled-camera registry
    /// (<see cref="Scene.CollectEnabledCameras"/>) instead of walking every active GameObject with
    /// GetComponent: this runs every frame and the walk cost ~4 ms at 100k objects.
    /// </summary>
    private readonly List<Camera> _enabledCameras = new();
    private readonly List<Camera> _gameViewCameras = new();

    private readonly List<Camera> _cameraBases = new();
    private readonly List<Camera> _orderedCameras = new();
    private readonly HashSet<Camera> _usedOverlays = new();

    internal void Clear()
    {
        _enabledCameras.Clear();
        _gameViewCameras.Clear();
        _cameraBases.Clear();
        _orderedCameras.Clear();
        _usedOverlays.Clear();
    }

    internal List<Camera> Collect(Scene scene, int displayIndex)
    {
        _gameViewCameras.Clear();
        _enabledCameras.Clear();

        if (SceneManager.HasAnyManagedScenes())
        {
            for (int s = 0; s < SceneManager.SceneCount; s++)
            {
                Scene loaded = SceneManager.GetSceneAt(s);
                if (!loaded.IsDisposed && loaded.IsLoaded && loaded.IsActive)
                    loaded.CollectEnabledCameras(_enabledCameras);
            }
            if (SceneManager.GetDontDestroyOnLoadScene() is { IsDisposed: false, IsActive: true } ddol)
                ddol.CollectEnabledCameras(_enabledCameras);
            if (!SceneManager.IsSceneLoaded(scene) && !scene.IsDisposed)
                scene.CollectEnabledCameras(_enabledCameras);
        }
        else
        {
            scene.CollectEnabledCameras(_enabledCameras);
        }

        for (int i = 0; i < _enabledCameras.Count; i++)
        {
            Camera cam = _enabledCameras[i];
            GameObject? go = cam.GameObject;
            if (go == null || go.HideFlags.HasFlag(HideFlags.HideAndDontSave))
                continue;

            // Only cameras aimed at the display this view is showing. Overlays stay in the list —
            // BuildRenderOrder places each one right after the Base camera that stacks it.
            if (cam.TargetDisplay == displayIndex && cam.Target == null)
                _gameViewCameras.Add(cam);
        }

        Camera.BuildRenderOrder(_gameViewCameras, _cameraBases, _orderedCameras, _usedOverlays);
        return _orderedCameras;
    }

    internal static void Render(List<Camera> cameras, RenderTexture target, bool showGizmos)
    {
        RenderStats.BeginFrame();
        FrameDebugger.BeginTargetScope(FrameDebuggerScopeKind.GameView);
        try
        {
            Camera? currentBaseCamera = null;
            for (int i = 0; i < cameras.Count; i++)
            {
                Camera cam = cameras[i];
                if (cam.RenderType == CameraRenderType.Base)
                    currentBaseCamera = cam;
                RenderTexture? originalTarget = cam.Target;
                try
                {
                    cam.Target = target;
                    cam.UpdateRenderData();

                    // Stacked overlays draw onto the Base camera's color target, so only the
                    // last camera of a stack blits to this view's render texture.
                    bool shareColor = cam.RenderType == CameraRenderType.Overlay && currentBaseCamera != null;
                    var renderData = new RenderingData
                    {
                        DisplayGizmos = showGizmos,
                        PublishTargetColorEncoding = true,
                        StackShareColor = shareColor,
                        StackBaseCamera = shareColor ? currentBaseCamera : null,
                        StackSkipFinalBlit = i + 1 < cameras.Count
                            && cameras[i + 1].RenderType == CameraRenderType.Overlay,
                    };

                    var pipeline = cam.Pipeline ?? StandardRenderPipeline.Default;
                    using var inputScope = new GameViewInputHandler.RenderScope();
                    pipeline.Render(cam, renderData);
                }
                finally
                {
                    cam.Target = originalTarget;
                }
            }
        }
        finally
        {
            FrameDebugger.EndTargetScope();
            RenderStats.EndFrame();
        }
    }
}
