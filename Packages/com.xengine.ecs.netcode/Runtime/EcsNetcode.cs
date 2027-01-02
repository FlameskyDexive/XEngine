using System;
using System.Collections.Generic;
using System.Buffers.Binary;
using XEngine.Ecs;
using XEngine.Vector;

namespace XEngine.Ecs.Netcode;

public struct NetworkIdentity : IComponentData { public uint NetworkId; public bool IsPredicted; }
public struct NetworkTransform : IComponentData { public Float3 Position; public Float3 LinearVelocity; }
public readonly record struct NetworkTransformSnapshot(uint Tick, uint NetworkId, Float3 Position, Float3 LinearVelocity);

/// <summary>Little-endian wire codec for the fixed-size NetworkTransform snapshot.</summary>
public static class NetworkSnapshotCodec
{
    public const int SnapshotByteSize = 32;

    public static int Write(ReadOnlySpan<NetworkTransformSnapshot> snapshots, Span<byte> destination)
    {
        int required = checked(snapshots.Length * SnapshotByteSize);
        if (destination.Length < required) throw new ArgumentException("Destination is too small.", nameof(destination));
        for (int i = 0; i < snapshots.Length; i++)
        {
            int offset = i * SnapshotByteSize;
            NetworkTransformSnapshot snapshot = snapshots[i];
            BinaryPrimitives.WriteUInt32LittleEndian(destination[offset..], snapshot.Tick);
            BinaryPrimitives.WriteUInt32LittleEndian(destination[(offset + 4)..], snapshot.NetworkId);
            WriteFloat(destination[(offset + 8)..], snapshot.Position.X);
            WriteFloat(destination[(offset + 12)..], snapshot.Position.Y);
            WriteFloat(destination[(offset + 16)..], snapshot.Position.Z);
            WriteFloat(destination[(offset + 20)..], snapshot.LinearVelocity.X);
            WriteFloat(destination[(offset + 24)..], snapshot.LinearVelocity.Y);
            WriteFloat(destination[(offset + 28)..], snapshot.LinearVelocity.Z);
        }
        return required;
    }

    public static NetworkTransformSnapshot[] Decode(ReadOnlySpan<byte> source)
    {
        if (source.Length % SnapshotByteSize != 0) throw new ArgumentException("Snapshot payload is not aligned.", nameof(source));
        var snapshots = new NetworkTransformSnapshot[source.Length / SnapshotByteSize];
        Decode(source, snapshots);
        return snapshots;
    }

    /// <summary>Decodes into caller-owned storage for prediction loops that must remain allocation-free.</summary>
    public static int Decode(ReadOnlySpan<byte> source, Span<NetworkTransformSnapshot> destination)
    {
        if (source.Length % SnapshotByteSize != 0) throw new ArgumentException("Snapshot payload is not aligned.", nameof(source));
        int count = source.Length / SnapshotByteSize;
        if (destination.Length < count) throw new ArgumentException("Destination is too small.", nameof(destination));
        for (int i = 0; i < count; i++)
        {
            int offset = i * SnapshotByteSize;
            destination[i] = new NetworkTransformSnapshot(
                BinaryPrimitives.ReadUInt32LittleEndian(source[offset..]),
                BinaryPrimitives.ReadUInt32LittleEndian(source[(offset + 4)..]),
                new Float3(ReadFloat(source[(offset + 8)..]), ReadFloat(source[(offset + 12)..]), ReadFloat(source[(offset + 16)..])),
                new Float3(ReadFloat(source[(offset + 20)..]), ReadFloat(source[(offset + 24)..]), ReadFloat(source[(offset + 28)..])));
        }
        return count;
    }

    /// <summary>
    /// Writes only snapshots whose complete value differs from the baseline with the same
    /// NetworkId. Both spans are expected to be sorted by NetworkId, as produced by
    /// <see cref="EcsNetcodeWorld.Capture"/>.
    /// </summary>
    public static int WriteDelta(ReadOnlySpan<NetworkTransformSnapshot> current,
        ReadOnlySpan<NetworkTransformSnapshot> baseline, Span<byte> destination)
    {
        int requiredUpperBound = checked(current.Length * SnapshotByteSize);
        if (destination.Length < requiredUpperBound)
            throw new ArgumentException("Destination is too small for the delta upper bound.", nameof(destination));
        int baselineIndex = 0;
        int written = 0;
        for (int i = 0; i < current.Length; i++)
        {
            NetworkTransformSnapshot value = current[i];
            while (baselineIndex < baseline.Length && baseline[baselineIndex].NetworkId < value.NetworkId)
                baselineIndex++;
            if (baselineIndex < baseline.Length && baseline[baselineIndex].NetworkId == value.NetworkId && SameState(baseline[baselineIndex], value))
                continue;
            Write(new ReadOnlySpan<NetworkTransformSnapshot>(ref value), destination[written..]);
            written += SnapshotByteSize;
        }
        return written;
    }

    private static bool SameState(in NetworkTransformSnapshot left, in NetworkTransformSnapshot right)
        => left.NetworkId == right.NetworkId && left.Position.Equals(right.Position) && left.LinearVelocity.Equals(right.LinearVelocity);

    private static void WriteFloat(Span<byte> destination, float value)
        => BinaryPrimitives.WriteInt32LittleEndian(destination, BitConverter.SingleToInt32Bits(value));
    private static float ReadFloat(ReadOnlySpan<byte> source)
        => BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(source));
}

/// <summary>Fixed-capacity snapshot ring used by prediction and rollback.</summary>
public sealed class SnapshotBuffer
{
    private readonly NetworkTransformSnapshot[] _snapshots;
    private int _next;
    private int _count;
    public SnapshotBuffer(int capacity = 128)
    { if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity)); _snapshots = new NetworkTransformSnapshot[capacity]; }
    public int Count => _count;
    public void Add(NetworkTransformSnapshot snapshot) { _snapshots[_next] = snapshot; _next = (_next + 1) % _snapshots.Length; _count = Math.Min(_count + 1, _snapshots.Length); }
    /// <summary>Copies the retained snapshots from oldest to newest.</summary>
    public int CopyLatest(Span<NetworkTransformSnapshot> destination)
    {
        if (destination.Length < _count) throw new ArgumentException("Destination is too small.", nameof(destination));
        int start = (_next - _count + _snapshots.Length) % _snapshots.Length;
        for (int i = 0; i < _count; i++) destination[i] = _snapshots[(start + i) % _snapshots.Length];
        return _count;
    }
    public bool TryGet(uint tick, uint networkId, out NetworkTransformSnapshot snapshot)
    {
        for (int i = 0; i < _count; i++) { int index = (_next - 1 - i + _snapshots.Length) % _snapshots.Length; var candidate = _snapshots[index]; if (candidate.Tick == tick && candidate.NetworkId == networkId) { snapshot = candidate; return true; } }
        snapshot = default; return false;
    }
}

/// <summary>
/// Chunk-direct deterministic network capture, prediction, reconciliation, and rollback world
/// (0 B steady-state GC allocation).
/// </summary>
public sealed class EcsNetcodeWorld
{
    private readonly EntityManager _entityManager;
    private readonly EntityQuery<NetworkIdentity, NetworkTransform> _netQuery;
    private NetworkTransformSnapshot[] _decodeScratch = Array.Empty<NetworkTransformSnapshot>();
    private NetworkTransformSnapshot[] _captureScratch = Array.Empty<NetworkTransformSnapshot>();
    private readonly Dictionary<uint, NetworkTransformSnapshot> _snapshotLookup = new();

    private static void SortByNetworkId(Span<NetworkTransformSnapshot> span)
    {
        int n = span.Length;
        if (n <= 1) return;
        // Fast check: already sorted (common case for sequential chunk spawning).
        bool sorted = true;
        for (int i = 1; i < n; i++)
        {
            if (span[i - 1].NetworkId > span[i].NetworkId) { sorted = false; break; }
        }
        if (sorted) return;

        // Zero-allocation in-place heapsort (O(N log N) worst-case, 0 B GC alloc).
        for (int i = (n >> 1) - 1; i >= 0; i--)
            SiftDown(span, i, n);
        for (int end = n - 1; end > 0; end--)
        {
            (span[0], span[end]) = (span[end], span[0]);
            SiftDown(span, 0, end);
        }
    }

    private static void SiftDown(Span<NetworkTransformSnapshot> span, int root, int count)
    {
        NetworkTransformSnapshot item = span[root];
        uint key = item.NetworkId;
        int half = count >> 1;
        while (root < half)
        {
            int child = (root << 1) + 1;
            int right = child + 1;
            if (right < count && span[right].NetworkId > span[child].NetworkId)
                child = right;
            if (key >= span[child].NetworkId) break;
            span[root] = span[child];
            root = child;
        }
        span[root] = item;
    }

    public EcsNetcodeWorld(EntityManager entityManager, int snapshotCapacity = 128)
    {
        _entityManager = entityManager ?? throw new ArgumentNullException(nameof(entityManager));
        _netQuery = entityManager.Query<NetworkIdentity, NetworkTransform>();
        Snapshots = new SnapshotBuffer(snapshotCapacity);
    }

    public SnapshotBuffer Snapshots { get; }
    /// <summary>Capacity of the reusable capture scratch array, exposed for diagnostics.</summary>
    public int CaptureCapacity => _captureScratch.Length;

    public int Capture(uint tick)
    {
        int total = _netQuery.CalculateEntityCount();
        if (total == 0) return 0;

        if (_captureScratch.Length < total)
        {
            int cap = Math.Max(16, _captureScratch.Length * 2);
            while (cap < total) cap *= 2;
            _captureScratch = new NetworkTransformSnapshot[cap];
        }

        int captureCount = 0;
        var idHandle = _entityManager.GetComponentTypeHandle<NetworkIdentity>(isReadOnly: true);
        var txHandle = _entityManager.GetComponentTypeHandle<NetworkTransform>(isReadOnly: true);
        foreach (Chunk chunk in _netQuery.Chunks)
        {
            Span<NetworkIdentity> ids = chunk.GetComponentData(ref idHandle);
            Span<NetworkTransform> txs = chunk.GetComponentData(ref txHandle);
            for (int i = 0; i < ids.Length; i++)
            {
                _captureScratch[captureCount++] = new NetworkTransformSnapshot(
                    tick, ids[i].NetworkId, txs[i].Position, txs[i].LinearVelocity);
            }
        }

        SortByNetworkId(_captureScratch.AsSpan(0, captureCount));
        for (int i = 1; i < captureCount; i++)
            if (_captureScratch[i - 1].NetworkId == _captureScratch[i].NetworkId)
                throw new InvalidOperationException($"NetworkId {_captureScratch[i].NetworkId} is not unique.");
        for (int i = 0; i < captureCount; i++)
            Snapshots.Add(_captureScratch[i]);
        return captureCount;
    }

    public int Predict(float deltaTime)
    {
        if (deltaTime < 0 || float.IsNaN(deltaTime) || float.IsInfinity(deltaTime))
            throw new ArgumentOutOfRangeException(nameof(deltaTime));

        int count = 0;
        var idHandle = _entityManager.GetComponentTypeHandle<NetworkIdentity>(isReadOnly: true);
        var txHandle = _entityManager.GetComponentTypeHandle<NetworkTransform>(isReadOnly: false);
        foreach (Chunk chunk in _netQuery.Chunks)
        {
            Span<NetworkIdentity> ids = chunk.GetComponentData(ref idHandle);
            Span<NetworkTransform> txs = chunk.GetComponentData(ref txHandle);
            for (int i = 0; i < ids.Length; i++)
            {
                if (!ids[i].IsPredicted) continue;
                txs[i].Position += txs[i].LinearVelocity * deltaTime;
                count++;
            }
        }
        return count;
    }

    public int ApplySnapshot(ReadOnlySpan<byte> payload)
    {
        if (payload.Length % NetworkSnapshotCodec.SnapshotByteSize != 0)
            throw new ArgumentException("Snapshot payload is not aligned.", nameof(payload));
        int required = payload.Length / NetworkSnapshotCodec.SnapshotByteSize;
        if (_decodeScratch.Length < required) _decodeScratch = new NetworkTransformSnapshot[required];
        return ApplySnapshot(payload, _decodeScratch.AsSpan(0, required));
    }

    public int ApplySnapshot(ReadOnlySpan<byte> payload, Span<NetworkTransformSnapshot> scratch)
    {
        int count = NetworkSnapshotCodec.Decode(payload, scratch);
        _snapshotLookup.Clear();
        for (int i = 0; i < count; i++)
        {
            NetworkTransformSnapshot snapshot = scratch[i];
            if (!_snapshotLookup.TryAdd(snapshot.NetworkId, snapshot))
                throw new InvalidOperationException($"NetworkId {snapshot.NetworkId} appears more than once in the snapshot payload.");
        }

        int applied = 0;
        var idHandle = _entityManager.GetComponentTypeHandle<NetworkIdentity>(isReadOnly: true);
        var txHandle = _entityManager.GetComponentTypeHandle<NetworkTransform>(isReadOnly: false);
        foreach (Chunk chunk in _netQuery.Chunks)
        {
            Span<NetworkIdentity> ids = chunk.GetComponentData(ref idHandle);
            Span<NetworkTransform> txs = chunk.GetComponentData(ref txHandle);
            for (int i = 0; i < ids.Length; i++)
            {
                if (_snapshotLookup.TryGetValue(ids[i].NetworkId, out NetworkTransformSnapshot snapshot))
                {
                    txs[i].Position = snapshot.Position;
                    txs[i].LinearVelocity = snapshot.LinearVelocity;
                    applied++;
                }
            }
        }
        return applied;
    }

    public bool Rollback(Entity entity, uint tick)
    {
        if (!_entityManager.Exists(entity)
            || !_entityManager.TryGetComponent(entity, out NetworkIdentity identity)
            || !Snapshots.TryGet(tick, identity.NetworkId, out var snapshot))
            return false;
        _entityManager.SetComponent(entity, new NetworkTransform
        {
            Position = snapshot.Position,
            LinearVelocity = snapshot.LinearVelocity,
        });
        return true;
    }
}
