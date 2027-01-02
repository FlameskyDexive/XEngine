// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Collections.Generic;

using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;
using XEngine.Tilemaps;

namespace XEngine.Runtime;

/// <summary>
/// Draws a Tilemap in batches or at individual sorting points for sprite interleaving.
/// </summary>
[RequireComponent(typeof(Tilemap))]
[AddComponentMenu("2D/Tilemap Renderer")]
[ComponentIcon("\uf00a")]
public sealed class TilemapRenderer : MonoBehaviour
{
    /// <summary>Optional material override. Defaults to the current sprite material.</summary>
    public AssetRef<Material> Material;
    /// <summary>Sorting layer ID shared with sprites.</summary>
    public int SortingLayer;
    /// <summary>Higher orders appear in front within a layer.</summary>
    public int SortingOrder;

    /// <summary>Sorting layer addressed by name.</summary>
    public string SortingLayerName
    {
        get => XEngine.Runtime.Rendering.SortingLayer.IDToName(SortingLayer);
        set => SortingLayer = XEngine.Runtime.Rendering.SortingLayer.NameToID(value);
    }

    /// <summary>Whether this layer is drawn inside or outside sprite masks.</summary>
    public SpriteMaskInteraction MaskInteraction = SpriteMaskInteraction.None;
    /// <summary>Rendering layers for this map.</summary>
    public RenderingLayerMask RenderingLayers = RenderingLayerMask.Everything;

    /// <summary>Grouping strategy for transparent sorting.</summary>
    public enum Mode
    {
        /// <summary>Batch all cells sharing a texture in a 32 by 32 region.</summary>
        Chunk,
        /// <summary>Sort tiles at their individual origins, batching equal-depth rows for Y sorting.</summary>
        Individual
    }

    /// <summary>Use Individual on layers that interleave with characters.</summary>
    public Mode RenderMode;
    /// <summary>Vertical sorting offset from the bottom edge in cell heights.</summary>
    public float YSortOrigin;

    [System.NonSerialized] internal PropertyState? Properties;
    [System.NonSerialized] internal uint PropertyVersion;

    [System.NonSerialized] private readonly List<Tilemap> _maps = new(1);

    /// <summary>Override material properties for every batch on this layer.</summary>
    public void SetPropertyBlock(MaterialPropertyBlock? properties)
    {
        PropertyVersion++;
        Properties = properties == null || properties.IsEmpty
            ? null
            : TileRendering.CopyProperties(properties);
    }

    /// <summary>Copy this layer’s property overrides.</summary>
    public void GetPropertyBlock(MaterialPropertyBlock properties)
    {
        System.ArgumentNullException.ThrowIfNull(properties);
        TileRendering.CopyFrom(properties, Properties);
    }

    /// <summary>Whether this layer has property overrides.</summary>
    public bool HasPropertyBlock() => Properties != null && !Properties.IsEmpty;

    /// <summary>Number of occupied chunks, independent of material and sorting splits.</summary>
    public int ChunkMeshCount => GetComponent<Tilemap>()?.ChunkCount ?? 0;

    /// <summary>First mesh in a chunk, or null before a rebuild.</summary>
    public Mesh? GetChunkMesh(int chunkX, int chunkY) => GetComponent<Tilemap>()?.FirstMesh(chunkX, chunkY);

    /// <summary>Number of quads across all batches belonging to a chunk.</summary>
    public int GetChunkQuadCount(int chunkX, int chunkY) => GetComponent<Tilemap>()?.QuadCount(chunkX, chunkY) ?? 0;

    /// <summary>Rebuild changed geometry without submitting draw calls.</summary>
    public void RebuildDirtyChunks()
    {
        GameObject.GetComponents(_maps);
        if (_maps.Count != 0) _maps[0].PrepareChunks(this, null, null);
    }

    /// <inheritdoc/>
    [HotPath]
    public override void OnRenderCollect(Camera camera, List<IRenderable> renderables, List<IRenderableLight> lights)
    {
        GameObject.GetComponents(_maps);
        if (_maps.Count != 0 && _maps[0] is { Enabled: true } map)
            map.PrepareChunks(this, camera, renderables);
    }
}
