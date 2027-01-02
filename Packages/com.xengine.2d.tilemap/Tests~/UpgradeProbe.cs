// The upgrade test adds a type alias for the previous version only.
using XEngine.Runtime;
using XEngine.Tilemaps;
using XEngine.Runtime.TwoD.Tilemap;

[ExecuteAlways, RequireComponent(typeof(Tilemap))]
public sealed class UpgradeProbe : MonoBehaviour
{
    public string Snapshot = "";
    public string LoadedVersion = "";

    public override void OnEnable()
    {
        var map = GetComponent<Tilemap>()!;
        // Read from the loaded assembly. A const in a game script can be inlined.
        LoadedVersion = (string)typeof(TwoDTilemapRuntime).GetField(nameof(TwoDTilemapRuntime.Version))!
            .GetRawConstantValue()!;
        Snapshot = $"{map.CellCount},{map.Columns},{map.Rows},{map.SortingOrder},{map.Brushes.Count}";
        for (int x = -34; x <= 34; x++)
            if (map.GetCell(x, -2) != 0)
                Snapshot += $"|{x},{map.GetCell(x, -2)},{map.GetTileIndex(x, -2)}";
    }
}

[ExecuteAlways, RequireComponent(typeof(Tilemap))]
public sealed class WriteOldLayer : MonoBehaviour
{
    public override void OnEnable()
    {
        var map = GetComponent<Tilemap>()!;
        map.Columns = 13;
        map.Rows = 9;
        map.SortingOrder = -3;
        map.PaintLine(-34, -2, 34, -2, 1);
        map.SetTile(-32, -2, 0);
        map.SetTile(32, -2, 51);
        map.SetCell(0, -2, 0);
    }
}
