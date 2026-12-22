using System;

namespace XEngine.Editor.Inspector;

/// <summary>
/// Per-Inspector selection lifetime. All methods run on the owning thread. The existing project
/// watcher is observed; no watcher, file handle or user callback is created by this class.
/// </summary>
internal sealed class ModelSourceUnitWatchSession : IDisposable
{
    private readonly object _project;
    private readonly object _session;
    private readonly Guid _guid;
    private readonly string _path;
    private readonly AssetWatcher.SourceObservation _observation;
    private readonly ModelSourceUnitStableReader _reader;
    private readonly int _thread;
    private bool _disposed;
    private readonly Func<long> _clock;
    private long _lastVersion;
    private long _retryAt;
    private int _retryAttempts;
    private const int MaxBackoffIndex = 5;
    public ModelSourceUnitProbeCoordinator Coordinator { get; }
    // Guard the final UI read as well as queued completion: a watcher callback can arrive
    // after Update but before the row consumes its value.
    public ModelSourceUnitProbeValue? Value
    {
        get
        {
            CheckOwner();
            return !_disposed && Coordinator.Key is { } key && _reader.CanPublish(key) ? Coordinator.Value : null;
        }
    }

    public ModelSourceUnitWatchSession(AssetWatcher watcher, object project, Guid guid, string canonicalPath, object session, string projectTempPath, Func<long>? clock = null)
    {
        ArgumentNullException.ThrowIfNull(watcher); ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(session); ArgumentException.ThrowIfNullOrWhiteSpace(canonicalPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectTempPath);
        if (guid == Guid.Empty) throw new ArgumentException("Asset GUID must not be empty.", nameof(guid));
        _thread = Environment.CurrentManagedThreadId;
        _clock = clock ?? System.Diagnostics.Stopwatch.GetTimestamp;
        (_project,_guid,_path,_session)=(project,guid,canonicalPath,session);
        _observation = watcher.ObserveSource(canonicalPath);
        _reader = new ModelSourceUnitStableReader(_observation, projectTempPath);
        _lastVersion = _observation.Version;
        Coordinator = new ModelSourceUnitProbeCoordinator(_reader.Read, _reader.CanPublish);
    }

    public bool Matches(object project, Guid guid, string canonicalPath, object session)
        => ReferenceEquals(_project,project) && _guid==guid && string.Equals(_path,canonicalPath,StringComparison.Ordinal)
            && ReferenceEquals(_session,session);

    /// <summary>Call before reading Value, including after project-watcher recovery; never does file I/O.</summary>
    public void Update()
    {
        CheckOwner(); ObjectDisposedException.ThrowIf(_disposed,this);
        long version = _observation.Version;
        if (version != _lastVersion)
        {
            _lastVersion = version; _retryAt = 0; _retryAttempts = 0;
        }
        if (Coordinator.Key is { } existing && !_reader.CanPublish(existing)) Coordinator.Invalidate();
        if (!_observation.Healthy) return;
        if (Coordinator.State == ModelSourceUnitProbeState.Ready) { _retryAt = 0; _retryAttempts = 0; return; }
        if (Coordinator.State == ModelSourceUnitProbeState.Failed)
        {
            if (!Coordinator.Retryable) return;
            long now = _clock();
            long delaySeconds = _retryAttempts >= MaxBackoffIndex ? 30 : 1L << _retryAttempts;
            if (_retryAt == 0) { _retryAt = checked(now + delaySeconds * System.Diagnostics.Stopwatch.Frequency); return; }
            if (now < _retryAt) return;
            _retryAt = 0; if (_retryAttempts < MaxBackoffIndex) ++_retryAttempts; Coordinator.Invalidate();
        }
        if (Coordinator.State == ModelSourceUnitProbeState.Empty)
            Coordinator.Select(new ModelSourceUnitProbeKey(_project,_guid,_path,_session,_observation.Version));
    }

    /// <summary>Explicitly retry a permanent failure or advance a delayed automatic retry.</summary>
    public void Retry()
    {
        CheckOwner(); ObjectDisposedException.ThrowIf(_disposed,this);
        _retryAt = 0; _retryAttempts = 0; Coordinator.Invalidate(); Update();
    }

    public void Dispose()
    {
        CheckOwner(); if(_disposed) return; _disposed=true;
        Coordinator.Dispose(); _observation.Dispose();
    }

    private void CheckOwner()
    {
        if (_thread != Environment.CurrentManagedThreadId) throw new InvalidOperationException("Unit session belongs to its creating thread.");
    }
}
