// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using XEngine.Editor.Build.Profiles;
using XEngine.Editor.Importers;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Build;
using XEngine.Editor.Projects.Settings;
using XEngine.Runtime;

namespace XEngine.Editor.Build.PlatformCache;

public enum PlatformCacheState : byte
{
    Idle = 0,
    Queued = 1,
    Running = 2,
    Cached = 3,
    Partial = 4,
    Stale = 5,
    MissingTool = 6,
    Error = 7,
}

public sealed record PlatformCacheTargetStatus(
    string TargetKey,
    Guid? ProfileGuid,
    string DisplayName,
    string PipelineId,
    BuildTarget TargetPlatform,
    PlatformCacheState State,
    int CachedAssets,
    int TotalAssets,
    int StaleAssets,
    long DiskBytes,
    DateTime? LastUpdatedUtc,
    string Message)
{
    public float Progress => TotalAssets <= 0 ? (State == PlatformCacheState.Cached ? 1f : 0f)
        : Math.Clamp((float)CachedAssets / TotalAssets, 0f, 1f);
}

/// <summary>
/// Manages background multi-platform pre-import caching, incremental invalidation after asset
/// imports, status snapshots for the Build panel, and pre-build flushing so direct switch-free
/// packaging never races with background encoders.
/// </summary>
public sealed class PlatformCacheManager : IDisposable
{
    private static PlatformCacheManager? s_current;

    public static PlatformCacheManager? Current
    {
        get => s_current;
        set => s_current = value;
    }

    private readonly Project _project;
    private readonly PlatformArtifactStore _store;
    private readonly IPlatformArtifactEncoder[] _encoders;
    private readonly object _statusLock = new();
    private readonly Dictionary<string, PlatformCacheTargetStatus> _statuses = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Task> _activeTargetTasks = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Guid, byte> _pendingChangedAssets = new();
    private readonly object _ctsLock = new();
    private CancellationTokenSource? _activeCts;
    private Timer? _debounceTimer;
    private bool _disposed;

    public PlatformCacheManager(Project project, PlatformArtifactStore? store = null)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _store = store ?? PlatformArtifactStore.ForProject(project);
        _encoders =
        [
            new TextureVariantEncoder(),
            new MeshVariantEncoder(),
        ];
    }

    public Project Project => _project;
    public PlatformArtifactStore Store => _store;

    public bool IsRunning
    {
        get
        {
            foreach (Task task in _activeTargetTasks.Values)
            {
                if (!task.IsCompleted) return true;
            }
            return false;
        }
    }

    public float OverallProgress
    {
        get
        {
            lock (_statusLock)
            {
                if (_statuses.Count == 0) return 0f;
                int total = 0;
                int done = 0;
                foreach (PlatformCacheTargetStatus status in _statuses.Values)
                {
                    if (status.State is PlatformCacheState.Queued or PlatformCacheState.Running)
                    {
                        total += Math.Max(1, status.TotalAssets);
                        done += status.CachedAssets;
                    }
                }
                return total > 0 ? Math.Clamp((float)done / total, 0f, 1f) : 0f;
            }
        }
    }

    public static PlatformCacheManager EnsureForCurrentProject()
    {
        Project? project = Project.Current;
        if (project == null)
            throw new InvalidOperationException("No project is currently open.");

        if (s_current != null && string.Equals(s_current._project.RootPath, project.RootPath, StringComparison.OrdinalIgnoreCase))
            return s_current;

        s_current?.Dispose();
        s_current = new PlatformCacheManager(project);
        return s_current;
    }

    /// <summary>
    /// Fast, allocation-light snapshot for UI rendering. Never performs disk IO.
    /// </summary>
    public PlatformCacheTargetStatus GetStatus(string targetKey)
    {
        lock (_statusLock)
        {
            if (_statuses.TryGetValue(targetKey, out PlatformCacheTargetStatus? status))
                return status;
        }

        int indexed = _store.GetIndexedAssetCount(targetKey);
        return new PlatformCacheTargetStatus(
            targetKey,
            ProfileGuid: null,
            DisplayName: targetKey,
            PipelineId: string.Empty,
            TargetPlatform: BuildTarget.Windows,
            State: indexed > 0 ? PlatformCacheState.Cached : PlatformCacheState.Idle,
            CachedAssets: indexed,
            TotalAssets: indexed,
            StaleAssets: 0,
            DiskBytes: _store.GetTargetBlobBytes(targetKey),
            LastUpdatedUtc: null,
            Message: string.Empty);
    }

    public List<PlatformCacheTargetStatus> GetAllStatuses()
    {
        lock (_statusLock)
        {
            return new List<PlatformCacheTargetStatus>(_statuses.Values);
        }
    }

    /// <summary>Called by <c>EditorAssetBackend</c> after an asset finishes importing.</summary>
    public void NotifyAssetChanged(Guid assetGuid)
    {
        if (_disposed || assetGuid == Guid.Empty) return;

        // Mark cached target statuses stale immediately for responsive UI feedback.
        lock (_statusLock)
        {
            var keys = new List<string>(_statuses.Keys);
            for (int i = 0; i < keys.Count; i++)
            {
                string key = keys[i];
                PlatformCacheTargetStatus s = _statuses[key];
                if (s.State == PlatformCacheState.Cached)
                {
                    _statuses[key] = s with
                    {
                        State = PlatformCacheState.Stale,
                        StaleAssets = s.StaleAssets + 1,
                        Message = "Pending refresh",
                    };
                }
            }
        }

        BuildSettings? settings = TryGetBuildSettings();
        if (settings?.PlatformCache.AutoUpdateOnImport != true)
            return;

        _pendingChangedAssets[assetGuid] = 1;
        ScheduleDebouncedRefresh();
    }

    /// <summary>Called by <c>EditorAssetBackend</c> when an asset is deleted.</summary>
    public void NotifyAssetRemoved(Guid assetGuid)
    {
        if (_disposed || assetGuid == Guid.Empty) return;
        _pendingChangedAssets.TryRemove(assetGuid, out _);
        _store.RemoveAssetFromAllTargets(assetGuid);
    }

    /// <summary>Resolve all currently checked cache target specifications from settings.</summary>
    public static List<PlatformCacheTargetSpec> ResolveEnabledTargets(BuildSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var specs = new List<PlatformCacheTargetSpec>();
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);

        PlatformCacheSettings cacheSettings = settings.PlatformCache;
        for (int i = 0; i < cacheSettings.CachedProfileGuids.Count; i++)
        {
            Guid guid = cacheSettings.CachedProfileGuids[i];
            BuildProfileHandle? handle = BuildProfileRegistry.Load(guid);
            if (handle == null) continue;
            PlatformCacheTargetSpec spec = PlatformCacheTargetSpec.FromProfile(handle.Value, settings);
            if (seenKeys.Add(spec.TargetKey))
                specs.Add(spec);
        }

        for (int i = 0; i < cacheSettings.CachedTargets.Count; i++)
        {
            BuildTarget target = cacheSettings.CachedTargets[i];
            PlatformCacheTargetSpec spec = PlatformCacheTargetSpec.FromTarget(target, settings);
            if (seenKeys.Add(spec.TargetKey))
                specs.Add(spec);
        }

        return specs;
    }

    /// <summary>Starts background pre-caching for every checked profile/target in <paramref name="settings"/>.</summary>
    public Task PrecacheEnabledAsync(BuildSettings settings, IReadOnlyCollection<Guid>? subsetAssetGuids = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        List<PlatformCacheTargetSpec> targets = ResolveEnabledTargets(settings);
        return PrecacheTargetsAsync(targets, settings.PlatformCache, subsetAssetGuids);
    }

    /// <summary>Starts background pre-caching for explicit target specifications.</summary>
    public Task PrecacheTargetsAsync(
        IReadOnlyList<PlatformCacheTargetSpec> targets,
        PlatformCacheSettings? cacheSettings = null,
        IReadOnlyCollection<Guid>? subsetAssetGuids = null)
    {
        if (_disposed || targets.Count == 0)
            return Task.CompletedTask;

        CancellationTokenSource cts;
        lock (_ctsLock)
        {
            _activeCts?.Cancel();
            _activeCts?.Dispose();
            _activeCts = new CancellationTokenSource();
            cts = _activeCts;
        }

        CancellationToken token = cts.Token;
        int maxParallel = ResolveMaxParallelism(cacheSettings?.MaxParallelism ?? 0);
        bool precacheShaders = cacheSettings?.PrecacheShaders ?? true;

        var tasks = new List<Task>(targets.Count);
        for (int i = 0; i < targets.Count; i++)
        {
            PlatformCacheTargetSpec spec = targets[i];
            SetStatus(new PlatformCacheTargetStatus(
                spec.TargetKey,
                spec.ProfileGuid,
                spec.DisplayName,
                spec.PipelineId,
                spec.TargetPlatform,
                PlatformCacheState.Queued,
                0,
                0,
                0,
                _store.GetTargetBlobBytes(spec.TargetKey),
                null,
                "Queued"));

            Task targetTask = Task.Run(
                () => RunTargetPrecache(spec, maxParallel, precacheShaders, subsetAssetGuids, token),
                token);
            _activeTargetTasks[spec.TargetKey] = targetTask;
            tasks.Add(targetTask);
        }

        return Task.WhenAll(tasks);
    }

    /// <summary>Cancels any currently running background pre-cache batch.</summary>
    public void CancelAll()
    {
        lock (_ctsLock)
        {
            _activeCts?.Cancel();
        }
    }

    /// <summary>
    /// Awaits completion of any in-flight pre-cache task for <paramref name="targetKey"/> so a
    /// build never races with background writes.
    /// </summary>
    public async Task FlushTargetAsync(string targetKey, CancellationToken cancellationToken = default)
    {
        if (_activeTargetTasks.TryGetValue(targetKey, out Task? task) && !task.IsCompleted)
        {
            try { await task.WaitAsync(cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
        }
        cancellationToken.ThrowIfCancellationRequested();
        _store.FlushIndex(targetKey);
    }

    public PlatformCacheGcReport CleanUnused(BuildSettings settings)
    {
        List<PlatformCacheTargetSpec> enabled = ResolveEnabledTargets(settings);
        var activeKeys = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < enabled.Count; i++)
            activeKeys.Add(enabled[i].TargetKey);

        // World pages are shared by several targets and may still be streaming
        // from their immutable blob while an editor preview is active.
        activeKeys.Add(WorldPageArtifacts.Desktop);
        activeKeys.Add(WorldPageArtifacts.Handheld);
        PlatformCacheGcReport report = _store.CollectGarbage(activeKeys);
        lock (_statusLock)
        {
            var toRemove = new List<string>();
            foreach (string key in _statuses.Keys)
            {
                if (!activeKeys.Contains(key))
                    toRemove.Add(key);
            }
            for (int i = 0; i < toRemove.Count; i++)
                _statuses.Remove(toRemove[i]);
        }
        return report;
    }

    private void RunTargetPrecache(
        PlatformCacheTargetSpec spec,
        int maxParallel,
        bool precacheShaders,
        IReadOnlyCollection<Guid>? subsetAssetGuids,
        CancellationToken cancellationToken)
    {
        try
        {
            EditorAssetBackend? db = EditorAssetBackend.Instance;
            if (db == null)
            {
                SetStatus(new PlatformCacheTargetStatus(
                    spec.TargetKey, spec.ProfileGuid, spec.DisplayName, spec.PipelineId, spec.TargetPlatform,
                    PlatformCacheState.Idle, 0, 0, 0, 0, DateTime.UtcNow, "Asset database unavailable"));
                return;
            }

            List<AssetEntry> workItems = CollectWorkItems(db, subsetAssetGuids);
            int total = workItems.Count;
            int done = 0;
            int missingTools = 0;
            int failures = 0;
            string? lastDiagnostic = null;

            SetStatus(new PlatformCacheTargetStatus(
                spec.TargetKey, spec.ProfileGuid, spec.DisplayName, spec.PipelineId, spec.TargetPlatform,
                PlatformCacheState.Running, 0, total, 0, _store.GetTargetBlobBytes(spec.TargetKey),
                null, $"Caching 0/{total}"));

            var parallelOptions = new ParallelOptions
            {
                MaxDegreeOfParallelism = maxParallel,
                CancellationToken = cancellationToken,
            };

            Parallel.ForEach(workItems, parallelOptions, entry =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                IPlatformArtifactEncoder? encoder = FindEncoder(entry);
                if (encoder != null)
                {
                    string cachePath = Path.Combine(_project.CachePath, $"{entry.Guid}.asset");
                    if (File.Exists(cachePath))
                    {
                        try
                        {
                            string sourceSha = PlatformVariantKey.ComputeFileSha256(cachePath);
                            string encoderId = encoder.GetEncoderIdentity(spec);
                            PlatformVariantKey key = PlatformVariantKey.Create(
                                entry.Guid,
                                encoder.AssetKind,
                                sourceSha,
                                entry.MetaFingerprint ?? string.Empty,
                                spec.TargetPlatform,
                                spec.EffectiveSettingsHash,
                                encoderId);

                            if (!_store.HasValidEntry(spec.TargetKey, entry.Guid, key))
                            {
                                byte[] sourceBytes = File.ReadAllBytes(cachePath);
                                var ctx = new PlatformEncodeContext(_project, entry, cachePath, sourceBytes, spec);
                                PlatformEncodeResult result = encoder.Encode(in ctx);
                                switch (result.Outcome)
                                {
                                    case PlatformEncodeOutcome.PassThroughBase:
                                        _store.PutPassThrough(spec.TargetKey, entry.Guid, encoder.AssetKind, key);
                                        break;
                                    case PlatformEncodeOutcome.EncodedBlob when result.Payload != null:
                                        _store.PutBlob(spec.TargetKey, entry.Guid, encoder.AssetKind, key, result.Payload);
                                        break;
                                    case PlatformEncodeOutcome.MissingTool:
                                        Interlocked.Increment(ref missingTools);
                                        lastDiagnostic = result.Diagnostic;
                                        break;
                                    case PlatformEncodeOutcome.Failed:
                                        Interlocked.Increment(ref failures);
                                        lastDiagnostic = result.Diagnostic;
                                        break;
                                }
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            Interlocked.Increment(ref failures);
                            lastDiagnostic = ex.Message;
                        }
                    }
                }

                int current = Interlocked.Increment(ref done);
                if (current == total || current % 16 == 0)
                {
                    SetStatus(new PlatformCacheTargetStatus(
                        spec.TargetKey, spec.ProfileGuid, spec.DisplayName, spec.PipelineId, spec.TargetPlatform,
                        PlatformCacheState.Running, current, total, 0,
                        _store.GetTargetBlobBytes(spec.TargetKey), null, $"Caching {current}/{total}"));
                }
            });

            _store.FlushIndex(spec.TargetKey);

            // Shader artifact store is already content-addressed and shared across platforms.
            // Surface Metal availability cleanly when targeting macOS/iOS on non-macOS hosts.
            if (precacheShaders && spec.TargetPlatform == BuildTarget.iOS && !OperatingSystem.IsMacOS())
            {
                missingTools++;
                lastDiagnostic ??= "Metal shader compilation requires macOS + Xcode 16+.";
            }

            PlatformCacheState finalState = failures > 0
                ? PlatformCacheState.Error
                : missingTools > 0
                    ? (done > missingTools ? PlatformCacheState.Partial : PlatformCacheState.MissingTool)
                    : PlatformCacheState.Cached;

            string message = finalState switch
            {
                PlatformCacheState.Cached => $"Cached {done}/{total}",
                PlatformCacheState.Partial => lastDiagnostic ?? $"Partial ({missingTools} missing tool)",
                PlatformCacheState.MissingTool => lastDiagnostic ?? "Missing required platform tool",
                _ => lastDiagnostic ?? $"Completed with {failures} error(s)",
            };

            SetStatus(new PlatformCacheTargetStatus(
                spec.TargetKey, spec.ProfileGuid, spec.DisplayName, spec.PipelineId, spec.TargetPlatform,
                finalState, done, total, 0, _store.GetTargetBlobBytes(spec.TargetKey),
                DateTime.UtcNow, message));
        }
        catch (OperationCanceledException)
        {
            _store.FlushIndex(spec.TargetKey);
            SetStatus(new PlatformCacheTargetStatus(
                spec.TargetKey, spec.ProfileGuid, spec.DisplayName, spec.PipelineId, spec.TargetPlatform,
                PlatformCacheState.Stale, 0, 0, 0, _store.GetTargetBlobBytes(spec.TargetKey),
                null, "Canceled"));
        }
        catch (Exception ex)
        {
            SetStatus(new PlatformCacheTargetStatus(
                spec.TargetKey, spec.ProfileGuid, spec.DisplayName, spec.PipelineId, spec.TargetPlatform,
                PlatformCacheState.Error, 0, 0, 0, _store.GetTargetBlobBytes(spec.TargetKey),
                null, ex.Message));
        }
    }

    private List<AssetEntry> CollectWorkItems(EditorAssetBackend db, IReadOnlyCollection<Guid>? subsetAssetGuids)
    {
        var items = new List<AssetEntry>();
        if (subsetAssetGuids != null)
        {
            foreach (Guid guid in subsetAssetGuids)
            {
                AssetEntry? entry = db.GetEntry(guid);
                if (entry != null && FindEncoder(entry) != null)
                    items.Add(entry);
            }
            return items;
        }

        foreach (AssetEntry entry in db.GetAllEntries())
        {
            if (FindEncoder(entry) != null)
                items.Add(entry);
        }
        return items;
    }

    private IPlatformArtifactEncoder? FindEncoder(AssetEntry entry)
    {
        for (int i = 0; i < _encoders.Length; i++)
        {
            if (_encoders[i].CanHandle(entry))
                return _encoders[i];
        }
        return null;
    }

    private void SetStatus(PlatformCacheTargetStatus status)
    {
        lock (_statusLock)
        {
            _statuses[status.TargetKey] = status;
        }
    }

    private void ScheduleDebouncedRefresh()
    {
        lock (_statusLock)
        {
            if (_disposed) return;
            _debounceTimer?.Dispose();
            _debounceTimer = new Timer(_ =>
            {
                if (_disposed) return;
                var batch = new List<Guid>();
                foreach (Guid guid in _pendingChangedAssets.Keys)
                {
                    if (_pendingChangedAssets.TryRemove(guid, out byte _))
                        batch.Add(guid);
                }
                if (batch.Count == 0) return;
                BuildSettings? settings = TryGetBuildSettings();
                if (settings?.PlatformCache.AutoUpdateOnImport != true) return;
                _ = PrecacheEnabledAsync(settings, batch);
            }, null, dueTime: 500, period: Timeout.Infinite);
        }
    }

    private static int ResolveMaxParallelism(int configured)
    {
        if (configured > 0) return configured;
        return Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
    }

    private static BuildSettings? TryGetBuildSettings()
    {
        try { return EditorRegistries.GetSettings<BuildSettings>(); }
        catch { return null; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _debounceTimer?.Dispose();
        _debounceTimer = null;
        CancelAll();
        _store.FlushAllDirty();
    }
}
