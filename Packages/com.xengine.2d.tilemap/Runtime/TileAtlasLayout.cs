// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

namespace XEngine.Tilemaps;

/// <summary>Stable zero-based tile IDs resolve to physical atlas cells only at sampling time.
/// Empty tables preserve the original row-major format. Replace as a unit, then call Refresh.</summary>
[Serializable]
public sealed class TileAtlasLayout
{
    /// <summary>Physical indices by logical ID, with -1 for a deliberately unassigned slot.</summary>
    public int[] Slots = [];
    /// <summary>Last accepted source fingerprints, in physical order, for editor reimports.</summary>
    public byte[] Fingerprints = [];

    /// <summary>Look up a logical tile ID without changing gameplay metadata or the stored stroke.</summary>
    public int Resolve(int id) => Slots.Length == 0 ? id : (uint)id < (uint)Slots.Length ? Slots[id] : -1;
}
