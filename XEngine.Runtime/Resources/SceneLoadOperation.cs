// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using XEngine.Async;
using XEngine.Echo;

namespace XEngine.Runtime.Resources;

/// <summary>A game-thread scene transition. Await it for the activated scene or poll its status.</summary>
public sealed class SceneLoadOperation : AsyncOperation
{
    private static SceneLoadOperation? s_pending;
    private static readonly Profiling.ProfilerMarker s_activate = new("Scene activation");
    private readonly XTaskCompletionSource<Scene> _completion = new();
    private readonly Guid _guid;
    private AssetBackendBase? _backend;
    private Task<EchoObject?>? _read;
    private SceneReadContext? _context;
    private IEnumerator<int>? _steps;
    private Scene? _scene;
    private bool _advancing;
    private bool _activating;
    internal bool IsInitialPlayerScene;
    internal IEnumerator<bool>? StartupSteps;

    /// <summary>Invoked on the game thread once after construction, before replacing the
    /// active scene. Throwing here aborts the transition and preserves the old scene.</summary>
    public event Action<Scene>? BeforeActivation;

    /// <summary>Resume on the game thread after the new scene has been enabled.</summary>
    public XTaskAwaiter<Scene> GetAwaiter() => _completion.Task.GetAwaiter();

    private SceneLoadOperation(Guid guid)
    {
        _guid = guid;
        _backend = AssetDatabase.Current;
    }

    // Play mode can supply its in-memory snapshot so unsaved objects and even
    // scenes without an asset GUID go through the same budgeted construction.
    internal static SceneLoadOperation Start(Guid guid, EchoObject? snapshot = null)
    {
        if (snapshot == null && guid == Guid.Empty) throw new ArgumentException("Missing scene GUID.", nameof(guid));
        if (XTaskLoopHelper.IsInitialized && Environment.CurrentManagedThreadId != XTaskLoopHelper.MainThreadId)
            throw new InvalidOperationException("LoadSceneAsync must start on the game thread.");
        var previous = s_pending;
        var next = s_pending = new SceneLoadOperation(guid);
        if (snapshot != null) next._read = Task.FromResult<EchoObject?>(snapshot);
        previous?.Cancel();
        return next;
    }

    internal static void CancelPending() => s_pending?.Cancel();
    internal static void Tick(long simulationStart = 0) => s_pending?.Advance(simulationStart);

    // Package handles own their activation policy. Build with the same frame budget
    // without replacing or cancelling an unrelated game-level transition.
    internal static SceneLoadOperation ForBundle(Guid guid, Task<EchoObject?> read)
        => new(guid) { _read = read };

    internal void AdvanceConstruction() => Advance(0, constructOnly: true);

    internal static double ConstructionBudget(double elapsedMs, int fps)
    {
        // Leave a third of the frame for rendering and late work. Prefer forward
        // progress on busy frames: the loop always finishes one indivisible step.
        double frameMs = 1000.0 / (fps > 0 ? fps : 60);
        return Math.Max(0, Math.Min(AssetLoadingConfig.SceneLoadBudgetMilliseconds,
            frameMs * (2.0 / 3.0) - elapsedMs));
    }

    /// <summary>Cancel on the game thread. Any outstanding read is discarded when it completes.</summary>
    public void Cancel()
    {
        if (IsDone || IsCanceled || _activating) return;
        IsCanceled = true;
        if (s_pending == this) s_pending = null;
        // OnAddedToScene may itself start a transition. Do not dispose a running iterator.
        if (!_advancing) Finish();
    }

    private void Advance(long simulationStart, bool constructOnly = false)
    {
        if (_advancing) return;
        _advancing = true;
        try
        {
            if (_backend != AssetDatabase.Current) { Cancel(); return; }
            long start = Stopwatch.GetTimestamp();
            double budget = ConstructionBudget(simulationStart == 0 ? 0 :
                Stopwatch.GetElapsedTime(simulationStart, start).TotalMilliseconds, Application.TargetFrameRate);
            if (_scene == null)
            {
                _read ??= (_backend ?? throw new InvalidOperationException("No asset backend.")).ReadSceneAsync(_guid);
                if (StartupSteps != null)
                {
                    if (StartupSteps.MoveNext() || IsCanceled) return;
                    StartupSteps.Dispose();
                    StartupSteps = null;
                }
                if (!_read.IsCompleted) return;
                var data = _read.GetAwaiter().GetResult() ?? throw new FileNotFoundException($"Scene {_guid} not found.");
                _read = null;
                _context = new SceneReadContext(data);
                _scene = Serializer.Deserialize<Scene>(data, _context) ?? throw new InvalidDataException("Invalid scene.");
                if (_guid != Guid.Empty) _scene.AssetID = _guid;
                _steps = _context.Build(_scene).GetEnumerator();
                Progress = 0.1f;
            }

            int remaining = Math.Max(1, AssetLoadingConfig.SceneLoadStepsPerFrame);
            while (_steps != null && !IsCanceled)
            {
                if (!_steps.MoveNext())
                {
                    _steps.Dispose();
                    _steps = null;
                    _context = null;
                    Progress = 0.9f;
                    break;
                }
                Progress = 0.1f + 0.79f * _steps.Current / Math.Max(1, _context!.EstimatedSteps);
                if (--remaining == 0 || Stopwatch.GetElapsedTime(start).TotalMilliseconds >= budget)
                    return;
            }
            if (IsCanceled || !AllowSceneActivation) return;
            if (constructOnly)
            {
                Progress = 1;
                Finish();
                return;
            }
            var prepare = BeforeActivation;
            BeforeActivation = null;
            prepare?.Invoke(_scene);
            if (IsCanceled || !AllowSceneActivation) return;
            s_pending = null;
            _activating = true;
            bool initial = IsInitialPlayerScene && Scene.Current == null && !Graphics.IsHeadless;
            using (s_activate.Auto()) Scene.Load(_scene);
            if (initial && ReferenceEquals(Scene.Current, _scene)) _scene.PrepareInitialRender();
            Progress = 1;
            Finish();
        }
        catch (Exception ex)
        {
            Error = ex;
            Finish();
        }
        finally
        {
            _advancing = false;
            if (IsCanceled && !IsDone) Finish();
        }
    }

    private void Finish()
    {
        if (s_pending == this) s_pending = null;
        IsDone = true;
        BeforeActivation = null;
        StartupSteps?.Dispose();
        StartupSteps = null;
        Scene? scene = _scene;
        _scene = null;
        _backend = null;
        _steps?.Dispose();
        _steps = null;
        if (_read != null)
            _ = _read.ContinueWith(static t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
        _read = null;
        if ((IsCanceled || Error != null) && !ReferenceEquals(scene, Scene.Current)) scene?.Dispose();
        if (IsCanceled || Error != null) _context?.DisposeObjects();
        _context = null;
        if (IsCanceled) _completion.TrySetCanceled();
        else if (Error != null) _completion.TrySetException(Error);
        else _completion.TrySetResult(scene!);
        NotifyCompleted();
    }
}

// Keep one Echo identity map across frames. Traverse serialized children depth first, in the
// same order as GameObject.Deserialize, so shared components and forward references survive.
internal class HierarchyReadContext : SerializationContext
{
    private readonly Stack<(GameObject Parent, EchoObject Tags, int Index)> _children = new();
    internal void QueueChildren(GameObject parent, EchoObject? tags)
    {
        if (tags?.Count > 0) _children.Push((parent, tags, 0));
    }

    internal bool ReadNextChild()
    {
        if (!_children.TryPop(out var frame)) return false;
        if (frame.Index + 1 < frame.Tags.Count)
            _children.Push((frame.Parent, frame.Tags, frame.Index + 1));
        frame.Parent.DeserializeChild(frame.Tags[frame.Index], this);
        return true;
    }
}

internal sealed class SceneReadContext : HierarchyReadContext
{
    private EchoObject? _entries;
    private GameObject[]? _objects;
    internal int EstimatedSteps => (_objects?.Length ?? 0) * 6;

    internal SceneReadContext(EchoObject root)
    {
        EchoObject body = root.Get("$value") ?? root;
        var field = body.Get("serializeObj") ?? throw new InvalidDataException("Scene object list is missing.");
        var array = field.Get("$value") ?? field;
        if (!array.TryGet("array", out var entries) || entries?.TagType != EchoType.List)
            throw new InvalidDataException("Invalid scene object list.");
        DeferUntilGraphComplete = true;
        OnDeserialize = (data, type, _) =>
        {
            if (type != typeof(GameObject[]) || !ReferenceEquals(data, array))
                return (false, null);
            OnDeserialize = null;
            _entries = entries;
            _objects = new GameObject[entries.Count];
            if (data.TryGet("$id", out var id))
            {
                idToObject[id!.IntValue] = _objects;
                fullyDefinedIds.Add(id.IntValue);
            }
            // Scene.OnAfterDeserialize leaves its identifier tables intact until RestoreObjects.
            return (true, null);
        };
    }

    internal IEnumerable<int> Build(Scene scene)
    {
        if (_objects == null || _entries == null) throw new InvalidDataException("Scene object list is missing.");
        int steps = 0;
        for (int i = 0; i < _objects.Length; i++)
        {
            _objects[i] = Serializer.Deserialize<GameObject>(_entries[i], this)!;
            yield return ++steps;
            while (ReadNextChild()) yield return ++steps;
        }
        _entries = null;
        DeferUntilGraphComplete = false;
        RunDeferredActions();
        foreach (var _ in scene.RestoreObjects(_objects, preload: true))
            yield return Math.Min(++steps, EstimatedSteps);
    }

    internal void DisposeObjects()
    {
        if (_objects == null) return;
        foreach (var obj in _objects) obj?.Dispose();
    }
}
