using System;
using System.Threading;
using XEngine.Async;
using XEngine.Clay;

namespace XEngine.Editor.Inspector;

/// <summary>
/// Identity of one Inspector's source snapshot. The owner is responsible for canonicalizing the
/// absolute path and incrementing SourceVersion whenever its source-change observer invalidates it.
/// Project and Session are identity tokens, not mutable objects read by the worker.
/// </summary>
internal readonly record struct ModelSourceUnitProbeKey(
    object Project, Guid Guid, string AbsolutePath, object Session, long SourceVersion);

internal readonly record struct ModelSourceUnitProbeValue(float? MetersPerUnit, SourceUnitOrigin Origin)
{
    public double? FbxScaleCentimeters { get; init; }

    public bool IsValid => MetersPerUnit is float value && float.IsFinite(value) && value > 0f
        && Origin is SourceUnitOrigin.Declared or SourceUnitOrigin.Defaulted
            or SourceUnitOrigin.FormatDefined or SourceUnitOrigin.Assumed;
}

internal enum ModelSourceUnitProbeState { Empty, Loading, Ready, Failed, Disposed }

/// <summary>
/// One instance belongs to one Inspector, not the globally cached ModelAssetEditor. All public
/// operations are main-thread-only. The injected reader performs source I/O off-thread and must
/// either return a coherent snapshot or throw; source change/deletion events must call Invalidate.
/// No file access or blocking wait is performed by the coordinator's selection/draw path.
/// </summary>
internal sealed class ModelSourceUnitProbeCoordinator : IDisposable
{
    private readonly Func<ModelSourceUnitProbeKey, CancellationToken, ModelSourceUnitProbeValue> _reader;
    private readonly int _ownerThread;
    private readonly Func<ModelSourceUnitProbeKey, bool>? _canPublish;
    private Request? _active;
    private long _generation;
    private ModelSourceUnitProbeKey? _key;

    public ModelSourceUnitProbeCoordinator(
        Func<ModelSourceUnitProbeKey, CancellationToken, ModelSourceUnitProbeValue> reader,
        Func<ModelSourceUnitProbeKey, bool>? canPublish = null)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _canPublish = canPublish;
        _ownerThread = Environment.CurrentManagedThreadId;
    }

    public ModelSourceUnitProbeState State { get; private set; }
    public ModelSourceUnitProbeValue? Value { get; private set; }
    public bool Retryable { get; private set; }
    public ModelSourceUnitProbeKey? Key => _key;

    /// <summary>
    /// Start only when key changes; repeated calls for the same key perform no I/O or rescheduling.
    /// Call Invalidate before selecting the same key again after an observed change or deletion.
    /// </summary>
    public void Select(ModelSourceUnitProbeKey key)
    {
        CheckOwner();
        ObjectDisposedException.ThrowIf(State == ModelSourceUnitProbeState.Disposed, this);
        ArgumentNullException.ThrowIfNull(key.Project);
        ArgumentNullException.ThrowIfNull(key.Session);
        ArgumentException.ThrowIfNullOrWhiteSpace(key.AbsolutePath);
        if (key.Guid == Guid.Empty) throw new ArgumentException("Asset GUID must not be empty.", nameof(key));
        if (_key is { } prior && SameKey(prior, key)) return;
        CancelActive();
        _key = key;
        Value = null;
        Retryable = false;
        State = ModelSourceUnitProbeState.Loading;
        var request = new Request(++_generation);
        _active = request;
        ProbeAsync(request, key).Forget();
    }

    /// <summary>Cancel and clear current data immediately when the selected source becomes stale.</summary>
    public void Invalidate()
    {
        CheckOwner();
        if (State == ModelSourceUnitProbeState.Disposed) return;
        CancelActive();
        _key = null;
        Value = null;
        Retryable = false;
        State = ModelSourceUnitProbeState.Empty;
        ++_generation;
    }

    /// <summary>Invalidate only the selected asset, for use by an asset-change event subscriber.</summary>
    public void Invalidate(object project, Guid guid, string absolutePath)
    {
        CheckOwner();
        if (_key is { } key && ReferenceEquals(project, key.Project) && guid == key.Guid
            && string.Equals(absolutePath, key.AbsolutePath, StringComparison.Ordinal)) Invalidate();
    }

    public void Dispose()
    {
        CheckOwner();
        if (State == ModelSourceUnitProbeState.Disposed) return;
        Invalidate();
        State = ModelSourceUnitProbeState.Disposed;
    }

    private async XTaskVoid ProbeAsync(Request request, ModelSourceUnitProbeKey key)
    {
        ModelSourceUnitProbeValue? result = null;
        bool retryable = false;
        CancellationToken token = request.Token;
        try
        {
            await XTask.SwitchToThreadPool();
            if (!request.IsCancelled)
            {
                token.ThrowIfCancellationRequested();
                result = _reader(key, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (System.IO.IOException) { retryable = true; }
        catch (UnauthorizedAccessException) { retryable = true; }
        catch (Exception) { }
        finally
        {
            // Reader is no longer using the token source; releasing here does not depend on a
            // later editor frame and is synchronized against selection changes on the main thread.
            request.Release();
        }

        await XTask.SwitchToMainThread();
        if (!ReferenceEquals(request, _active) || request.Generation != _generation
            || request.IsCancelled || token.IsCancellationRequested || State != ModelSourceUnitProbeState.Loading
            || _key is not { } current || !SameKey(current, key)) return;
        _active = null;
        bool stillCurrent;
        try { stillCurrent = _canPublish?.Invoke(key) ?? true; }
        catch (Exception) { stillCurrent = false; }
        if (!stillCurrent)
        {
            _key = null;
            Value = null;
            State = ModelSourceUnitProbeState.Empty;
            return;
        }
        if (result is { IsValid: true } valid)
        {
            Value = valid;
            State = ModelSourceUnitProbeState.Ready;
        }
        else
        {
            Value = null;
            Retryable = retryable;
            State = ModelSourceUnitProbeState.Failed;
        }
    }

    private static bool SameKey(ModelSourceUnitProbeKey x, ModelSourceUnitProbeKey y)
        => ReferenceEquals(x.Project, y.Project) && x.Guid == y.Guid
            && string.Equals(x.AbsolutePath, y.AbsolutePath, StringComparison.Ordinal)
            && ReferenceEquals(x.Session, y.Session) && x.SourceVersion == y.SourceVersion;

    private void CancelActive()
    {
        Request? request = _active;
        _active = null;
        request?.Cancel();
    }

    private void CheckOwner()
    {
        if (_ownerThread != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("Model source-unit coordinator must be accessed by its owning thread.");
    }

    private sealed class Request
    {
        private readonly object _gate = new();
        private CancellationTokenSource? _source = new();
        private int _cancelled;
        private bool _cancelInProgress;
        private bool _workDone;
        public Request(long generation) { Generation = generation; Token = _source.Token; }
        public long Generation { get; }
        public CancellationToken Token { get; }
        public bool IsCancelled => Volatile.Read(ref _cancelled) != 0;
        public void Cancel()
        {
            if (Interlocked.Exchange(ref _cancelled, 1) == 0) CancelAsync().Forget();
        }
        private async XTaskVoid CancelAsync()
        {
            // Cancellation callbacks belong to the reader. Never execute them on the UI thread.
            await XTask.SwitchToThreadPool();
            CancellationTokenSource? source;
            lock (_gate)
            {
                source = _source;
                if (source == null) return;
                _cancelInProgress = true;
            }
            try { source.Cancel(); }
            catch (Exception) { /* Stale result is already invalidated regardless of callbacks. */ }
            finally
            {
                lock (_gate)
                {
                    _cancelInProgress = false;
                    if (_workDone) ReleaseSource();
                }
            }
        }
        public void Release()
        {
            lock (_gate)
            {
                _workDone = true;
                if (!_cancelInProgress) ReleaseSource();
            }
        }
        private void ReleaseSource() { _source?.Dispose(); _source = null; }
    }
}
