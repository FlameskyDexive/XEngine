// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using XEngine.Async;

namespace XEngine.Runtime.AssetBundles;

/// <summary>
/// Owns independently loaded versions of a filesystem-backed addressable package. Restore once,
/// then fetch, prepare and commit updates serially. Use <see cref="Active"/> for each new load.
/// Existing handles remain usable until released. Does not replace the global AssetDatabase.
/// </summary>
public sealed partial class AddressablePackage : IDisposable
{
    private const string Builtin = "builtin";
    private sealed record Release(string Slot, AssetPackage Package);
    private readonly string _name;
    private readonly string _builtin;
    private readonly string _root;
    private readonly AssetBundlePlatform _platform;
    private readonly Func<string, ReadOnlyMemory<byte>, bool> _verifyCatalog;
    private readonly FileStream _owner;
    private readonly List<Release> _retired = new();
    private volatile Release? _active;
    private Release? _prepared;
    private string _previous = Builtin;
    private int _busy;
    private int _leases = 1;
    private bool _disposed;

    /// <summary>
    /// Opens an exclusive cache below <paramref name="cacheRoot"/> for <paramref name="packageName"/>.
    /// The built-in root contains the shipped version, manifest and bundles. The verifier must
    /// authenticate the raw catalog for a version, including on offline restore, before parsing.
    /// It is called on a worker thread. The shipped catalog is trusted locally.
    /// </summary>
    public AddressablePackage(string packageName, string builtinRoot, string cacheRoot,
        AssetBundlePlatform platform, Func<string, ReadOnlyMemory<byte>, bool> verifyCatalog)
    {
        ValidateToken(packageName);
        _name = packageName;
        _builtin = Path.GetFullPath(builtinRoot);
        _root = Path.GetFullPath(Path.Combine(cacheRoot, packageName));
        _platform = platform;
        _verifyCatalog = verifyCatalog ?? throw new ArgumentNullException(nameof(verifyCatalog));
        Directory.CreateDirectory(_root);
        _owner = File.Open(Path.Combine(_root, ".owner"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    /// <summary>Optional required address. Its serialized payload is read before activation.</summary>
    public string? ProbeAddress { get; init; }

    /// <summary>Overall time limit for each fetch or preparation. A custom backend must honor cancellation.</summary>
    public TimeSpan UpdateTimeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>The current package for queries and loads. Its lifecycle belongs to this controller.</summary>
    public AssetPackage Active => _active?.Package ?? throw new InvalidOperationException("Restore the package first.");

    /// <summary>Opens the last committed version, then its predecessor, then the built-in package, without network access.</summary>
    public async Task RestoreLastGoodAsync(CancellationToken cancellation = default)
    {
        using var operation = Enter();
        if (_active != null) throw new InvalidOperationException("Package already restored.");
        await Task.Run(async () =>
        {
            var (current, previous) = ReadPointer();
            foreach (string? slot in new[] { current, previous, Builtin })
            {
                if (slot == null) continue;
                cancellation.ThrowIfCancellationRequested();
                Release release;
                try
                {
                    string dir = DirectoryFor(slot);
                    string version = ReadVersion(dir);
                    byte[] bytes = ReadManifest(dir, version);
                    var manifest = ParseCatalog(version, bytes, slot == Builtin);
                    release = await OpenAsync(slot, manifest, null, 0, cancellation).ConfigureAwait(false);
                }
                catch (Exception ex) when (slot != Builtin && ex is IOException or InvalidDataException
                    or UnauthorizedAccessException or OverflowException or ArgumentException or FormatException
                    or CryptographicException)
                {
                    Debug.LogWarning($"[AssetBundles] Cannot restore '{_name}' slot {slot}: {ex.Message}");
                    continue;
                }
                _previous = slot == current ? previous : Builtin;
                if (slot != current)
                {
                    try { WritePointer(slot, _previous); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        Debug.LogWarning($"[AssetBundles] Could not repair '{_name}' pointer: {ex.Message}");
                    }
                }
                _active = release;
                return;
            }
        }, cancellation).ConfigureAwait(false);
    }

    /// <summary>
    /// Fetches the channel version and validates its catalog without changing active content.
    /// Returns null when already current. The remote root contains package.version and version/package/.
    /// </summary>
    public async Task<AddressableCatalog?> FetchCatalogAsync(IRemoteService remote,
        IDownloadBackend? backend = null, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(remote);
        using var operation = Enter();
        AssetPackage origin = Active;
        EnsureNoPending();
        backend ??= new HttpClientDownloadBackend();
        using var timeout = Deadline(cancellation);
        return await Task.Run(async () =>
        {
            string temp = NewSlot();
            try
            {
                string dir = DirectoryFor(temp);
                await FetchFileAsync(remote, backend, dir, PackageFileNames.VersionFile(_name), timeout.Token).ConfigureAwait(false);
                string version = ReadVersion(dir);
                if (version == origin.PackageVersion) return null;
                var source = new VersionRemote(remote, version + "/" + _name + "/");
                await FetchFileAsync(source, backend, dir, PackageFileNames.ManifestFile(_name, version), timeout.Token).ConfigureAwait(false);
                byte[] bytes = ReadManifest(dir, version);
                var manifest = ParseCatalog(version, bytes, false);
                timeout.Token.ThrowIfCancellationRequested();
                return new AddressableCatalog(origin, manifest, bytes, source, backend);
            }
            finally { DeleteSlot(temp); }
        }, timeout.Token).ConfigureAwait(false);
    }

    /// <summary>Downloads the missing bundles into a private directory and verifies the complete release.
    /// A successful preparation must be committed or discarded before starting another update.</summary>
    public async Task PrepareUpdateAsync(AddressableCatalog catalog, int maxConcurrency = 8,
        CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        using var operation = Enter();
        EnsureNoPending();
        if (catalog.Origin != Active) throw new InvalidOperationException("The catalog is stale or belongs to another package.");
        using var timeout = Deadline(cancellation);
        _prepared = await Task.Run(async () =>
        {
            string slot = NewSlot();
            try
            {
                string dir = DirectoryFor(slot);
                File.WriteAllBytes(Path.Combine(dir, PackageFileNames.ManifestFile(_name, catalog.Version)), catalog.Bytes);
                File.WriteAllText(Path.Combine(dir, PackageFileNames.VersionFile(_name)), catalog.Version);
                return await OpenAsync(slot, catalog.Manifest, catalog, maxConcurrency, timeout.Token).ConfigureAwait(false);
            }
            catch
            {
                DeleteSlot(slot);
                throw;
            }
        }, timeout.Token).ConfigureAwait(false);
    }

    /// <summary>On the main thread, persist the prepared release and route new loads to it.
    /// A failed pointer replacement leaves the prepared release available for retry or discard.</summary>
    public void CommitUpdate()
    {
        if (XTaskLoopHelper.IsInitialized && Environment.CurrentManagedThreadId != XTaskLoopHelper.MainThreadId)
            throw new InvalidOperationException("Commit updates on the main thread.");
        using var operation = Enter();
        var next = _prepared ?? throw new InvalidOperationException("No verified update is pending.");
        var old = _active!;
        _retired.EnsureCapacity(_retired.Count + 1);
        WritePointer(next.Slot, old.Slot);
        _active = next;
        _prepared = null;
        _previous = old.Slot;
        Retire(old.Package);
        _retired.RemoveAll(static r => !r.Package.IsInitialized);
        if (old.Package.IsInitialized) _retired.Add(old);
    }

    /// <summary>Abandons an unpublished release without affecting current loads.</summary>
    public void DiscardUpdate()
    {
        using var operation = Enter();
        DiscardPrepared();
    }

    /// <summary>During idle time, reclaim obsolete and interrupted attempts. Retains the rollback release,
    /// any prepared release and files still needed by outstanding handles.</summary>
    public void CollectUnused()
    {
        using var operation = Enter();
        if (_active == null) throw new InvalidOperationException("Restore the package first.");
        _retired.RemoveAll(static r => !r.Package.IsInitialized);
        foreach (var dir in Directory.EnumerateDirectories(_root, SlotPrefix + "*"))
        {
            string slot = Path.GetFileName(dir);
            if (slot != _active.Slot && slot != _previous && slot != _prepared?.Slot &&
                !_retired.Exists(r => r.Slot == slot))
                DeleteSlot(slot);
        }
    }

    // Keep the cache exclusive even if the controller is disposed with outstanding loads.
    private void Retire(AssetPackage package)
    {
        Interlocked.Increment(ref _leases);
        package.Retire(() =>
        {
            try { package.Destroy(); }
            finally { ReleaseLease(); }
        });
    }

    private void ReleaseLease()
    {
        if (Interlocked.Decrement(ref _leases) == 0) _owner.Dispose();
    }

    private void DiscardPrepared()
    {
        if (_prepared == null) return;
        _prepared.Package.Destroy();
        DeleteSlot(_prepared.Slot);
        _prepared = null;
    }

    private void EnsureNoPending()
    {
        if (_prepared != null) throw new InvalidOperationException("Commit or discard the prepared release first.");
    }

    private CancellationTokenSource Deadline(CancellationToken cancellation)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        source.CancelAfter(UpdateTimeout);
        return source;
    }

    private readonly struct Operation(AddressablePackage owner) : IDisposable
    {
        public void Dispose() => Volatile.Write(ref owner._busy, 0);
    }

    private Operation Enter()
    {
        if (Interlocked.Exchange(ref _busy, 1) != 0)
            throw new InvalidOperationException("Another package operation is in progress.");
        if (_disposed)
        {
            Volatile.Write(ref _busy, 0);
            throw new ObjectDisposedException(nameof(AddressablePackage));
        }
        return new Operation(this);
    }

    /// <summary>After awaiting any update, retire the current package. The cache lease ends when all handles drain.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        using var operation = Enter();
        _disposed = true;
        try
        {
            DiscardPrepared();
            if (_active != null) Retire(_active.Package);
            _active = null;
            _retired.Clear();
        }
        finally { ReleaseLease(); }
    }
}
