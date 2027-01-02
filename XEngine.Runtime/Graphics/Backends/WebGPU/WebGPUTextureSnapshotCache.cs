// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.RHI;

namespace XEngine.Runtime.Backends.WebGPU;

/// <summary>
/// Bounded translator-local view of recorded texture handles. Only immutable
/// snapshots with all reflected inputs recorded may be reused. Never store
/// global properties, implicit lightmap defaults or GPU bind group resources.
/// The view is borrowed until the next material command. Copy on mutation.
/// </summary>
internal sealed class WebGPUTextureSnapshotCache
{
    private sealed class Entry
    {
        public long Id, Version;
        public ShaderBindingSlot[]? Layout;
        public readonly Dictionary<string, GraphicsTexture> Table = new(StringComparer.Ordinal);
        public bool Complete;
    }

    private readonly Entry?[] _entries = new Entry?[128];

    public Dictionary<string, GraphicsTexture>? Resolve(PropertyState? properties, ShaderBindingSlot[]? slots)
    {
        if (properties is not { SnapshotId: > 0 } || slots is not { Length: >= 2 and <= 32 })
            return null;

        long id = properties.SnapshotId;
        int key = unchecked((int)id + 31 * slots.Length) & (_entries.Length - 1);
        var entry = _entries[key] ??= new Entry();
        if (entry.Id == id && entry.Version == properties.MutationVersion && ReferenceEquals(entry.Layout, slots))
            return entry.Complete ? entry.Table : null;

        entry.Id = id;
        entry.Version = properties.MutationVersion;
        entry.Layout = slots;
        entry.Complete = false;
        entry.Table.Clear();
        foreach (ref readonly var slot in slots.AsSpan())
        {
            if (slot.Kind != ShaderBindingKind.Texture) continue;
            if (slot.Name == "_Lightmap" || !properties.TryGetRecordedTextureHandle(slot.Name, out var recorded))
            {
                entry.Table.Clear();
                return null;
            }
            entry.Table[slot.Name] = recorded!;
        }
        entry.Complete = true;
        return entry.Table;
    }
}
