// Copy into Assets and add this component to an empty GameObject.
using XEngine.Runtime;
using XEngine.Tilemaps;

/// <summary>Paint a starter map once. Remove this helper to keep editing the layer.</summary>
[ExecuteAlways, RequireComponent(typeof(Tilemap), typeof(TilemapRenderer))]
public sealed class TerrainIsland : MonoBehaviour
{
    /// <inheritdoc/>
    public override void OnEnable()
    {
        var map = GetComponent<Tilemap>();
        if (map is not { IsDisposed: false } || map.CellCount != 0) return;
        string[] rows =
        [
            "............................",
            "...ssssss.......ssssssss....",
            "...ssggsssssssssssggggss....",
            "..ssggggsssssssssggggggss...",
            "..sggggggggggggggggwwgggs...",
            "..sgggwwwgggggggggwwwwggs...",
            "..sggwwwwwgggssggggwwgggs...",
            "..sgggwwwgggssssgggggggss...",
            "..ssggggggggs..ssgggggss....",
            "...ssggggggss...sssssss.....",
            "....ssggggss........sssss...",
            ".....ssssss...ssss..ssggs...",
            "..............sggs..sssss...",
            "..............ssss.........."
        ];
        for (int y = 0; y < rows.Length; y++)
            for (int x = 0; x < rows[y].Length; x++)
                map.SetCell(x - 14, 6 - y, rows[y][x] switch { 'g' => 1, 's' => 2, 'w' => 3, _ => 0 });
    }
}
