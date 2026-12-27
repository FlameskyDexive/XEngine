// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Vector;

namespace XEngine.Runtime.Rendering;

/// <summary>
/// A named 2D sorting layer entry registered in Project Settings (Tags &amp; Layers).
/// <see cref="Id"/> is the stable serialized identifier (<c>0</c> is always <c>"Default"</c>),
/// and <see cref="Order"/> is its canonical back-to-front draw rank.
/// </summary>
public struct SortingLayerEntry : IEquatable<SortingLayerEntry>
{
    public int Id;
    public string Name;
    public int Order;

    public SortingLayerEntry(int id, string name, int order)
    {
        Id = id;
        Name = name ?? string.Empty;
        Order = order;
    }

    public readonly bool Equals(SortingLayerEntry other) =>
        Id == other.Id && Order == other.Order && string.Equals(Name, other.Name, StringComparison.Ordinal);

    public override readonly bool Equals(object? obj) => obj is SortingLayerEntry other && Equals(other);

    public override readonly int GetHashCode() => HashCode.Combine(Id, Name, Order);
}

/// <summary>
/// 2D mask interaction mode for <see cref="SpriteRenderer"/> and other 2D renderers.
/// </summary>
public enum SpriteMaskInteraction
{
    /// <summary>Renderer is unaffected by <see cref="SpriteMask"/> components.</summary>
    None = 0,
    /// <summary>Renderer is visible only where an active <see cref="SpriteMask"/> wrote stencil.</summary>
    VisibleInsideMask = 1,
    /// <summary>Renderer is visible only outside active <see cref="SpriteMask"/> regions.</summary>
    VisibleOutsideMask = 2,
}

/// <summary>
/// Explicit 2D / transparent sorting metadata attached to an <see cref="IRenderable"/>.
/// Replaces fragile world-Z translation hacks with deterministic painter's-order keys.
/// </summary>
public readonly struct RenderableSortKey
{
    public readonly bool HasSorting;
    public readonly int SortingLayerOrder;
    public readonly int SortingOrder;
    public readonly int SortingGroupId;
    public readonly int LocalSortingLayerOrder;
    public readonly int LocalSortingOrder;
    /// <summary>
    /// Fine ordering around a <c>(SortingLayerOrder, SortingOrder)</c> boundary for stencil masks:
    /// <c>-1</c> = global mask enter, <c>0</c> = normal renderable,
    /// <c>+1</c> = custom-range mask enter (immediately after back boundary),
    /// <c>+2</c> = custom-range mask exit (immediately after front boundary).
    /// </summary>
    public readonly int MaskSortBias;
    public readonly bool UseGroupSortPosition;
    public readonly Float3 GroupSortPosition;
    /// <summary>
    /// Unity-compatible camera distance bias for transparent sorting: lower (more negative) values
    /// sort closer to the camera so the renderable draws later (on top), while positive values push
    /// it further away (behind). Added directly to linear camera distance / axis depth so large
    /// negative values (e.g. -500) never wrap around past the camera plane.
    /// </summary>
    public readonly float SortingFudge;

    public RenderableSortKey(
        bool hasSorting,
        int sortingLayerOrder,
        int sortingOrder,
        int sortingGroupId = 0,
        int localSortingLayerOrder = 0,
        int localSortingOrder = 0,
        int maskSortBias = 0,
        bool useGroupSortPosition = false,
        Float3 groupSortPosition = default,
        float sortingFudge = 0f)
    {
        HasSorting = hasSorting;
        SortingLayerOrder = sortingLayerOrder;
        SortingOrder = sortingOrder;
        SortingGroupId = sortingGroupId;
        LocalSortingLayerOrder = localSortingLayerOrder;
        LocalSortingOrder = localSortingOrder;
        MaskSortBias = maskSortBias;
        UseGroupSortPosition = useGroupSortPosition;
        GroupSortPosition = groupSortPosition;
        SortingFudge = sortingFudge;
    }

    public static RenderableSortKey None => default;

    public static RenderableSortKey From2D(
        int sortingLayerOrder,
        int sortingOrder,
        int sortingGroupId = 0,
        int localSortingLayerOrder = 0,
        int localSortingOrder = 0,
        int maskSortBias = 0,
        bool useGroupSortPosition = false,
        Float3 groupSortPosition = default,
        float sortingFudge = 0f) =>
        new(
            hasSorting: true,
            sortingLayerOrder: sortingLayerOrder,
            sortingOrder: sortingOrder,
            sortingGroupId: sortingGroupId,
            localSortingLayerOrder: localSortingLayerOrder,
            localSortingOrder: localSortingOrder,
            maskSortBias: maskSortBias,
            useGroupSortPosition: useGroupSortPosition,
            groupSortPosition: groupSortPosition,
            sortingFudge: sortingFudge);

    public RenderableSortKey WithSortingFudge(float sortingFudge) =>
        sortingFudge == SortingFudge
            ? this
            : new(
                hasSorting: HasSorting,
                sortingLayerOrder: SortingLayerOrder,
                sortingOrder: SortingOrder,
                sortingGroupId: SortingGroupId,
                localSortingLayerOrder: LocalSortingLayerOrder,
                localSortingOrder: LocalSortingOrder,
                maskSortBias: MaskSortBias,
                useGroupSortPosition: UseGroupSortPosition,
                groupSortPosition: GroupSortPosition,
                sortingFudge: sortingFudge);
}

/// <summary>
/// Project-wide named 2D sorting layer registry.
/// Layer <c>0</c> is always <c>"Default"</c>. Any unregistered raw integer ID falls back to
/// its own integer value as its order so legacy numeric layer indices continue working seamlessly.
/// </summary>
public static class SortingLayer
{
    public const string DefaultName = "Default";
    public const int DefaultId = 0;

    private static readonly List<SortingLayerEntry> s_layers = [new(DefaultId, DefaultName, 0)];
    private static readonly Dictionary<int, int> s_idToIndex = new() { [DefaultId] = 0 };
    private static readonly Dictionary<string, int> s_nameToIndex = new(StringComparer.OrdinalIgnoreCase) { [DefaultName] = 0 };

    public static IReadOnlyList<SortingLayerEntry> Layers => s_layers;

    public static bool IsValid(int id) => s_idToIndex.ContainsKey(id);

    public static int NameToID(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return DefaultId;
        return s_nameToIndex.TryGetValue(name, out int idx) ? s_layers[idx].Id : DefaultId;
    }

    public static string IDToName(int id) =>
        s_idToIndex.TryGetValue(id, out int idx) ? s_layers[idx].Name : DefaultName;

    /// <summary>
    /// Returns the canonical draw order for a sorting layer ID.
    /// Registered layers resolve to their ordered rank; unregistered non-zero integers pass through
    /// unchanged so direct integer layers remain backwards-compatible.
    /// </summary>
    public static int GetLayerValueFromID(int id) =>
        s_idToIndex.TryGetValue(id, out int idx) ? s_layers[idx].Order : id;

    public static int GetLayerValueFromName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return GetLayerValueFromID(DefaultId);
        return s_nameToIndex.TryGetValue(name, out int idx) ? s_layers[idx].Order : 0;
    }

    /// <summary>
    /// Registers a named sorting layer (or returns the existing layer's ID if already registered).
    /// When <paramref name="id"/> is 0 and <paramref name="name"/> is not <c>"Default"</c>, a
    /// deterministic non-zero ID is generated from the name.
    /// </summary>
    public static int RegisterLayer(string name, int id = 0)
    {
        if (string.IsNullOrWhiteSpace(name))
            return DefaultId;

        if (s_nameToIndex.TryGetValue(name, out int existingIdx))
            return s_layers[existingIdx].Id;

        int resolvedId = string.Equals(name, DefaultName, StringComparison.OrdinalIgnoreCase)
            ? DefaultId
            : (id != 0 ? id : DeriveStableId(name));
        while (resolvedId == DefaultId || s_idToIndex.ContainsKey(resolvedId))
            resolvedId++;

        int order = s_layers.Count;
        var entry = new SortingLayerEntry(resolvedId, name, order);
        s_layers.Add(entry);
        RebuildLookup();
        SyncToTagLayerManager();
        return resolvedId;
    }

    /// <summary>
    /// Replaces the active sorting layer list, guaranteeing that <c>"Default"</c> (<c>Id == 0</c>)
    /// is always present and orders match list indices.
    /// </summary>
    public static void SetLayers(IReadOnlyList<SortingLayerEntry>? entries)
    {
        s_layers.Clear();
        bool hasDefault = false;
        if (entries != null)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                SortingLayerEntry e = entries[i];
                if (string.IsNullOrWhiteSpace(e.Name))
                    continue;
                bool isDefault = string.Equals(e.Name, DefaultName, StringComparison.OrdinalIgnoreCase);
                if (isDefault)
                {
                    if (hasDefault) continue;
                    hasDefault = true;
                    s_layers.Add(new SortingLayerEntry(DefaultId, DefaultName, s_layers.Count));
                }
                else
                {
                    int id = e.Id != 0 ? e.Id : DeriveStableId(e.Name);
                    s_layers.Add(new SortingLayerEntry(id, e.Name, s_layers.Count));
                }
            }
        }

        if (!hasDefault)
            s_layers.Insert(0, new SortingLayerEntry(DefaultId, DefaultName, 0));

        // Normalize canonical Order to match list position (with Default anchored at its list index,
        // or relative to Default when layers sit before Default).
        int defaultIndex = 0;
        for (int i = 0; i < s_layers.Count; i++)
        {
            if (s_layers[i].Id == DefaultId)
            {
                defaultIndex = i;
                break;
            }
        }
        for (int i = 0; i < s_layers.Count; i++)
        {
            SortingLayerEntry e = s_layers[i];
            e.Order = i - defaultIndex;
            s_layers[i] = e;
        }

        RebuildLookup();
        SyncToTagLayerManager();
    }

    /// <summary>Convenience helper registering an ordered list of sorting layer names.</summary>
    public static void SetLayerNames(IReadOnlyList<string> names)
    {
        if (names == null || names.Count == 0)
        {
            ResetDefault();
            return;
        }

        var list = new List<SortingLayerEntry>(names.Count);
        for (int i = 0; i < names.Count; i++)
        {
            string n = names[i];
            if (string.IsNullOrWhiteSpace(n)) continue;
            bool isDef = string.Equals(n, DefaultName, StringComparison.OrdinalIgnoreCase);
            list.Add(new SortingLayerEntry(isDef ? DefaultId : DeriveStableId(n), isDef ? DefaultName : n, i));
        }
        SetLayers(list);
    }

    public static void ResetDefault()
    {
        s_layers.Clear();
        s_layers.Add(new SortingLayerEntry(DefaultId, DefaultName, 0));
        RebuildLookup();
        SyncToTagLayerManager();
    }

    private static void RebuildLookup()
    {
        s_idToIndex.Clear();
        s_nameToIndex.Clear();
        for (int i = 0; i < s_layers.Count; i++)
        {
            SortingLayerEntry e = s_layers[i];
            s_idToIndex[e.Id] = i;
            s_nameToIndex[e.Name] = i;
        }
    }

    private static void SyncToTagLayerManager()
    {
        TagLayerManager.sortingLayers.Clear();
        for (int i = 0; i < s_layers.Count; i++)
            TagLayerManager.sortingLayers.Add(s_layers[i]);
    }

    internal static int DeriveStableId(string name)
    {
        // Deterministic FNV-1a 32-bit hash (never 0).
        unchecked
        {
            uint hash = 2166136261u;
            for (int i = 0; i < name.Length; i++)
            {
                hash ^= char.ToLowerInvariant(name[i]);
                hash *= 16777619u;
            }
            int signed = (int)hash;
            return signed == 0 ? 1 : signed;
        }
    }
}
