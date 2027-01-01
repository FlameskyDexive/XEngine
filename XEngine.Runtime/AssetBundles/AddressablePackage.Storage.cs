// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace XEngine.Runtime.AssetBundles;

public sealed partial class AddressablePackage
{
    private sealed class VersionRemote(IRemoteService channel, string prefix) : IRemoteService
    {
        public IReadOnlyList<string> GetRemoteUrls(string fileName) =>
            channel.GetRemoteUrls(prefix + Uri.EscapeDataString(fileName));
    }

    private static async Task FetchFileAsync(IRemoteService remote, IDownloadBackend backend,
        string dir, string name, CancellationToken cancellation)
    {
        Exception? last = null;
        foreach (string url in remote.GetRemoteUrls(name))
        {
            cancellation.ThrowIfCancellationRequested();
            try
            {
                await backend.DownloadAsync(url, Path.Combine(dir, name), null, cancellation).ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
                return;
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { throw; }
            catch (Exception ex) { last = ex; }
        }
        throw last ?? new IOException($"No download URL for {name}.");
    }

    private async Task<Release> OpenAsync(string slot, PackageManifest manifest, AddressableCatalog? update,
        int maxConcurrency, CancellationToken cancellation)
    {
        var shipped = new BuiltinStorage();
        await shipped.OnCreateAsync(_name, _builtin).ConfigureAwait(false);
        await shipped.InitializeStores(_platform).ConfigureAwait(false);
        var package = new AssetPackage(_name);
        SandboxStorage? sandbox = null;
        try
        {
            if (slot == Builtin)
                package.Initialize(AssetPlayMode.Offline, [shipped]);
            else
            {
                string dir = DirectoryFor(slot);
                if (update != null && _active!.Slot != Builtin)
                    await CopyUnchangedAsync(manifest, shipped, dir, cancellation).ConfigureAwait(false);
                sandbox = new SandboxStorage();
                await sandbox.OnCreateAsync(_name, dir).ConfigureAwait(false);
                await sandbox.InitializeStores(_platform).ConfigureAwait(false);
                package.Initialize(AssetPlayMode.Host, [shipped, sandbox]);
            }

            package.SetActiveManifest(manifest);
            if (update != null)
            {
                var download = package.CreateResourceDownloader(update.Backend, update.Remote, maxConcurrency);
                if (download != null) await download.DownloadPendingAsync(cancellation).ConfigureAwait(false);
            }

            VerifyRelease(manifest, shipped, sandbox?.Store, cancellation);
            cancellation.ThrowIfCancellationRequested();
            return new Release(slot, package);
        }
        catch
        {
            package.Destroy();
            throw;
        }
    }

    // A committed directory must be recoverable with only the shipped files present. Copy
    // unchanged sandbox bundles locally so older releases can eventually be removed.
    private async Task CopyUnchangedAsync(PackageManifest manifest, BuiltinStorage shipped,
        string destination, CancellationToken cancellation)
    {
        var current = _active!;
        foreach (var bundle in manifest.BundleList)
        {
            cancellation.ThrowIfCancellationRequested();
            if (shipped.CanAcceptBundle(bundle) ||
                !current.Package.ActiveManifest!.TryGetBundleByGuid(bundle.BundleGuid, out var old) ||
                old.FileHash != bundle.FileHash) continue;
            string file = bundle.BundleGuid + ".bundle";
            string path = Path.Combine(DirectoryFor(current.Slot), file);
            if (!File.Exists(path)) continue;
            using var input = File.OpenRead(path);
            using var output = File.Create(Path.Combine(destination, file));
            await input.CopyToAsync(output, cancellation).ConfigureAwait(false);
        }
    }

    private void VerifyRelease(PackageManifest manifest, BuiltinStorage shipped, SandboxBundleStore? store,
        CancellationToken cancellation)
    {
        var assets = new List<Guid>?[manifest.BundleList.Count];
        foreach (var asset in manifest.AssetList)
            (assets[asset.BundleId] ??= new List<Guid>()).Add(asset.AssetGuid);
        ManifestAsset? probe = null;
        if (ProbeAddress != null) manifest.TryGetAssetByAddress(ProbeAddress, out probe);

        for (int i = 0; i < manifest.BundleList.Count; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            var bundle = manifest.BundleList[i];
            // Verify the exact path StorageHost will select, including hits from header indexes.
            string path = shipped.GetBundlePath(bundle) ?? store?.GetCacheFilePath(bundle.BundleGuid)
                ?? throw new InvalidDataException($"Missing bundle '{bundle.BundleName}'.");
            using var file = File.OpenRead(path);
            if (file.Length != bundle.FileSize ||
                BundleHash.Compute(file, includeCrc: true, out uint crc, cancellation) != bundle.FileHash || crc != bundle.FileCrc)
                throw new InvalidDataException($"Failed integrity check for '{bundle.BundleName}'.");
            file.Position = 0;
            using var opened = AssetBundle.LoadFromStream(file);
            if (opened.BundleHash != bundle.BundleGuid ||
                (opened.Platform != AssetBundlePlatform.Any && opened.Platform != _platform))
                throw new InvalidDataException($"Wrong bundle identity or target for '{bundle.BundleName}'.");
            if (assets[i] is { } ids)
                foreach (Guid id in ids)
                    if (!opened.Contains(id)) throw new InvalidDataException($"Missing asset {id} in '{bundle.BundleName}'.");
            // Read the Echo graph without instantiating engine objects on the update worker.
            if (probe?.BundleId == i && opened.ReadAssetData(probe.AssetGuid) == null)
                throw new InvalidDataException($"Cannot read probe '{ProbeAddress}'.");
        }
    }

    private string DirectoryFor(string slot) => slot == Builtin ? _builtin : Path.Combine(_root, slot);

    private const string SlotPrefix = "release-";

    private static bool IsSlot(string name) =>
        name.Length == SlotPrefix.Length + 32 && name.StartsWith(SlotPrefix, StringComparison.Ordinal) &&
        name.AsSpan(SlotPrefix.Length).IndexOfAnyExcept("0123456789abcdef") < 0;

    private string NewSlot()
    {
        string slot = SlotPrefix + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(DirectoryFor(slot));
        return slot;
    }

    private void DeleteSlot(string slot)
    {
        if (!IsSlot(slot)) return;
        try { Directory.Delete(DirectoryFor(slot), recursive: true); }
        catch (DirectoryNotFoundException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.LogWarning($"[AssetBundles] Could not reclaim '{_name}' slot {slot}: {ex.Message}");
        }
    }

    private string Pointer => Path.Combine(_root, "active");

    private (string? Current, string Previous) ReadPointer()
    {
        try
        {
            if (!File.Exists(Pointer)) return (Builtin, Builtin);
            if (new FileInfo(Pointer).Length > 128) throw new InvalidDataException("Oversized release pointer.");
            string[] lines = File.ReadAllLines(Pointer);
            // Treat a malformed first line as unavailable so a valid predecessor still gets a chance.
            string? current = lines.Length > 0 && (IsSlot(lines[0]) || lines[0] == Builtin) ? lines[0] : null;
            string previous = lines.Length > 1 && IsSlot(lines[1]) ? lines[1] : Builtin;
            return (current, current == previous ? Builtin : previous);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Debug.LogWarning($"[AssetBundles] Failed to read '{_name}' pointer: {ex.Message}");
            return (null, Builtin);
        }
    }

    private void WritePointer(string current, string previous)
    {
        string temp = Pointer + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(Encoding.ASCII.GetBytes(current + "\n" + previous + "\n"));
            stream.Flush(flushToDisk: true);
        }
        File.Move(temp, Pointer, overwrite: true);
    }
}
