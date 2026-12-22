using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace XEngine.Editor;

public partial class AssetWatcher
{
    private readonly List<SourceObservation> _observations = new();
    private readonly object _lifecycleLock = new();
    private FileSystemWatcher? _rootWatcher;
    private SourcePathAuthority.RootBinding? _rootBinding;
    private SourcePathAuthority.RootBinding? _mainRootBinding;
    private bool _auxFaulted;
    private long _auxEpoch;
    private Func<string,FileSystemWatcher>? _rootWatcherFactoryForTest = null;
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private string? _rootPath;
    private long _watchEpoch;
    private bool _faulted;
    private bool _disposed;
    private long _nextRecoveryTicks;
    private string? _watchError;

    // No disk access. Caller owns and must dispose this observer on selection/project close.
    internal SourceObservation ObserveSource(string absolutePath)
    {
        string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(absolutePath));
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var observer = new SourceObservation(this, path);
            _observations.Add(observer);
            observer.SetHealthy(_watcher != null && !_faulted && !_auxFaulted && _rootBinding is { } root && IsWithinRoot(path, root.LogicalRoot));
            return observer;
        }
    }

    private static bool IsWithinRoot(string path, string root)
        => path.Length > root.Length && path.StartsWith(root, PathComparison)
            && (root.EndsWith(Path.DirectorySeparatorChar) || path[root.Length] == Path.DirectorySeparatorChar
                || path[root.Length] == Path.AltDirectorySeparatorChar);

    // A directory event also affects every observed descendant, including an old rename path.
    private static bool Affects(string observed, string changed)
    {
        string path = Path.TrimEndingDirectorySeparator(changed);
        return string.Equals(observed, path, PathComparison) || IsWithinRoot(observed, path);
    }

    private void QueueError(long epoch, string? error)
    {
        lock (_lock)
        {
            if (_disposed || epoch != _watchEpoch) return;
            _faulted = true;
            _rootBinding = null;
            _watchError = error ?? "Asset watcher error.";
            foreach (var observer in _observations) observer.SetHealthy(false);
        }
    }

    private void QueueRootEvent(long epoch, long auxiliaryEpoch, string path)
    {
        lock (_lock)
        {
            if (_disposed || epoch != _watchEpoch || auxiliaryEpoch != _auxEpoch || _rootPath == null
                || !string.Equals(path, _rootPath, PathComparison)) return;
            MarkAuxiliaryFault("Asset root was renamed, deleted or replaced.");
        }
    }

    private void QueueAuxiliaryError(long epoch, long auxiliaryEpoch, string? error)
    {
        lock (_lock)
        {
            if (_disposed || epoch != _watchEpoch || auxiliaryEpoch != _auxEpoch) return;
            MarkAuxiliaryFault(error ?? "Asset-root observer error.");
        }
    }

    // Called with _lock. Never invokes user code or touches the filesystem.
    private void MarkAuxiliaryFault(string error)
    {
        _auxFaulted = true; _rootBinding = null; _watchError = error;
        foreach (var observer in _observations) observer.SetHealthy(false);
    }

    // Caller holds _lifecycleLock. Replacing/disposing this auxiliary watcher never stops the main one.
    private void StopRootMonitor()
    {
        FileSystemWatcher? previous;
        lock (_lock) { previous = _rootWatcher; _rootWatcher = null; ++_auxEpoch; _rootBinding = null; }
        if (previous != null) { previous.EnableRaisingEvents = false; previous.Dispose(); }
    }

    private void StartRootMonitor(string root, long epoch)
    {
        try { StopRootMonitor(); }
        catch (Exception ex) { lock (_lock) { if (!_disposed && epoch == _watchEpoch) MarkAuxiliaryFault("Could not release root observer: " + ex.Message); } return; }
        SourcePathAuthority.RootBinding? binding;
        lock (_lock) binding = _mainRootBinding;
        // Unsupported identity is fail-closed only for observations. The normal watcher stays live.
        if (binding == null) return;
        FileSystemWatcher? auxiliary = null;
        try
        {
            string? parent = Path.GetDirectoryName(root);
            if (string.IsNullOrEmpty(parent)) throw new IOException("Cannot observe the asset root's parent.");
            auxiliary = _rootWatcherFactoryForTest?.Invoke(parent) ?? new FileSystemWatcher(parent);
            auxiliary.IncludeSubdirectories = false;
            auxiliary.NotifyFilter = NotifyFilters.DirectoryName | NotifyFilters.FileName;
            long aux;
            lock (_lock) { if (_disposed || epoch != _watchEpoch) { auxiliary.Dispose(); return; } _rootWatcher = auxiliary; aux = ++_auxEpoch; _auxFaulted = false; }
            auxiliary.Created += (_, e) => QueueRootEvent(epoch,aux,e.FullPath);
            auxiliary.Deleted += (_, e) => QueueRootEvent(epoch,aux,e.FullPath);
            auxiliary.Renamed += (_, e) => { QueueRootEvent(epoch,aux,e.FullPath); QueueRootEvent(epoch,aux,e.OldFullPath); };
            auxiliary.Error += (_, e) => QueueAuxiliaryError(epoch,aux,e.GetException()?.Message);
            auxiliary.EnableRaisingEvents = true;
            bool current = SourcePathAuthority.TryBindRoot(root,out var checkedRoot);
            lock (_lock)
            {
                if (_disposed || epoch != _watchEpoch || aux != _auxEpoch || _faulted || _auxFaulted) return;
                if (!current || checkedRoot != binding.Value)
                {
                    // Main watcher may now be attached to an old directory. Keep it alive until
                    // the backend can rebind, but never claim the selected source is covered.
                    _faulted = true; _rootBinding = null; _watchError = "Asset root changed while binding its parent monitor.";
                    foreach (var observer in _observations) observer.SetHealthy(false);
                    return;
                }
                _rootBinding = binding;
                foreach (var observer in _observations) observer.SetHealthy(IsWithinRoot(observer.Path,root));
            }
        }
        catch(Exception ex)
        {
            string message = "Asset-root observer unavailable: " + ex.Message;
            try { StopRootMonitor(); }
            catch (Exception cleanup) { message += " Cleanup failed: " + cleanup.Message; }
            lock (_lock) { if (!_disposed && epoch == _watchEpoch) MarkAuxiliaryFault(message); }
        }
    }

    private void MarkStartFailed() { lock (_lock) { if (!_disposed) _faulted = true; } }

    /// <summary>Call only from the backend update, never from Inspector drawing. Throttled recovery;
    /// returns an error for logging on the calling thread. False means healthy or not yet retrying.</summary>
    internal bool RecoverFaulted(out string? error)
    {
        lock (_lifecycleLock)
        {
            string? root; bool primaryFault; long epoch; SourcePathAuthority.RootBinding? binding;
            lock (_lock)
            {
                error = null;
                if (_disposed || (!_faulted && !_auxFaulted) || _rootPath == null || Stopwatch.GetTimestamp() < _nextRecoveryTicks) return false;
                _nextRecoveryTicks = Stopwatch.GetTimestamp() + Stopwatch.Frequency;
                root = _rootPath; primaryFault = _faulted; epoch = _watchEpoch; binding = _mainRootBinding;
                error = _watchError ?? "Asset watcher could not start."; _watchError = null;
            }
            try
            {
                if (primaryFault) StartCore(root);
                else if (binding != null && SourcePathAuthority.TryBindRoot(root,out var current))
                {
                    if (current != binding.Value) StartCore(root); // Root replacement requires main rebind.
                    else StartRootMonitor(root,epoch); // Auxiliary failure alone never stops main watcher.
                }
            }
            catch (Exception ex) { error += " Recovery failed: " + ex.Message; }
            return true;
        }
    }

    private bool TryGetBinding(SourceObservation observer, long version, out SourcePathAuthority.RootBinding binding)
    {
        lock (_lock)
        {
            if (_disposed || _faulted || _auxFaulted || !observer.IsCurrent(version) || _rootBinding is not { } root)
            { binding = default; return false; }
            binding = root; return true;
        }
    }

    private void RemoveObservation(SourceObservation observer)
    {
        lock (_lock) { _observations.Remove(observer); observer.Retire(); }
    }

    internal sealed class SourceObservation : IDisposable
    {
        private readonly AssetWatcher _owner;
        private long _version;
        private int _healthy;
        private int _retired;
        internal SourceObservation(AssetWatcher owner, string path) { _owner = owner; Path = path; }
        internal string Path { get; }
        public long Version => Interlocked.Read(ref _version);
        public bool Healthy => Volatile.Read(ref _healthy) != 0 && Volatile.Read(ref _retired) == 0;
        public bool IsCurrent(long version) => Healthy && Version == version && Healthy && Version == version;
        internal bool TryGetBinding(long version, out SourcePathAuthority.RootBinding binding) => _owner.TryGetBinding(this,version,out binding);
        internal void Signal() => Interlocked.Increment(ref _version);
        internal void SetHealthy(bool healthy) { Volatile.Write(ref _healthy, 0); Signal(); if (healthy && Volatile.Read(ref _retired) == 0) Volatile.Write(ref _healthy, 1); }
        internal void Retire() { Volatile.Write(ref _retired, 1); SetHealthy(false); }
        public void Dispose() => _owner.RemoveObservation(this);
    }
}
