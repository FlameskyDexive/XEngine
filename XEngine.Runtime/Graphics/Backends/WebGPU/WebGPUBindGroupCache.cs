// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Runtime.Backends.WebGPU.Native;

namespace XEngine.Runtime.Backends.WebGPU;

/// <summary>
/// Reuse immutable descriptor sets across submissions on one translator.
/// Uniform pages are overwritten in queue order. Their actual range, not
/// the contents of a material, determines whether a binding is reusable.
/// Owned resources invalidate all users before their native ids can be reused.
/// </summary>
internal sealed unsafe class WebGPUBindGroupCache
{
    private const int Ways = 4;
    internal const int Capacity = 512;
    internal const int MaxEntries = 64;
    private struct Slot
    {
        internal nint Group, Layout;
        internal uint Signature, LastUsed;
        internal int Count;
        internal WGPUBindGroupEntry[]? Entries;
    }

    private readonly Slot[] _slots = new Slot[Capacity];
    private readonly Action<nint> _release;
    private uint _clock;
    internal uint Epoch { get; private set; }
    internal int Count { get; private set; }
    internal long Reuses { get; private set; }

    internal WebGPUBindGroupCache(Action<nint> release) => _release = release;

    /// <summary>Every supplied entry must be unchained and device-persistent.
    /// A miss returns a replacement slot for a subsequent successful create.</summary>
    internal nint Lookup(nint layout, ReadOnlySpan<WGPUBindGroupEntry> entries, out int slot, out uint signature)
    {
        // Only the set index uses the hash. Compare the complete binding state
        // before returning a group, including both halves of 64-bit ranges.
        uint hash = unchecked((uint)layout);
        for (int i = 0; i < entries.Length; i++)
        {
            ref readonly var e = ref entries[i];
            uint value = unchecked((uint)(e.buffer | e.textureView | e.sampler) ^ (uint)e.offset ^ (uint)e.size);
            hash = unchecked((hash ^ value) * 16777619u);
        }
        hash ^= hash >> 16;
        hash ^= hash >> 8;
        signature = hash;
        int first = (int)(hash & (Capacity / Ways - 1)) * Ways;
        slot = first;
        uint oldest = 0;
        for (int i = first; i < first + Ways; i++)
        {
            ref var candidate = ref _slots[i];
            if (candidate.Group == 0)
            {
                slot = i;
                oldest = uint.MaxValue;
                continue;
            }
            if (candidate.Layout == layout && candidate.Signature == hash && candidate.Count == entries.Length
                && Matches(candidate.Entries!, entries))
            {
                candidate.LastUsed = unchecked(++_clock);
                Reuses++;
                return candidate.Group;
            }
            uint age = unchecked(_clock - candidate.LastUsed);
            if (age > oldest) { slot = i; oldest = age; }
        }
        return 0;
    }

    private static bool Matches(WGPUBindGroupEntry[] saved, ReadOnlySpan<WGPUBindGroupEntry> entries)
    {
        for (int i = 0; i < entries.Length; i++)
        {
            ref readonly var left = ref saved[i];
            ref readonly var right = ref entries[i];
            if (left.binding != right.binding || left.buffer != right.buffer ||
                left.offset != right.offset || left.size != right.size ||
                left.textureView != right.textureView || left.sampler != right.sampler)
                return false;
        }
        return true;
    }

    internal void Store(int index, uint signature, nint layout, ReadOnlySpan<WGPUBindGroupEntry> entries, nint group)
    {
        ref var slot = ref _slots[index];
        if (slot.Entries == null || slot.Entries.Length < entries.Length)
            slot.Entries = new WGPUBindGroupEntry[entries.Length];
        entries.CopyTo(slot.Entries);
        if (slot.Group != 0) _release(slot.Group);
        else Count++;
        slot.Group = group;
        slot.Layout = layout;
        slot.Count = entries.Length;
        slot.Signature = signature;
        slot.LastUsed = unchecked(++_clock);
    }

    // Invalidate by actual native handle. Some web hosts recycle integer
    // handles immediately, including when changing sampler state in a draw.
    internal void Invalidate(nint handle)
    {
        Epoch = unchecked(Epoch + 1);
        if (Count == 0) return;
        for (int i = 0; i < _slots.Length; i++)
        {
            ref var slot = ref _slots[i];
            if (slot.Group == 0) continue;
            for (int j = 0; j < slot.Count; j++)
            {
                ref readonly var entry = ref slot.Entries![j];
                if (entry.buffer != handle && entry.textureView != handle && entry.sampler != handle) continue;
                _release(slot.Group);
                slot.Group = 0;
                Count--;
                break;
            }
        }
    }

    internal void Clear()
    {
        Epoch = unchecked(Epoch + 1);
        for (int i = 0; i < _slots.Length; i++)
        {
            ref var slot = ref _slots[i];
            if (slot.Group != 0) _release(slot.Group);
            slot = default;
        }
        Count = 0;
    }
}
