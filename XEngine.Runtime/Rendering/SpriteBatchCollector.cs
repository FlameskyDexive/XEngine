// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Runtime.Resources;

namespace XEngine.Runtime.Rendering;

/// <summary>One sprite instance in the retained 2D collect list.</summary>
public readonly struct SpriteInstanceRecord
{
    public SpriteInstanceRecord(
        int rendererId,
        int sortingLayer,
        int sortingOrder,
        float distance,
        int materialId,
        int atlasId,
        int sortingGroupId = 0,
        int localSortingLayer = 0,
        int localSortingOrder = 0,
        float localDistance = 0f,
        SpriteMaskInteraction maskInteraction = SpriteMaskInteraction.None,
        int layerIndex = 0,
        uint renderingLayerMask = uint.MaxValue)
    {
        RendererId = rendererId;
        SortingLayer = sortingLayer;
        SortingOrder = sortingOrder;
        Distance = distance;
        MaterialId = materialId;
        AtlasId = atlasId;
        SortingGroupId = sortingGroupId;
        LocalSortingLayer = localSortingLayer;
        LocalSortingOrder = localSortingOrder;
        LocalDistance = localDistance;
        MaskInteraction = maskInteraction;
        LayerIndex = layerIndex;
        RenderingLayerMask = renderingLayerMask;
    }

    public int RendererId { get; }
    public int SortingLayer { get; }
    public int SortingOrder { get; }
    public float Distance { get; }
    public int MaterialId { get; }
    public int AtlasId { get; }
    public int SortingGroupId { get; }
    public int LocalSortingLayer { get; }
    public int LocalSortingOrder { get; }
    public float LocalDistance { get; }
    public SpriteMaskInteraction MaskInteraction { get; }
    public int LayerIndex { get; }
    public uint RenderingLayerMask { get; }
    internal int SourceIndex { get; init; }
    internal Dictionary<string, AssetRef<Texture2D>>? SecondaryTextures { get; init; }
}

/// <summary>First incompatible state at each boundary. Total equals the number of additional batches.</summary>
public struct SpriteBatchBreaks
{
    public int Material, Texture, SecondaryTextures, Mask, Layer, RenderingLayers, Sorting;

    internal void Add(in SpriteBatchBreaks value)
    {
        Material += value.Material;
        Texture += value.Texture;
        SecondaryTextures += value.SecondaryTextures;
        Mask += value.Mask;
        Layer += value.Layer;
        RenderingLayers += value.RenderingLayers;
        Sorting += value.Sorting;
    }
}

/// <summary>A run of sorted instances that share material, atlas, and compatible sort/mask state.</summary>
public readonly struct SpriteBatchRange
{
    public SpriteBatchRange(
        int start,
        int count,
        int materialId,
        int atlasId,
        SpriteMaskInteraction maskInteraction = SpriteMaskInteraction.None)
    {
        Start = start;
        Count = count;
        MaterialId = materialId;
        AtlasId = atlasId;
        MaskInteraction = maskInteraction;
    }

    public int Start { get; }
    public int Count { get; }
    public int MaterialId { get; }
    public int AtlasId { get; }
    public SpriteMaskInteraction MaskInteraction { get; }
}

/// <summary>
/// Sorts sprite instances by layer/order/distance/group/stable id, then merges adjacent runs that share
/// pipeline/material/atlas/mask state so transparent order is preserved.
/// </summary>
public sealed class SpriteBatchCollector
{
    // The IComparer overload of Array.Sort creates a Comparison delegate on each call.
    private static readonly Comparison<SpriteInstanceRecord> Compare = CompareSprites;

    private readonly List<SpriteBatchRange> _batches = new();
    private SpriteInstanceRecord[] _sorted = Array.Empty<SpriteInstanceRecord>();
    private int _count;
    private bool _ordered;

    public int InstanceCount => _count;
    public int BatchCount => _batches.Count;
    public SpriteInstanceRecord[] Sorted => _sorted;
    public IReadOnlyList<SpriteBatchRange> Batches => _batches;
    public int AtlasSwitches { get; private set; }
    public SpriteBatchBreaks Breaks { get; private set; }

    public void Begin()
    {
        Array.Clear(_sorted, 0, _count);
        _count = 0;
        _ordered = true;
        Breaks = default;
        AtlasSwitches = 0;
        _batches.Clear();
    }

    public void Add(in SpriteInstanceRecord record)
    {
        if (_count == _sorted.Length)
            Array.Resize(ref _sorted, Math.Max(32, _count * 2));
        if (_ordered && _count > 0 && CompareSprites(_sorted[_count - 1], record) > 0)
            _ordered = false;
        _sorted[_count++] = record;
    }

    public void SortAndBatch() => SortAndBatch(splitBySortOrder: false);

    /// <summary>
    /// Sorts all submitted sprite instances and merges adjacent compatible runs.
    /// When <paramref name="splitBySortOrder"/> is true (mixed scenes containing non-instanced
    /// renderables such as Spine skeletons, SpriteMasks, SortingGroups, or Sliced sprites),
    /// batches also break whenever sorting layer, sorting order, group, or depth plane changes
    /// so external renderables can interleave cleanly in <c>RenderPipeline.SortRenderables</c>.
    /// </summary>
    public void SortAndBatch(bool splitBySortOrder)
    {
        _batches.Clear();
        AtlasSwitches = 0;
        Breaks = default;
        if (_count == 0) return;
        if (!_ordered)
        {
            _sorted.AsSpan(0, _count).Sort(Compare);
            _ordered = true;
        }

        SpriteBatchBreaks breaks = default;
        int start = 0;
        SpriteInstanceRecord first = _sorted[0];
        for (int i = 1; i < _count; i++)
        {
            SpriteInstanceRecord current = _sorted[i];
            // A material change may also switch pages. Count both observations, but
            // report only the first mismatch as the reason for opening a new batch.
            bool switchPage = current.AtlasId != first.AtlasId;
            if (switchPage) AtlasSwitches++;
            if (current.MaterialId != first.MaterialId) breaks.Material++;
            else if (switchPage) breaks.Texture++;
            else if (current.MaskInteraction != first.MaskInteraction) breaks.Mask++;
            else if (current.LayerIndex != first.LayerIndex) breaks.Layer++;
            else if (current.RenderingLayerMask != first.RenderingLayerMask) breaks.RenderingLayers++;
            else if (!SameTextures(current.SecondaryTextures, first.SecondaryTextures)) breaks.SecondaryTextures++;
            else if (splitBySortOrder && (current.SortingLayer != first.SortingLayer
                || current.SortingOrder != first.SortingOrder || current.SortingGroupId != first.SortingGroupId
                || current.Distance != first.Distance
                || (current.SortingGroupId != 0 && (current.LocalSortingLayer != first.LocalSortingLayer
                    || current.LocalSortingOrder != first.LocalSortingOrder || current.LocalDistance != first.LocalDistance))))
                breaks.Sorting++;
            else continue;

            _batches.Add(new SpriteBatchRange(start, i - start, first.MaterialId, first.AtlasId, first.MaskInteraction));
            start = i;
            first = current;
        }

        _batches.Add(new SpriteBatchRange(start, _count - start, first.MaterialId, first.AtlasId, first.MaskInteraction));
        Breaks = breaks;
    }

    private static bool SameTextures(Dictionary<string, AssetRef<Texture2D>>? a,
        Dictionary<string, AssetRef<Texture2D>>? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null || a.Count != b.Count) return false;
        // A custom comparer (e.g. OrdinalIgnoreCase) could alias distinct shader names.
        if (b.Comparer != EqualityComparer<string>.Default && b.Comparer != StringComparer.Ordinal) return false;
        // Dictionary order is not binding order. Compare the exact slot and resource,
        // including unresolved asset IDs, without forcing a load or trusting a hash.
        foreach (var entry in a)
        {
            var texture = entry.Value.ResWeak;
            if (!b.TryGetValue(entry.Key, out var other)
                || !ReferenceEquals(texture, other.ResWeak)
                || entry.Value.AssetID != other.AssetID
                // Pending runtime uploads have neither a ready texture nor a GUID.
                || (texture is null && (entry.Value.IsRuntimeResource || other.IsRuntimeResource))) return false;
        }
        return true;
    }

    private static int CompareSprites(SpriteInstanceRecord x, SpriteInstanceRecord y)
    {
        int c = x.SortingLayer.CompareTo(y.SortingLayer);
        if (c != 0) return c;
        c = x.SortingOrder.CompareTo(y.SortingOrder);
        if (c != 0) return c;
        // Back-to-front painter's order: farther sprites draw before closer ones.
        c = y.Distance.CompareTo(x.Distance);
        if (c != 0) return c;
        c = x.SortingGroupId.CompareTo(y.SortingGroupId);
        if (c != 0) return c;
        if (x.SortingGroupId != 0)
        {
            c = x.LocalSortingLayer.CompareTo(y.LocalSortingLayer);
            if (c != 0) return c;
            c = x.LocalSortingOrder.CompareTo(y.LocalSortingOrder);
            if (c != 0) return c;
            c = y.LocalDistance.CompareTo(x.LocalDistance);
            if (c != 0) return c;
        }
        return x.RendererId.CompareTo(y.RendererId);
    }
}
