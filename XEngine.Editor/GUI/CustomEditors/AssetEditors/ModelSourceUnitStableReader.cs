using System;
using System.Buffers;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using XEngine.Clay;
using XEngine.Clay.Formats.Fbx;

namespace XEngine.Editor.Inspector;

/// <summary>Runs only on a worker. Identifies both opened handles, hashes the source before and
/// after the metadata probe, and fails closed if the file or watcher generation changed.</summary>
internal sealed class ModelSourceUnitStableReader
{
    private readonly AssetWatcher.SourceObservation _observation;
    private readonly string _snapshotRoot;
    private readonly Action? _afterSnapshotForTest;
    private readonly Action? _afterProbeForTest;
    private const long MaxSnapshotBytes = 256L * 1024 * 1024;
    private const long MaxTotalSnapshotBytes = 512L * 1024 * 1024;
    private const int MaxConcurrentSnapshots = 8;
    private static long s_snapshotBytes;
    private static int s_snapshotCount;
    internal ModelSourceUnitStableReader(AssetWatcher.SourceObservation observation, string snapshotRoot,
        Action? afterSnapshotForTest = null, Action? afterProbeForTest = null)
        => (_observation, _snapshotRoot, _afterSnapshotForTest, _afterProbeForTest)
            = (observation, snapshotRoot, afterSnapshotForTest, afterProbeForTest);

    internal bool CanPublish(ModelSourceUnitProbeKey key)
        => string.Equals(key.AbsolutePath, _observation.Path,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
            && _observation.IsCurrent(key.SourceVersion);

    internal ModelSourceUnitProbeValue Read(ModelSourceUnitProbeKey key, CancellationToken token)
    {
        if (!CanPublish(key) || !_observation.TryGetBinding(key.SourceVersion,out var rootBinding))
            throw new IOException("The source watcher is stale or unavailable.");
        token.ThrowIfCancellationRequested();
        var before = Snapshot(key.AbsolutePath);
        using var source = new FileStream(key.AbsolutePath, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.SequentialScan);
        if (!SourcePathAuthority.TryIdentity(source.SafeFileHandle, out var originalId)
            || !SourcePathAuthority.CheckSource(rootBinding,key.AbsolutePath,source.SafeFileHandle))
            throw new InvalidDataException("Source identity or watched-root coverage is unavailable.");
        long length = source.Length;
        if (length < 0 || length > MaxSnapshotBytes) throw new InvalidDataException("Source exceeds unit snapshot limit.");
        using var reservation = Reserve(length);
        if (!Directory.Exists(_snapshotRoot)) throw new IOException("Project Temp is unavailable.");
        if ((File.GetAttributes(_snapshotRoot) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Project Temp cannot be a reparse point.");
        if (!SourcePathAuthority.TryBindRoot(_snapshotRoot,out var tempBinding))
            throw new IOException("Project Temp identity is unavailable.");
        string snapshotPath = Path.Combine(_snapshotRoot, ".unitprobe-" + Guid.NewGuid().ToString("N") + ".tmp");
        // CreateNew plus exclusive sharing never overwrites an existing file or reparse point.
        // DeleteOnClose owns normal, canceled, and exceptional cleanup without touching user files.
        using var snapshot = new FileStream(snapshotPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
            64 * 1024, FileOptions.DeleteOnClose | FileOptions.SequentialScan);
        if (!SourcePathAuthority.CheckSource(tempBinding,snapshotPath,snapshot.SafeFileHandle))
            throw new InvalidDataException("Project Temp changed or escaped its bound directory.");
        // POSIX sharing flags do not exclude non-.NET writers. Remove the unique directory entry
        // immediately after binding; the open handle stays usable and no stale named copy survives
        // a crash. On Windows exclusive sharing + DeleteOnClose protect the named file.
        if (OperatingSystem.IsLinux())
        {
            File.Delete(snapshotPath);
            if (File.Exists(snapshotPath)) throw new IOException("Could not unname the unit snapshot.");
        }
        byte[] firstHash = CopySnapshot(source, snapshot, length, token);
        _afterSnapshotForTest?.Invoke();
        snapshot.Flush();
        snapshot.Position = 0;
        FbxSourceUnits units;
        string ext = Path.GetExtension(key.AbsolutePath);
        if (ext.Equals(".fbx", StringComparison.OrdinalIgnoreCase))
            units = FbxSourceUnitProbe.Read(snapshot, token);
        else if (ext.Equals(".gltf", StringComparison.OrdinalIgnoreCase) || ext.Equals(".glb", StringComparison.OrdinalIgnoreCase))
            units = new(SourceUnitOrigin.FormatDefined, 1f);
        else if (ext.Equals(".obj", StringComparison.OrdinalIgnoreCase))
            units = new(SourceUnitOrigin.Assumed, 1f);
        else
            throw new InvalidDataException("Unsupported model source format.");
        _afterProbeForTest?.Invoke();

        // Re-open the path so rename/replace cannot silently substitute a different file object.
        using var current = new FileStream(key.AbsolutePath, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.SequentialScan);
        if (!SourcePathAuthority.TryIdentity(current.SafeFileHandle, out var currentId) || originalId != currentId
            || !SourcePathAuthority.CheckSource(rootBinding,key.AbsolutePath,current.SafeFileHandle))
            throw new IOException("The source path now identifies a different file or escaped the watched root.");
        byte[] secondHash = Hash(current, token);
        var after = Snapshot(key.AbsolutePath);
        if (before != after || !CryptographicOperations.FixedTimeEquals(firstHash, secondHash)
            || !CanPublish(key)) throw new IOException("The source changed during inspection.");
        return new ModelSourceUnitProbeValue(units.MetersPerUnit, units.Origin)
        { FbxScaleCentimeters = units.FbxScaleCentimeters };
    }

    private static byte[] CopySnapshot(Stream source, Stream snapshot, long length, CancellationToken token)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long total = 0; int read;
            while ((read = source.Read(buffer, 0, buffer.Length)) != 0)
            {
                token.ThrowIfCancellationRequested();
                total = checked(total + read);
                if (total > length) throw new IOException("Source grew during snapshot.");
                snapshot.Write(buffer, 0, read);
                hash.AppendData(buffer, 0, read);
            }
            token.ThrowIfCancellationRequested();
            if (total != length) throw new IOException("Source changed size during snapshot.");
            return hash.GetHashAndReset();
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private static SnapshotReservation Reserve(long bytes)
    {
        if (Interlocked.Increment(ref s_snapshotCount) > MaxConcurrentSnapshots)
        { Interlocked.Decrement(ref s_snapshotCount); throw new IOException("Unit snapshot concurrency limit reached."); }
        while (true)
        {
            long old = Interlocked.Read(ref s_snapshotBytes);
            if (bytes > MaxTotalSnapshotBytes - old)
            { Interlocked.Decrement(ref s_snapshotCount); throw new IOException("Unit snapshot capacity limit reached."); }
            if (Interlocked.CompareExchange(ref s_snapshotBytes, old + bytes, old) == old) return new SnapshotReservation(bytes);
        }
    }
    private readonly struct SnapshotReservation(long bytes) : IDisposable
    {
        public void Dispose() { Interlocked.Add(ref s_snapshotBytes, -bytes); Interlocked.Decrement(ref s_snapshotCount); }
    }

    private static byte[] Hash(Stream stream, CancellationToken token)
    {
        stream.Position = 0;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) != 0)
            {
                token.ThrowIfCancellationRequested();
                hash.AppendData(buffer, 0, read);
            }
            token.ThrowIfCancellationRequested();
            return hash.GetHashAndReset();
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private readonly record struct FileStamp(long Size, DateTime CreationUtc, DateTime WriteUtc);
    private static FileStamp Snapshot(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException("Model source missing.", path);
        return new(info.Length, info.CreationTimeUtc, info.LastWriteTimeUtc);
    }

}
