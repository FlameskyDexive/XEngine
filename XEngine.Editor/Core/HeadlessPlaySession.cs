using System;
using System.Threading;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Projects.Settings;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace XEngine.Editor.Core;

/// <summary>Drives the normal Game simulation on the editor's dispatcher thread without a window.</summary>
internal sealed class HeadlessPlaySession : Game, IDisposable
{
    private const int TargetFps = 60;
    private Echo.EchoObject? _snapshot;
    private Guid _sceneId;
    private bool _dirty;
    private volatile bool _quit;
    private long _lastTick;
    private long _nextTick;
    private Float2? _previousSize;

    internal readonly HeadlessGameCapture Capture = new();
    internal bool HasUnsavedEdits => _snapshot != null ? _dirty : EditorSceneManager.IsDirty;
    internal string? LastError { get; private set; }

    internal void Play()
    {
        if (Application.IsPlaying) return;
        if (_snapshot != null)
            throw new InvalidOperationException("Run stop to finish restoring the previous edit scene.");
        if (PrefabEditingMode.IsEditing)
            throw new InvalidOperationException("Close the prefab before entering Play Mode.");
        var scene = Scene.Current ?? throw new InvalidOperationException("Open a scene before entering Play Mode.");
        Undo.CommitNumericEdits();
        _snapshot = Echo.Serializer.Serialize(scene) ?? throw new InvalidOperationException("Cannot snapshot the scene.");
        _dirty = EditorSceneManager.IsDirty;
        _sceneId = scene.AssetID;
        _previousSize = GameCanvas.ScreenSizeOverride;
        LastError = null;
        Selection.Clear();
        Undo.Clear();
        Scene.Unload();
        Time.TimeStack.Push(new TimeData());
        try
        {
            _quit = false;
            HeadlessExitRequested = RequestStop;
            Application.IsPlaying = true;
            GameCanvas.ScreenSizeOverride = new Float2(HeadlessGameCapture.Width, HeadlessGameCapture.Height);
            Application.IsPaused = Application.StepRequested = false;
            QualitySettings.ApplyPlayerDefaults();
            EditorRegistries.GetSettings<GeneralSettings>().Apply();
            EditorRegistries.GetSettings<GraphicsSettings>().Apply();
            EditorRegistries.GetSettings<PlayerSettings>().Apply();
            ResetFixedTimeAccumulator();
            LoadSnapshot();
            EditorRegistries.GetSettings<PhysicsSettings>().Apply();
            _lastTick = Stopwatch.GetTimestamp();
            // Start and the first Update must have run when the CLI reports success.
            Advance(1f / TargetFps);
            _nextTick = _lastTick + Stopwatch.Frequency / TargetFps;
        }
        catch
        {
            Stop();
            throw;
        }
    }

    private void LoadSnapshot()
    {
        var scene = Echo.Serializer.Deserialize<Scene>(_snapshot!, Importers.ImportHelper.CreateTrackingContext())
            ?? throw new InvalidOperationException("Cannot restore the scene snapshot.");
        scene.AssetID = _sceneId;
        EditorAssetBackend.Instance?.PrepareSceneAnimationAssets(scene);
        Scene.Load(scene);
    }

    private void RequestStop() => _quit = true;

    internal void Stop()
    {
        if (_snapshot == null) return;
        Selection.Clear();
        // Deliver OnDisable while lifecycle callbacks are still enabled.
        Scene.Unload();
        // If restoration fails, a retry must not pop the editor clock a second time.
        if (Application.IsPlaying)
        {
            HeadlessExitRequested = null;
            PlayerPrefs.SaveSilently();
            Application.IsPlaying = Application.IsPaused = Application.StepRequested = false;
            InputInjector.Reset();
            GameCanvas.ScreenSizeOverride = _previousSize;
            Time.TimeStack.Pop();
            ResetFixedTimeAccumulator();
            Capture.ReleasePlayGui();
        }
        QualitySettings.ApplyEditorDefaults();
        EditorRegistries.GetSettings<GraphicsSettings>().Apply();
        LoadSnapshot();
        Undo.Clear();
        EditorSceneManager.IsDirty = _dirty;
        _snapshot = null;
    }

    // An IPC wake-up between updates must not add extra simulation steps. Discard
    // long stalls (e.g. the first shader compilation) instead of replaying a backlog.
    [HotPath]
    internal int Tick()
    {
        if (!Application.IsPlaying) return Timeout.Infinite;
        long now = Stopwatch.GetTimestamp();
        if (!_quit && now >= _nextTick)
        {
            float dt = Math.Min(0.1f, (float)Stopwatch.GetElapsedTime(_lastTick, now).TotalSeconds);
            _lastTick = now;
            _nextTick = now + Stopwatch.Frequency / TargetFps;
            try { Advance(dt); }
            catch (Exception error) { Fail(error); }
        }
        if (_quit)
        {
            try { Stop(); }
            catch (Exception error) { Fail(error); }
            return Timeout.Infinite;
        }
        return (int)Math.Ceiling(Math.Max(0, _nextTick - Stopwatch.GetTimestamp()) * 1000d / Stopwatch.Frequency);
    }

    private void Fail(Exception error)
    {
        LastError = error.Message;
        Debug.LogError("Headless Play stopped: " + error);
        _quit = true;
    }

    [HotPath]
    private void Advance(float delta)
    {
        Time.CurrentTime.Update(delta);
        Input.UpdateActions(Time.UnscaledDeltaTime);
        try { SimulationStep(Time.DeltaTime); }
        finally { Application.IsGameplayExecuting = false; }
    }

    [HotPath]
    public override void OnUpdate(Scene? scene)
    {
        Application.IsGameplayExecuting = Application.ShouldRunGameplay;
        try { scene?.Update(); }
        finally { Application.IsGameplayExecuting = false; }
    }

    public void Dispose()
    {
        try { Stop(); }
        finally { Capture.Dispose(); }
    }
}
