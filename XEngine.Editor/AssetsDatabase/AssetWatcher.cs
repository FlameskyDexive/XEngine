using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace XEngine.Editor;

public enum FileEventType { Created, Modified, Deleted, Renamed }

public struct FileEvent
{
    public FileEventType Type;
    public string Path;
    public string? OldPath; // For renames
}

/// <summary>
/// Watches the Assets/ directory for file changes using FileSystemWatcher.
/// Debounces and coalesces events for processing on the main thread.
/// </summary>
public partial class AssetWatcher : IDisposable
{
    private FileSystemWatcher? _watcher;
    private readonly object _lock = new();
    private readonly List<FileEvent> _pendingEvents = new();
    private DateTime _lastEventTime = DateTime.MinValue;
    private const double DebounceMs = 300;

    public void Start(string assetsPath) { lock (_lifecycleLock) StartCore(assetsPath); }

    private void StartCore(string assetsPath)
    {
        lock (_lock) { if (_disposed) return; }
        string root = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(assetsPath));
        // Preserve the original watcher when a requested new root does not exist.
        if (!Directory.Exists(root))
        {
            lock (_lock) { if (_watcher == null) { _rootPath = root; _faulted = true; } }
            return;
        }
        // StopCore retires the old watcher generation before disposing native resources.
        // If native disposal fails, keep recovery armed so a later editor tick can retry
        // instead of leaving the project without a watcher indefinitely.
        try { StopCore(); }
        catch { MarkStartFailed(); throw; }
        lock (_lock) { if (_disposed) return; _rootPath = root; }
        bool hadBinding = SourcePathAuthority.TryBindRoot(root, out var beforeBinding);
        FileSystemWatcher? watcher = null;
        try
        {
            watcher = new FileSystemWatcher(root)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite
                             | NotifyFilters.CreationTime | NotifyFilters.Size,
                InternalBufferSize = 64 * 1024,
            };
            long epoch;
            lock (_lock) { if (_disposed) { watcher.Dispose(); return; } _watcher = watcher; epoch = ++_watchEpoch; }
            watcher.Created += (_, e) => QueueObservedEvent(epoch, FileEventType.Created, e.FullPath);
            watcher.Changed += (_, e) => QueueObservedEvent(epoch, FileEventType.Modified, e.FullPath);
            watcher.Deleted += (_, e) => QueueObservedEvent(epoch, FileEventType.Deleted, e.FullPath);
            watcher.Renamed += (_, e) => QueueObservedEvent(epoch, FileEventType.Renamed, e.FullPath, e.OldFullPath);
            watcher.Error += (_, e) => QueueError(epoch, e.GetException()?.Message);
            watcher.EnableRaisingEvents = true;
            bool hasBinding = SourcePathAuthority.TryBindRoot(root, out var afterBinding);
            lock (_lock)
            {
                if (_watchEpoch != epoch || _disposed || _faulted) return;
                if (hadBinding && hasBinding && beforeBinding != afterBinding)
                {
                    _faulted = true; _watchError = "Asset root changed during watcher startup.";
                    return;
                }
                _mainRootBinding = hadBinding && hasBinding ? afterBinding : null;
            }
            // Failure of this auxiliary monitor must not stop the pre-existing Assets watcher.
            StartRootMonitor(root,epoch);
        }
        catch
        {
            StopCore();
            MarkStartFailed();
            throw;
        }
    }

    public void Stop() { lock (_lifecycleLock) StopCore(); }

    private void StopCore()
    {
        FileSystemWatcher? watcher, rootWatcher;
        lock (_lock)
        {
            watcher = _watcher;
            rootWatcher = _rootWatcher;
            _watcher = null;
            _rootWatcher = null;
            _rootBinding = null;
            _mainRootBinding = null;
            _faulted = false;
            _auxFaulted = false;
            ++_auxEpoch;
            ++_watchEpoch;
            foreach (var observer in _observations) observer.SetHealthy(false);
        }
        try
        {
            if (watcher != null) { try { watcher.EnableRaisingEvents = false; } finally { watcher.Dispose(); } }
        }
        finally
        {
            if (rootWatcher != null) { try { rootWatcher.EnableRaisingEvents = false; } finally { rootWatcher.Dispose(); } }
        }
    }

    internal void QueueEvent(FileEventType type, string path, string? oldPath = null)
        => QueueObservedEvent(System.Threading.Interlocked.Read(ref _watchEpoch), type, path, oldPath);

    private void QueueObservedEvent(long epoch, FileEventType type, string path, string? oldPath = null)
    {
        lock (_lock)
        {
            if (_disposed || epoch != _watchEpoch) return;
            _pendingEvents.Add(new FileEvent { Type = type, Path = path, OldPath = oldPath });
            _lastEventTime = DateTime.UtcNow;
            foreach (var observer in _observations)
                if (Affects(observer.Path, path) || (oldPath != null && Affects(observer.Path, oldPath))) observer.Signal();
        }
    }

    /// <summary>
    /// Called on the main thread each frame. Returns debounced, coalesced events.
    /// </summary>
    private static readonly List<FileEvent> s_emptyEvents = [];

    public List<FileEvent> DrainEvents()
    {
        lock (_lock)
        {
            // The empty path runs every editor tick; callers only read the returned list.
            if (_pendingEvents.Count == 0) return s_emptyEvents;

            // Wait for debounce period
            if ((DateTime.UtcNow - _lastEventTime).TotalMilliseconds < DebounceMs)
                return s_emptyEvents;

            // Coalesce: for each path, determine the net effect.
            // Renames are special they track OldPath.
            // For everything else, we just care about the final state:
            //   - If a Delete was the last event, it's deleted.
            //   - If Created or Modified was last, it needs import/reimport.
            //   - Created+Deleted cancels out.
            var coalesced = new Dictionary<string, FileEvent>(StringComparer.OrdinalIgnoreCase);

            foreach (var queued in _pendingEvents)
            {
                var evt = queued;
                // Renames always win they're the most specific
                if (evt.Type == FileEventType.Renamed)
                {
                    // Remove any pending event on the old path
                    if (evt.OldPath != null)
                    {
                        // A -> B -> C within one debounce must retain the indexed origin A.
                        if (coalesced.TryGetValue(evt.OldPath, out var prior)
                            && prior.Type == FileEventType.Renamed && prior.OldPath != null)
                            evt.OldPath = prior.OldPath;
                        coalesced.Remove(queued.OldPath!);
                    }
                    coalesced[evt.Path] = evt;
                    continue;
                }

                if (coalesced.TryGetValue(evt.Path, out var existing))
                {
                    // Created + Deleted = cancel out entirely
                    if (existing.Type == FileEventType.Created && evt.Type == FileEventType.Deleted)
                    {
                        coalesced.Remove(evt.Path);
                        continue;
                    }

                    // Any event followed by Delete = Delete
                    if (evt.Type == FileEventType.Deleted)
                    {
                        coalesced[evt.Path] = evt;
                        continue;
                    }

                    // Created + Modified = still Created (creation includes the content)
                    if (existing.Type == FileEventType.Created && evt.Type == FileEventType.Modified)
                        continue;

                    // Multiple Modified = single Modified
                    if (existing.Type == FileEventType.Modified && evt.Type == FileEventType.Modified)
                        continue;

                    // Rename + Modified = keep the Rename (it already implies the file's presence and
                    // content). Letting the Modify win would drop OldPath and mint a duplicate GUID.
                    if (existing.Type == FileEventType.Renamed && evt.Type == FileEventType.Modified)
                        continue;

                    // Everything else: latest wins
                    coalesced[evt.Path] = evt;
                }
                else
                {
                    coalesced[evt.Path] = evt;
                }
            }

            _pendingEvents.Clear();
            return coalesced.Values.ToList();
        }
    }

    /// <summary>Clears any queued OS file notifications (used after a bulk package import finishes
    /// its own explicit scan/import so duplicate watcher echoes do not replay).</summary>
    public void DiscardPendingEvents()
    {
        lock (_lock)
        {
            _pendingEvents.Clear();
        }
    }

    public void Dispose()
    {
        lock (_lifecycleLock)
        {
            lock (_lock) { if (_disposed) return; _disposed = true; }
            StopCore();
            lock (_lock) { foreach (var observer in _observations) observer.Retire(); _observations.Clear(); }
        }
    }
}
