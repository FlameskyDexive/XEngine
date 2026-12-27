// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using XEngine.Async;
using XEngine.Echo;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>Budgeted object construction. A held operation publishes no objects to the live scene.</summary>
public abstract class AsyncInstantiateOperation : AsyncOperation
{
    private static readonly List<AsyncInstantiateOperation> s_pending = [];
    private static readonly List<AsyncInstantiateOperation> s_batch = [];
    private static long s_turn;
    private long _lastTurn;
    private static float s_budgetMs = 2;
    private static bool s_clearing;
    private bool _advancing;
    private readonly CancellationToken _token;
    private protected bool Prepared;
    private protected bool Blocking;
    private protected abstract bool TargetLost { get; }
    private protected abstract bool Step();
    private protected abstract void Finish();

    public EngineObject[]? Result { get; private protected set; }

    private protected AsyncInstantiateOperation(CancellationToken token)
    {
        CheckThread();
        _token = token;
    }

    private static void CheckThread()
    {
        if (XTaskLoopHelper.IsInitialized && Environment.CurrentManagedThreadId != XTaskLoopHelper.MainThreadId)
            throw new InvalidOperationException("InstantiateAsync must be driven from the game thread.");
    }

    private protected void Schedule()
    {
        if (_token.IsCancellationRequested || s_clearing) Cancel();
        else
        {
            _lastTurn = ++s_turn;
            s_pending.Add(this);
        }
    }

    public bool IsWaitingForSceneActivation() => Prepared && !AllowSceneActivation && !IsDone;

    public static float GetIntegrationTimeMS() => s_budgetMs;

    public static void SetIntegrationTimeMS(float integrationTimeMS)
    {
        if (!(integrationTimeMS > 0) || !float.IsFinite(integrationTimeMS))
            throw new ArgumentOutOfRangeException(nameof(integrationTimeMS));
        s_budgetMs = integrationTimeMS;
    }

    public void Cancel()
    {
        CheckThread();
        if (IsDone) return;
        IsCanceled = true;
        if (!_advancing) Complete();
    }

    /// <summary>Explicit blocking escape hatch. Normal frame processing never calls this.</summary>
    public void WaitForCompletion()
    {
        CheckThread();
        if (_advancing) throw new InvalidOperationException("Cannot wait from this operation's callback.");
        Blocking = AllowSceneActivation = true;
        while (!IsDone) Advance();
    }

    internal static void CancelAll()
    {
        s_clearing = true;
        try { foreach (var op in s_pending.ToArray()) op.Cancel(); }
        finally { s_clearing = false; }
    }

    internal static void Tick(long simulationStart = 0)
    {
        if (s_pending.Count == 0 || s_batch.Count != 0) return;
        long start = Stopwatch.GetTimestamp();
        double elapsed = simulationStart == 0 ? 0 : Stopwatch.GetElapsedTime(simulationStart, start).TotalMilliseconds;
        double budget = Math.Min(s_budgetMs, SceneLoadOperation.ConstructionBudget(elapsed, Application.TargetFrameRate));
        int remaining = Math.Max(1, AssetLoadingConfig.SceneLoadStepsPerFrame);
        // Callbacks may enqueue or cancel operations. Never iterate the live list through one.
        s_batch.AddRange(s_pending);
        try
        {
            // Equal-priority operations take turns even when we can afford only one node per frame.
            if (s_batch.Count > 1)
                s_batch.Sort(static (a, b) => a.priority != b.priority
                    ? b.priority.CompareTo(a.priority) : a._lastTurn.CompareTo(b._lastTurn));
            bool advanced;
            do
            {
                advanced = false;
                foreach (var op in s_batch)
                {
                    if (!op.Advance()) continue;
                    op._lastTurn = ++s_turn;
                    advanced = true;
                    if (--remaining == 0 || Stopwatch.GetElapsedTime(start).TotalMilliseconds >= budget) return;
                }
            } while (advanced);
        }
        finally { s_batch.Clear(); }
    }

    private bool Advance()
    {
        if (IsDone || _advancing) return false;
        _advancing = true;
        try
        {
            if (_token.IsCancellationRequested || TargetLost) IsCanceled = true;
            else if (!Blocking && IsWaitingForSceneActivation()) return false;
            else return Step();
        }
        catch (Exception ex) { Error = ex; }
        finally
        {
            _advancing = false;
            if (IsCanceled || Error != null || Progress == 1) Complete();
        }
        return false;
    }

    private void Complete()
    {
        IsDone = true;
        s_pending.Remove(this);
        Finish();
        NotifyCompleted();
    }
}

public sealed class AsyncInstantiateOperation<T> : AsyncInstantiateOperation where T : EngineObject
{
    private readonly XTaskCompletionSource<T[]> _completion = new();
    private readonly int _count;
    private readonly int _componentIndex = -1;
    private readonly bool _worldSpace;
    private readonly Guid _prefabId;
    private readonly bool _isPrefab;
    private readonly Float3? _worldScale;
    private InstanceLinks? _links;
    private T[]? _instances;
    private Scene? _scene;
    private GameObject? _parent;
    private GameObject? _source;
    private Float3[] _positions;
    private Quaternion[] _rotations;
    private EchoObject? _snapshot;
    private AssetBackendBase? _backend;
    private IEnumerator<bool>? _builder;
    private readonly List<GameObject> _roots = [];
    private int _integrated;

    public new T[]? Result => (T[]?)base.Result;
    public XTaskAwaiter<T[]> GetAwaiter() => _completion.Task.GetAwaiter();

    private protected override bool TargetLost => _scene is { IsDisposed: true } || _parent is { IsDisposed: true }
        || (_parent != null && _parent.Scene != _scene) || (_backend != null && _backend != AssetDatabase.Current);

    private AsyncInstantiateOperation(int count, InstantiateParameters parameters, CancellationToken token) : base(token)
    {
        if (count < 1) throw new ArgumentOutOfRangeException(nameof(count));
        _count = count;
        _parent = parameters.parent?.GameObject;
        if (parameters.parent != null && _parent == null) throw new ArgumentException("Detached parent transform.");
        // Unity gives the parent's scene precedence over an explicit scene.
        _scene = _parent != null ? _parent.Scene : parameters.scene ?? Scene.Current;
        _worldSpace = parameters.worldSpace;
        _positions = [];
        _rotations = [];
    }

    internal AsyncInstantiateOperation(EngineObject original, int count, ReadOnlySpan<Float3> positions,
        ReadOnlySpan<Quaternion> rotations, InstantiateParameters parameters, CancellationToken token)
        : this(count, parameters, token)
    {
        ArgumentNullException.ThrowIfNull(original);
        ObjectDisposedException.ThrowIf(original.IsDisposed, original);
        _positions = positions.ToArray();
        _rotations = rotations.ToArray();
        if (original is PrefabAsset prefab && typeof(T) == typeof(GameObject))
        {
            _isPrefab = true;
            _prefabId = prefab.AssetID;
            _snapshot = prefab.GameObjectData ?? throw new InvalidDataException("Prefab has no hierarchy.");
        }
        else
        {
            var root = original as GameObject ?? (original as MonoBehaviour)?.GameObject
                ?? throw new ArgumentException("Expected a GameObject, attached component or PrefabAsset.", nameof(original));
            if (original is MonoBehaviour component)
            {
                _componentIndex = root._components.IndexOf(component);
                if (_componentIndex < 0) throw new ArgumentException("Component was removed.", nameof(original));
            }
            if (_worldSpace) _worldScale = root.Transform.LossyScale;
            if (_worldSpace && positions.IsEmpty) _positions = [root.Transform.Position];
            if (_worldSpace && rotations.IsEmpty) _rotations = [root.Transform.Rotation];
            if (parameters.originalImmutable) _source = root;
            else if (!token.IsCancellationRequested) Snapshot(root);
        }
        Schedule();
    }

    internal AsyncInstantiateOperation(AssetRef<PrefabAsset> original, int count, InstantiateParameters parameters,
        CancellationToken token) : this(count, parameters, token)
    {
        _isPrefab = true;
        _prefabId = original.AssetID;
        if (original.ResWeak is { } prefab)
            _snapshot = prefab.GameObjectData ?? throw new InvalidDataException("Prefab has no hierarchy.");
        else
        {
            if (_prefabId == Guid.Empty) throw new ArgumentException("Missing prefab GUID.", nameof(original));
            _backend = AssetDatabase.Current ?? throw new InvalidOperationException("No asset backend.");
            if (!token.IsCancellationRequested) AssetLoader.Request(_prefabId);
        }
        Schedule();
    }

    private void Snapshot(GameObject root)
    {
        _links = new InstanceLinks(root);
        _snapshot = Serializer.Serialize(typeof(GameObject), root, new SerializationContext { ExternalReferences = _links });
    }

    // One identity map per copy. Never leave an identifier scope active across a yield.
    private IEnumerable<bool> Build()
    {
        for (int i = 0; i < _count; i++)
        {
            var context = new HierarchyReadContext { DeferUntilGraphComplete = true, ExternalReferences = _links };
            GameObject root;
            using (new GameObject.IdentifierScope(_isPrefab))
                root = Serializer.Deserialize<GameObject>(_snapshot!, context)
                    ?? throw new InvalidDataException("Invalid object hierarchy.");
            _roots.Add(root);
            yield return true;
            while (true)
            {
                using (new GameObject.IdentifierScope(_isPrefab))
                    if (!context.ReadNextChild()) break;
                yield return true;
            }
            context.DeferUntilGraphComplete = false;
            context.RunDeferredActions();
            if (_isPrefab)
            {
                var nodes = new Stack<GameObject>();
                nodes.Push(root);
                while (nodes.TryPop(out var node))
                {
                    if (PrefabAsset.StampPrefabNode(node, _prefabId))
                        foreach (var child in node.Children) nodes.Push(child);
                    yield return true;
                }
            }
            if (_worldScale.HasValue) root.Transform.LocalScale = _worldScale.Value;
            if (_positions.Length > 0) root.Transform.LocalPosition = _positions[i % _positions.Length];
            if (_rotations.Length > 0) root.Transform.LocalRotation = _rotations[i % _rotations.Length];
            _instances![i] = (T)(_componentIndex < 0 ? (EngineObject)root : root._components[_componentIndex]);
            Progress = .9f * ((i + 1f) / _count);
        }
    }

    private protected override bool Step()
    {
        if (_source != null)
        {
            ObjectDisposedException.ThrowIf(_source.IsDisposed, _source);
            Snapshot(_source);
            _source = null;
            return true;
        }
        if (!Prepared && _snapshot == null)
        {
            if (!Blocking && AssetLoader.IsPending(_prefabId)) return false;
            var asset = Blocking ? AssetLoader.LoadBlocking(_prefabId) : AssetDatabase.GetCached(_prefabId);
            _snapshot = (asset as PrefabAsset)?.GameObjectData
                ?? throw new InvalidDataException($"Cannot load prefab {_prefabId}.");
        }
        if (!Prepared)
        {
            _instances ??= new T[_count];
            _builder ??= Build().GetEnumerator();
            if (_builder.MoveNext()) return true;
            _builder.Dispose();
            _builder = null;
            _snapshot = null;
            _links = null;
            Prepared = true;
            Progress = .9f;
            return true;
        }

        GameObject root = _roots[_integrated];
        root.AttachInstance(_parent, _scene, _worldSpace);
        _integrated++;
        if (_integrated == _count)
        {
            base.Result = _instances;
            Progress = 1;
        }
        return true;
    }

    private protected override void Finish()
    {
        _builder?.Dispose();
        _builder = null;
        _snapshot = null;
        _links = null;
        _instances = null;
        _parent = _source = null;
        _scene = null;
        _backend = null;
        _positions = [];
        _rotations = [];
        if (IsCanceled || Error != null)
        {
            base.Result = null;
            foreach (var root in _roots)
            {
                if (root.IsDisposed) continue;
                if (root.Scene is { IsDisposed: false } owner) owner.Remove(root);
                root.Dispose();
            }
        }
        _roots.Clear();
        if (IsCanceled) _completion.TrySetCanceled();
        else if (Error != null) _completion.TrySetException(Error);
        else _completion.TrySetResult(Result!);
    }
}

// References within the subtree must point into each new copy. Keep external targets
// by reference, so a script referencing a camera does not clone that camera as well.
internal sealed class InstanceLinks(GameObject root) : IExternalReferenceResolver
{
    private readonly List<object> _external = [];

    public object? GetReferenceKey(object value)
    {
        GameObject? owner;
        switch (value)
        {
            case GameObject go: owner = go; break;
            case MonoBehaviour component: owner = component.GameObject; break;
            // GameObject sets this back-reference lazily on first access to Transform.
            case Transform { GameObject: { } go }: owner = go; break;
            case EngineObject: owner = null; break;
            default: return null;
        }
        if (owner != null && GameObject.IsChildOrSameTransform(owner, root)) return null;
        _external.Add(value);
        return _external.Count - 1;
    }

    public object? ResolveReference(object key, Type targetType)
    {
        var value = _external[(int)key];
        return value is EngineObject { IsDisposed: true } ? null : value;
    }
}
