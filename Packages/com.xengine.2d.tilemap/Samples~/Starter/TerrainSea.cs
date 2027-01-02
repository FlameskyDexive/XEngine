// Copy into Assets and add to a separate empty GameObject behind the island.
using XEngine.Runtime;
using XEngine.Tilemaps;

/// <summary>A second layer illustrates independent sorting and cross-chunk water.</summary>
[ExecuteAlways, RequireComponent(typeof(Tilemap), typeof(TilemapRenderer))]
public sealed class TerrainSea : MonoBehaviour
{
    /// <inheritdoc/>
    public override void OnEnable()
    {
        var map = GetComponent<Tilemap>();
        if (map is not { IsDisposed: false } || map.CellCount != 0) return;
        if (GetComponent<TilemapRenderer>() is { } renderer) renderer.SortingOrder = -1;
        else map.SortingOrder = -1;
        map.FillRect(-17, -10, 16, 9, 3);
    }
}
