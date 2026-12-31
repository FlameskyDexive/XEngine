// validate.py copies this into Editor only in its disposable project.
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Tilemaps.Editor;

/// <summary>Two stacked tiles. Tile zero has red above green, tile one is blue.</summary>
[ExecuteAlways]
public sealed class AtlasProbe : MonoBehaviour
{
    /// <inheritdoc/>
    public override void OnEnable()
    {
        if (GetComponent<TerrainTilemap>() is not { IsDisposed: false } map) return;
        var texture = Texture2D.FromRgbaPixels(
            [255,0,0,255, 0,255,0,255, 0,0,255,255, 0,0,255,255], 1, 4, flipY: true);
        texture.SetTextureFilters(TextureMin.Nearest, TextureMag.Nearest);
        map.Atlas = texture;
        map.Columns = 1;
        map.Rows = 2;
        map.SortingOrder = 5;
        map.SetTile(0, 0, 0);
        map.SetTile(0, -1, 1);
    }
}

/// <summary>Seed a non-default palette and manual cell, then remove this component before saving.</summary>
[ExecuteAlways]
public sealed class PaletteProbe : MonoBehaviour
{
    /// <inheritdoc/>
    public override void OnEnable()
    {
        if (GetComponent<TerrainTilemap>() is not { IsDisposed: false } map) return;
        map.Brushes.Add(new TerrainBrush
        {
            Id = 27, Name = "Shore", Mode = TerrainMode.Single, FirstTile = 4,
            Rules = [new TerrainRule { CompareTo = 3, Required = Neighbours.East,
                Forbidden = Neighbours.South | Neighbours.West, Tile = 103 }]
        });
        map.SetCell(127, 10, 27);
        map.SetCell(128, 10, 3);
        map.SetTile(125, 10, 0);
    }
}

/// <summary>Exercise the real editor brush inside a CLI undo transaction.</summary>
[ExecuteAlways]
public sealed class StrokeProbe : MonoBehaviour
{
    /// <summary>Read by the CLI after the component is added.</summary>
    public string Result = "not run";

    /// <inheritdoc/>
    public override void OnEnable()
    {
        if (Result == "PASS") return;
        if (GetComponent<TerrainTilemap>() is not { IsDisposed: false } map) return;
        var ray = new Ray(new Float3(-0.25f, -1.5f, -4f), new Float3(0, 0, 1));
        if (!TerrainScenePainter.TryCell(map, ray, out int x, out int y) || x != -1 || y != -2)
        {
            Result = "Ray picked the wrong cell";
            return;
        }
        // The sample uses the procedural atlas, so its rendered grid stays 8 × 18.
        // Include an explicit slice edit to check both settings and cells on replay.
        TerrainPainter.ChangeSheet(map, map.Atlas, 4, 9);
        var stroke = new TerrainPainter.Stroke(map);
        map.PaintLine(-2, 2, 2, 2, 2);
        map.SetCell(0, 2, 3);
        stroke.Commit(map);
        Result = "PASS";
    }
}
