// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Threading;
using XEngine;

namespace XEngine.GAS;

/// <summary>
/// Process-wide, thread-safe interning registry for hierarchical dot-separated GameplayTags
/// (e.g. <c>"State.Debuff.Stun"</c>). Maps each canonical tag string to a dense <c>int</c> ID
/// and precomputed ancestor chain so runtime comparisons and hierarchy checks are lock-free and
/// allocation-free. Uses deterministic 64-bit FNV-1a hashing (safe across .NET processes).
/// </summary>
public static class GameplayTagRegistry
{
    public const int InvalidId = 0;

    internal struct Entry
    {
        public string Name;
        public string ShortName;
        public ulong Hash64;
        public int ParentId;
        public int Depth;
        public int[] AncestorIds; // Root -> ... -> Parent (excludes self)
    }

    private static readonly object s_lock = new();
    private static readonly Dictionary<string, int> s_nameToId = new(256, StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<ulong, int> s_hashToId = new(256);

    // Index 0 is reserved for InvalidId. Replaced atomically on resize for lock-free reads.
    private static Entry[] s_entries = CreateInitialEntries();
    private static int s_count = 1;

    private static Entry[] CreateInitialEntries()
    {
        var arr = new Entry[128];
        arr[0] = new Entry
        {
            Name = string.Empty,
            ShortName = string.Empty,
            Hash64 = 0UL,
            ParentId = InvalidId,
            Depth = -1,
            AncestorIds = Array.Empty<int>(),
        };
        return arr;
    }

    public static int RegisteredCount => Volatile.Read(ref s_count) - 1;

    /// <summary>
    /// Computes a deterministic, ASCII case-insensitive 64-bit FNV-1a hash of a canonical tag name.
    /// Stable across processes and platforms.
    /// </summary>
    public static ulong ComputeHash64(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return 0UL;

        const ulong offsetBasis = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;

        ulong hash = offsetBasis;
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (c >= 'A' && c <= 'Z')
                c = (char)(c + ('a' - 'A'));
            hash ^= (byte)c;
            hash *= prime;
            if (c > 0x7F)
            {
                hash ^= (byte)(c >> 8);
                hash *= prime;
            }
        }
        return hash;
    }

    /// <summary>Normalizes whitespace and redundant dots; returns empty string for blank inputs.</summary>
    public static string NormalizeName(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
            return string.Empty;

        ReadOnlySpan<char> span = rawName.AsSpan().Trim();
        int start = 0;
        int end = span.Length - 1;
        while (start <= end && span[start] == '.') start++;
        while (end >= start && span[end] == '.') end--;
        if (start > end)
            return string.Empty;

        span = span.Slice(start, end - start + 1);

        // Fast path: already clean (no whitespace, no consecutive dots).
        bool clean = true;
        for (int i = 0; i < span.Length; i++)
        {
            char c = span[i];
            if (char.IsWhiteSpace(c) || (c == '.' && i > 0 && span[i - 1] == '.'))
            {
                clean = false;
                break;
            }
        }

        if (clean)
            return span.Length == rawName.Length ? rawName : new string(span);

        Span<char> buffer = span.Length <= 256 ? stackalloc char[span.Length] : new char[span.Length];
        int written = 0;
        bool prevDot = false;
        for (int i = 0; i < span.Length; i++)
        {
            char c = span[i];
            if (char.IsWhiteSpace(c))
                continue;
            if (c == '.')
            {
                if (prevDot || written == 0)
                    continue;
                prevDot = true;
                buffer[written++] = '.';
            }
            else
            {
                prevDot = false;
                buffer[written++] = c;
            }
        }

        while (written > 0 && buffer[written - 1] == '.')
            written--;

        return written == 0 ? string.Empty : new string(buffer.Slice(0, written));
    }

    /// <summary>Gets or registers the dense ID for <paramref name="name"/> and all of its ancestors.</summary>
    public static int GetOrRegister(string? name)
    {
        string normalized = NormalizeName(name);
        if (normalized.Length == 0)
            return InvalidId;

        lock (s_lock)
        {
            if (s_nameToId.TryGetValue(normalized, out int existing))
                return existing;

            return RegisterChainLocked(normalized);
        }
    }

    /// <summary>Looks up a previously registered tag without allocating or registering new IDs.</summary>
    public static bool TryGetId(string? name, out int id)
    {
        string normalized = NormalizeName(name);
        if (normalized.Length == 0)
        {
            id = InvalidId;
            return false;
        }

        lock (s_lock)
            return s_nameToId.TryGetValue(normalized, out id);
    }

    /// <summary>Looks up a tag by its deterministic 64-bit FNV-1a hash.</summary>
    public static bool TryGetByHash64(ulong hash64, out GameplayTag tag)
    {
        if (hash64 == 0UL)
        {
            tag = GameplayTag.None;
            return false;
        }

        lock (s_lock)
        {
            if (s_hashToId.TryGetValue(hash64, out int id))
            {
                tag = GameplayTag.FromIdUnsafe(id);
                return true;
            }
        }

        tag = GameplayTag.None;
        return false;
    }

    /// <summary>Pre-registers every entry from a <see cref="GameplayTagRegistryAsset"/>.</summary>
    public static void RegisterFromAsset(GameplayTagRegistryAsset? asset)
    {
        if (asset is null || asset.IsDisposed || asset.Tags == null)
            return;

        for (int i = 0; i < asset.Tags.Count; i++)
        {
            string entry = asset.Tags[i].Name;
            if (!string.IsNullOrWhiteSpace(entry))
                GetOrRegister(entry);
        }
    }

    /// <summary>Appends all currently registered valid tags into <paramref name="results"/>.</summary>
    public static void GetAllRegisteredTags(List<GameplayTag> results)
    {
        if (results == null)
            throw new ArgumentNullException(nameof(results));

        int count = Volatile.Read(ref s_count);
        for (int i = 1; i < count; i++)
            results.Add(GameplayTag.FromIdUnsafe(i));
    }

    private static int RegisterChainLocked(string canonical)
    {
        int lastDot = canonical.LastIndexOf('.');
        int parentId = InvalidId;
        int depth = 0;
        int[] ancestors;
        string shortName;

        if (lastDot > 0)
        {
            string parentName = canonical.Substring(0, lastDot);
            shortName = canonical.Substring(lastDot + 1);
            if (!s_nameToId.TryGetValue(parentName, out parentId))
                parentId = RegisterChainLocked(parentName);

            ref readonly Entry parentEntry = ref s_entries[parentId];
            depth = parentEntry.Depth + 1;
            int parentAncestorCount = parentEntry.AncestorIds.Length;
            ancestors = new int[parentAncestorCount + 1];
            for (int i = 0; i < parentAncestorCount; i++)
                ancestors[i] = parentEntry.AncestorIds[i];
            ancestors[parentAncestorCount] = parentId;
        }
        else
        {
            shortName = canonical;
            ancestors = Array.Empty<int>();
        }

        int id = s_count;
        if (id >= s_entries.Length)
        {
            var grown = new Entry[s_entries.Length * 2];
            Array.Copy(s_entries, grown, s_entries.Length);
            Volatile.Write(ref s_entries, grown);
        }

        ulong hash = ComputeHash64(canonical);
        s_entries[id] = new Entry
        {
            Name = canonical,
            ShortName = shortName,
            Hash64 = hash,
            ParentId = parentId,
            Depth = depth,
            AncestorIds = ancestors,
        };

        s_nameToId[canonical] = id;
        s_hashToId[hash] = id;
        Volatile.Write(ref s_count, id + 1);
        return id;
    }

    [HotPath]
    internal static ref readonly Entry GetEntry(int id)
    {
        Entry[] entries = Volatile.Read(ref s_entries);
        if ((uint)id < (uint)Volatile.Read(ref s_count))
            return ref entries[id];
        return ref entries[0];
    }

    [HotPath]
    internal static string GetName(int id) => GetEntry(id).Name;

    [HotPath]
    internal static string GetShortName(int id) => GetEntry(id).ShortName;

    [HotPath]
    internal static ulong GetHash64(int id) => GetEntry(id).Hash64;

    [HotPath]
    internal static int GetParentId(int id) => GetEntry(id).ParentId;

    [HotPath]
    internal static int GetDepth(int id) => GetEntry(id).Depth;

    [HotPath]
    internal static int[] GetAncestorIds(int id) => GetEntry(id).AncestorIds;

    [HotPath]
    internal static bool HasTag(int tagId, int queryId)
    {
        if (tagId <= InvalidId || queryId <= InvalidId)
            return false;
        if (tagId == queryId)
            return true;

        int[] ancestors = GetEntry(tagId).AncestorIds;
        for (int i = 0; i < ancestors.Length; i++)
        {
            if (ancestors[i] == queryId)
                return true;
        }
        return false;
    }

    [HotPath]
    internal static bool IsDescendantOf(int tagId, int ancestorId)
    {
        if (tagId <= InvalidId || ancestorId <= InvalidId || tagId == ancestorId)
            return false;

        int[] ancestors = GetEntry(tagId).AncestorIds;
        for (int i = 0; i < ancestors.Length; i++)
        {
            if (ancestors[i] == ancestorId)
                return true;
        }
        return false;
    }
}
