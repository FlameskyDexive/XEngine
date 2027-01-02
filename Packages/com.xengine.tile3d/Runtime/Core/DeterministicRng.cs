// This file is part of the XEngine Game Engine (com.xengine.tile3d package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

namespace XEngine.Tile3D;

/// <summary>
/// Deterministic SplitMix64-based pseudorandom generator and stateless 2D cell hash.
/// Safe for reproducible procedural generation across platforms.
/// </summary>
public struct DeterministicRng
{
    private ulong _state;

    public DeterministicRng(int seed)
    {
        _state = (ulong)(uint)seed ^ 0x9E3779B97F4A7C15UL;
    }

    public ulong NextUInt64()
    {
        ulong z = (_state += 0x9E3779B97F4A7C15UL);
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    /// <summary>Returns a float uniformly distributed in [0, 1).</summary>
    public float NextFloat() => (NextUInt64() >> 40) * (1.0f / (1 << 24));

    /// <summary>Returns a float uniformly distributed in [<paramref name="min"/>, <paramref name="max"/>).</summary>
    public float NextRange(float min, float max) => min + (max - min) * NextFloat();

    /// <summary>Returns an integer in [<paramref name="minInclusive"/>, <paramref name="maxExclusive"/>).</summary>
    public int NextInt(int minInclusive, int maxExclusive)
    {
        if (maxExclusive <= minInclusive) return minInclusive;
        ulong span = (ulong)(maxExclusive - minInclusive);
        return minInclusive + (int)(NextUInt64() % span);
    }

    /// <summary>Returns true with the given probability in [0, 1].</summary>
    public bool NextBool(float probability) => NextFloat() < probability;

    /// <summary>Stateless integer hash for grid coordinates and seeds.</summary>
    public static uint Hash2D(int seed, int x, int y)
    {
        unchecked
        {
            uint h = (uint)seed * 0x9E3779B1u;
            h ^= (uint)x * 0x85EBCA77u;
            h = (h << 13) | (h >> 19);
            h *= 0xC2B2AE3Du;
            h ^= (uint)y * 0x27D4EB2Fu;
            h ^= h >> 15;
            h *= 0x2C1B3C6Du;
            h ^= h >> 12;
            return h;
        }
    }

    /// <summary>Stateless float in [0, 1) for a 2D integer lattice coordinate.</summary>
    public static float HashFloat2D(int seed, int x, int y) => (Hash2D(seed, x, y) >> 8) * (1.0f / (1 << 24));
}
