// This file is part of the XEngine Game Engine (com.xengine.tile3d package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Collections.Generic;
using XEngine.Runtime;

namespace XEngine.Tile3D.Samples;

/// <summary>
/// Standalone sample demonstrating a seeded procedural island built from code alone,
/// plus deterministic prop scatter coordinates on interior landmass cells.
/// </summary>
public sealed class ProceduralIslandDriver : MonoBehaviour
{
    public int Width { get; set; } = 48;
    public int Height { get; set; } = 48;
    public int Seed { get; set; } = 1337;

    public List<TilePlacementEntry> LastPropPlacements { get; private set; } = new();

    public override void Start() => GenerateWorld(Seed);

    public void GenerateWorld(int seed)
    {
        if (GameObject is null) return;
        Seed = seed;

        Tile3DWorldBuilder builder = GameObject.GetComponent<Tile3DWorldBuilder>()
            ?? GameObject.AddComponent<Tile3DWorldBuilder>();
        builder.Width = Width;
        builder.Height = Height;
        builder.Seed = seed;
        builder.CellSize = 1f;
        builder.WallHeight = 1.5f;
        builder.MergeRuns = true;
        builder.Pipeline = TileLayerPipeline.CreateDefaultIslandPipeline();
        builder.Rebuild();

        TileGrid2D? land = builder.GetPrimaryGrid();
        if (land != null)
        {
            TileScatterOptions scatter = TileScatterOptions.Default;
            scatter.SurfaceY = builder.BaseY + builder.WallHeight;
            scatter.Density = 0.18f;
            LastPropPlacements = Tile3DScatterer.Generate(land, seed + 42, in scatter);
        }
    }
}
