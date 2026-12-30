// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Vector;

namespace XEngine.Runtime.Rendering;

/// <summary>Stable identity for one cached world-space surface patch.</summary>
public readonly struct SurfaceCachePatchKey : IEquatable<SurfaceCachePatchKey>
{
    public readonly int InstanceId;
    public readonly int CellX;
    public readonly int CellY;
    public readonly int CellZ;
    public readonly uint GeometryVersion;
    public readonly byte Cascade;
    public readonly short NormalOctX;
    public readonly short NormalOctY;
    public readonly byte NormalHemisphere;

    public SurfaceCachePatchKey(int instanceId, int cellX, int cellY, int cellZ, Float3 normal,
        uint geometryVersion = 0, byte cascade = 0)
    {
        InstanceId = instanceId;
        GeometryVersion = geometryVersion;
        Cascade = cascade;
        CellX = cellX; CellY = cellY; CellZ = cellZ;
        Float3 n = Float3.NormalizeSafe(normal, Float3.UnitY);
        NormalHemisphere = n.Z < 0f ? (byte)1 : (byte)0;
        float scale = MathF.Abs(n.X) + MathF.Abs(n.Y) + MathF.Abs(n.Z);
        float x = scale > 1e-6f ? n.X / scale : 0f;
        float y = scale > 1e-6f ? n.Y / scale : 0f;
        if (n.Z < 0f)
        {
            float previousX = x;
            x = (1f - MathF.Abs(y)) * (x >= 0f ? 1f : -1f);
            y = (1f - MathF.Abs(previousX)) * (y >= 0f ? 1f : -1f);
        }
        NormalOctX = (short)Math.Clamp((int)MathF.Round(x * 32767f), short.MinValue, short.MaxValue);
        NormalOctY = (short)Math.Clamp((int)MathF.Round(y * 32767f), short.MinValue, short.MaxValue);
    }

    /// <summary>Builds a cascade key using a fixed 32×32×32 sparse grid cell size.</summary>
    public static SurfaceCachePatchKey FromWorldPosition(int instanceId, Float3 position, Float3 normal,
        Float3 cascadeOrigin, float cacheSize, byte cascade, uint geometryVersion = 0)
    {
        float extent = MathF.Max(cacheSize, 1f) / (1 << Math.Min(cascade, (byte)7));
        float cellSize = extent / 32f;
        Float3 local = position - cascadeOrigin + new Float3(extent * 0.5f);
        int x = (int)MathF.Floor(local.X / cellSize);
        int y = (int)MathF.Floor(local.Y / cellSize);
        int z = (int)MathF.Floor(local.Z / cellSize);
        return new SurfaceCachePatchKey(instanceId, x, y, z, normal, geometryVersion, cascade);
    }

    public bool Equals(SurfaceCachePatchKey other) => InstanceId == other.InstanceId && CellX == other.CellX
        && CellY == other.CellY && CellZ == other.CellZ && GeometryVersion == other.GeometryVersion
        && Cascade == other.Cascade && NormalHemisphere == other.NormalHemisphere
        && NormalOctX == other.NormalOctX && NormalOctY == other.NormalOctY;
    public override bool Equals(object? obj) => obj is SurfaceCachePatchKey other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(
        HashCode.Combine(InstanceId, CellX, CellY, CellZ, NormalOctX, NormalOctY, GeometryVersion, Cascade),
        NormalHemisphere);
}

/// <summary>One patch's filtered lighting and residency state.</summary>
public struct SurfaceCachePatch
{
    public SurfaceCachePatchKey Key;
    public Float3 Position;
    public Float3 Normal;
    public Float3 FastIrradiance;
    public Float3 StableIrradiance;
    public float Confidence;
    public uint Age;
    public uint LastTouchedFrame;
    internal uint EvaluatedLightingGen;
}

/// <summary>
/// Fixed-capacity patch cache with O(active) iteration. Allocation and update budgets are explicit
/// so a camera reveal cannot cause an unbounded frame-time spike.
/// </summary>
public sealed class SurfaceCachePatchCache
{
    private readonly SurfaceCachePatch[] _patches;
    private readonly bool[] _occupied;
    private readonly int[] _freeSlots;
    private int _freeCount;
    private readonly int[] _activeSlots;
    private readonly int[] _slotToActivePos;
    private int _activeCount;
    private readonly Dictionary<SurfaceCachePatchKey, int> _lookup;
    private uint _frame;
    private uint _mutationVersion;

    public SurfaceCachePatchCache(int capacity)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
        _patches = new SurfaceCachePatch[capacity];
        _occupied = new bool[capacity];
        _freeSlots = new int[capacity];
        _activeSlots = new int[capacity];
        _slotToActivePos = new int[capacity];
        ResetFreeSlots();
        _lookup = new Dictionary<SurfaceCachePatchKey, int>(Math.Min(capacity, 1024));
    }

    public int Capacity => _patches.Length;
    public int Count => _lookup.Count;
    public uint Frame => _frame;
    internal uint MutationVersion => _mutationVersion;

    internal uint LayoutVersion { get; private set; }

    private void MarkMutated()
    {
        LayoutVersion = LayoutVersion == uint.MaxValue ? 1 : LayoutVersion + 1;
        MarkLightingUpdated();
    }

    internal void MarkLightingUpdated()
        => _mutationVersion = _mutationVersion == uint.MaxValue ? 1 : _mutationVersion + 1;

    internal int CopyTo(Span<SurfaceCachePatchGpu> destination)
    {
        int count = Math.Min(destination.Length, _activeCount);
        for (int i = 0; i < count; i++)
        {
            SurfaceCachePatch patch = _patches[_activeSlots[i]];
            destination[i] = new SurfaceCachePatchGpu
            {
                Position = new Float4(patch.Position, 1f),
                Normal = new Float4(patch.Normal, 0f),
                IrradianceConfidence = new Float4(patch.FastIrradiance, patch.Confidence),
            };
        }
        return count;
    }

    public bool TryGet(in SurfaceCachePatchKey key, out SurfaceCachePatch patch)
    {
        if (_lookup.TryGetValue(key, out int index)) { patch = _patches[index]; return true; }
        patch = default;
        return false;
    }

    internal bool TryGetSlotIndex(in SurfaceCachePatchKey key, out int slotIndex)
        => _lookup.TryGetValue(key, out slotIndex);

    internal ref SurfaceCachePatch GetPatchBySlot(int slotIndex) => ref _patches[slotIndex];

    // Select a bounded working set for the current camera neighborhood. Overlapping patches
    // keep their filtered history. A patch that leaves this set must also leave the GPU prefix.
    internal void BeginWorkingSet() => _frame++;

    internal void Retain(in SurfaceCachePatchKey key)
    {
        if (_lookup.TryGetValue(key, out int slot))
            _patches[slot].LastTouchedFrame = _frame;
    }

    internal void EndWorkingSet()
    {
        int previousCount = _activeCount;
        for (int i = _activeCount - 1; i >= 0; i--)
        {
            int slot = _activeSlots[i];
            if (_patches[slot].LastTouchedFrame == _frame) continue;
            RemoveActiveSlot(slot);
            _freeSlots[_freeCount++] = slot;
        }
        if (previousCount != _activeCount) MarkMutated();
    }

    public ref SurfaceCachePatch GetOrAdd(in SurfaceCachePatchKey key, Float3 position, Float3 normal, out bool added)
    {
        if (_lookup.TryGetValue(key, out int existing))
        {
            added = false;
            ref SurfaceCachePatch retained = ref _patches[existing];
            retained.LastTouchedFrame = _frame;
            retained.Age = 0;
            return ref retained;
        }

        int index;
        if (_freeCount > 0)
        {
            index = _freeSlots[--_freeCount];
        }
        else
        {
            index = FindEviction();
            if (_occupied[index])
                RemoveActiveSlot(index);
        }

        _patches[index] = new SurfaceCachePatch
        {
            Key = key,
            Position = position,
            Normal = Float3.NormalizeSafe(normal, Float3.UnitY),
            Confidence = 0f,
            Age = 0,
            LastTouchedFrame = _frame,
            EvaluatedLightingGen = 0,
        };
        _occupied[index] = true;
        _slotToActivePos[index] = _activeCount;
        _activeSlots[_activeCount++] = index;
        _lookup.Add(key, index);
        MarkMutated();
        added = true;
        return ref _patches[index];
    }

    public int Touch(ReadOnlySpan<SurfaceCachePatchKey> visible, int budget)
    {
        _frame++;
        for (int i = 0; i < _activeCount; i++)
        {
            int slot = _activeSlots[i];
            if (_patches[slot].Age < uint.MaxValue) _patches[slot].Age++;
        }
        int count = Math.Min(Math.Max(budget, 0), visible.Length);
        for (int i = 0; i < count; i++)
        {
            if (_lookup.TryGetValue(visible[i], out int index))
            {
                _patches[index].LastTouchedFrame = _frame;
                _patches[index].Age = 0;
            }
        }
        return count;
    }

    public void InvalidateInstance(int instanceId)
    {
        bool changed = false;
        for (int i = _activeCount - 1; i >= 0; i--)
        {
            int slot = _activeSlots[i];
            if (_patches[slot].Key.InstanceId != instanceId) continue;
            RemoveActiveSlot(slot);
            _freeSlots[_freeCount++] = slot;
            changed = true;
        }
        if (changed) MarkMutated();
    }

    /// <summary>Removes patches whose instance was deleted or whose geometry version changed.</summary>
    internal int InvalidateStaleGeometry(SurfaceCacheRayScene scene)
    {
        int removed = 0;
        for (int i = _activeCount - 1; i >= 0; i--)
        {
            int slot = _activeSlots[i];
            SurfaceCachePatchKey key = _patches[slot].Key;
            if (scene.ContainsInstance(key.InstanceId)
                && scene.TryGetGeometryVersion(key.InstanceId, out uint version)
                && version == key.GeometryVersion)
                continue;
            RemoveActiveSlot(slot);
            _freeSlots[_freeCount++] = slot;
            removed++;
        }
        if (removed > 0) MarkMutated();
        return removed;
    }

    public void Clear()
    {
        if (_activeCount == 0 && _lookup.Count == 0)
        {
            _frame = 0;
            return;
        }
        for (int i = 0; i < _activeCount; i++)
        {
            int slot = _activeSlots[i];
            _patches[slot] = default;
            _occupied[slot] = false;
            _slotToActivePos[slot] = -1;
        }
        _activeCount = 0;
        _lookup.Clear();
        ResetFreeSlots();
        _frame = 0;
        MarkMutated();
    }

    private void RemoveActiveSlot(int slot)
    {
        _lookup.Remove(_patches[slot].Key);
        _patches[slot] = default;
        _occupied[slot] = false;

        int pos = _slotToActivePos[slot];
        int lastPos = --_activeCount;
        if (pos >= 0 && pos < lastPos)
        {
            int movedSlot = _activeSlots[lastPos];
            _activeSlots[pos] = movedSlot;
            _slotToActivePos[movedSlot] = pos;
        }
        _slotToActivePos[slot] = -1;
    }

    private void ResetFreeSlots()
    {
        _freeCount = _freeSlots.Length;
        for (int i = 0; i < _freeSlots.Length; i++)
        {
            _freeSlots[i] = _freeSlots.Length - 1 - i;
            _slotToActivePos[i] = -1;
        }
    }

    private int FindEviction()
    {
        int candidate = 0;
        float score = float.PositiveInfinity;
        for (int i = 0; i < _activeCount; i++)
        {
            int slot = _activeSlots[i];
            SurfaceCachePatch patch = _patches[slot];
            float value = patch.Confidence - patch.Age * 0.001f;
            if (value < score) { score = value; candidate = slot; }
        }
        return candidate;
    }
}
