// Copy to Assets in a test project. Run with validate.py.
using System;
using System.Collections.Generic;
using XEngine.Runtime;
using XEngine.Tilemaps;

/// <summary>Runtime regression probe for the installed package.</summary>
[RequireComponent(typeof(TerrainTilemap))]
public sealed class TerrainChecks : MonoBehaviour
{
    /// <summary>Read by the CLI to distinguish a test failure from a script that did not run.</summary>
    public string Result = "not run";

    /// <inheritdoc/>
    public override void Start()
    {
        var map = GetComponent<TerrainTilemap>()!;
        try
        {
            Check(map);
            Result = "PASS";
        }
        catch (Exception e) { Result = e.ToString(); }
        finally { map.Clear(); }
    }

    private static void Check(TerrainTilemap map)
    {
        Expect(map.CellCount == 3 && map.GetCell(127, 10) == 27 && map.GetTileIndex(127, 10) == 103,
            "saved palette and neighbour rule");
        Expect(map.GetTileIndex(125, 10) == 0, "saved manual tile");
        map.SetCell(128, 10, 0);
        Expect(map.GetTileIndex(127, 10) == 4, "saved fallback");
        map.Clear();
        var cases = new HashSet<int>();
        (int x, int y)[] offsets = [(0,1), (1,0), (0,-1), (-1,0), (1,1), (1,-1), (-1,-1), (-1,1)];
        map.SetCell(-1, 31, 1);
        for (int raw = 0; raw <= 255; raw++)
        {
            for (int d = 0; d < 8; d++)
                map.SetCell(-1 + offsets[d].x, 31 + offsets[d].y, (raw & (1 << d)) == 0 ? 0 : 1);
            var mask = (Neighbours)raw;
            Expect(map.Connections(-1, 31, 1) == mask, "direction " + raw);
            int canonical = raw & 15;
            if ((raw & 19) == 19) canonical |= 16;
            if ((raw & 38) == 38) canonical |= 32;
            if ((raw & 76) == 76) canonical |= 64;
            if ((raw & 137) == 137) canonical |= 128;
            int index = map.GetTileIndex(-1, 31);
            Expect(index == TerrainBrush.Offset(TerrainMode.SidesAndCorners, (Neighbours)canonical), "gating");
            Expect(index is >= 0 and < 47, "index range");
            cases.Add(index);
            Expect(TerrainBrush.Offset(TerrainMode.Sides, mask) == (raw & 15), "sides");
            Expect(TerrainBrush.Offset(TerrainMode.Corners, mask) == raw >> 4, "corners");
        }
        Expect(cases.Count == 47, "47 shapes");
        int solid = map.GetTileIndex(-1, 31);
        map.SetCell(0, 32, 0);
        Expect(map.GetTileIndex(-1, 31) != solid, "concave corner across four chunks");
        map.SetCell(0, 32, 1);
        Expect(map.GetTileIndex(-1, 31) == solid, "repair");
        map.SetCell(0, 31, 2);
        var primary = new TerrainRule { Required = Neighbours.East, Forbidden = Neighbours.West, CompareTo = 2, Tile = 7 };
        map.Brushes[0].Rules.Add(primary);
        map.Brushes[0].Rules.Add(new TerrainRule { Tile = 12, Variants = 4 });
        Expect(map.GetTileIndex(-1, 31) == 7, "other terrain and first-match priority");
        map.SetCell(-2, 31, 2);
        int variant = map.GetTileIndex(-1, 31);
        Expect(variant >= 12 && variant < 16 && map.GetTileIndex(-1, 31) == variant, "stable variant");
        map.SetTile(-1, 31, 0);
        Expect(map.GetTileIndex(-1, 31) == 0, "manual tile zero");
        map.Brushes[0].Rules.Clear();
        map.Clear();
        map.PaintLine(-3, 0, 0, 3, 1);
        map.PaintLine(0, 3, 3, 0, 1);
        map.PaintLine(3, 0, 0, -3, 1);
        map.PaintLine(0, -3, -3, 0, 1);
        Expect(map.FloodFill(0, 0, 3, 64), "closed diagonal path");
        int count = map.CellCount;
        Expect(!map.FloodFill(10, 10, 3, 64) && map.CellCount == count, "abort open fill");
        map.FillRect(2, 2, -2, -2, 2);
        Expect(map.GetCell(-2, -2) == 2 && map.GetCell(2, 2) == 2, "reverse drag");
        map.Clear();
        Expect(map.CellCount == 0 && map.GetTileIndex(0, 0) == -1, "clear");
    }

    private static void Expect(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
