// Copy into Assets and add to a separate empty GameObject behind the island.
using XEngine.Runtime;
using XEngine.Tilemaps;

/// <summary>A second layer illustrates independent sorting and cross-chunk water.</summary>
[ExecuteAlways, RequireComponent(typeof(TerrainTilemap))]
public sealed class TerrainSea : MonoBehaviour
{
    /// <inheritdoc/>
    public override void OnEnable()
    {
        var map = GetComponent<TerrainTilemap>();
        if (map is not { IsDisposed: false } || map.CellCount != 0) return;
        map.SortingOrder = -1;
        map.FillRect(-17, -10, 16, 9, 3);
    }
}
