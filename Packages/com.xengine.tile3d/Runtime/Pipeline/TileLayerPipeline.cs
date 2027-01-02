// This file is part of the XEngine Game Engine (com.xengine.tile3d package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

namespace XEngine.Tile3D;

/// <summary>One named layer definition: a generator followed by ordered modifiers.</summary>
public sealed class TileLayerSpec
{
    public string Name { get; set; } = "Layer";
    public bool Enabled { get; set; } = true;
    public int SeedOffset { get; set; }
    public ITileLayerGenerator Generator { get; set; } = new CellularCaveGenerator();
    public List<ITileLayerModifier> Modifiers { get; } = new();
}

/// <summary>
/// Evaluates ordered <see cref="TileLayerSpec"/> definitions and caches their resulting
/// <see cref="TileGrid2D"/> masks so later layers can combine against earlier ones.
/// </summary>
public sealed class TileLayerPipeline
{
    private readonly Dictionary<string, TileGrid2D> _outputs = new(StringComparer.Ordinal);

    public List<TileLayerSpec> Layers { get; } = new();
    public IReadOnlyDictionary<string, TileGrid2D> Outputs => _outputs;

    public TileGrid2D? GetLayer(string name) =>
        _outputs.TryGetValue(name, out TileGrid2D? grid) ? grid : null;

    public void Evaluate(int width, int height, int seed)
    {
        _outputs.Clear();
        for (int i = 0; i < Layers.Count; i++)
        {
            TileLayerSpec spec = Layers[i];
            if (!spec.Enabled) continue;
            int layerSeed = unchecked(seed + spec.SeedOffset + i * 1013);
            TileGrid2D grid = spec.Generator.Generate(width, height, layerSeed);
            for (int m = 0; m < spec.Modifiers.Count; m++)
                spec.Modifiers[m].Apply(grid, unchecked(layerSeed + m * 313), _outputs);
            _outputs[spec.Name] = grid;
        }
    }

    public void SetOverrideLayer(string name, TileGrid2D grid)
    {
        if (string.IsNullOrEmpty(name) || grid == null) return;
        _outputs[name] = grid;
    }

    /// <summary>Creates a clean default archipelago pipeline suitable for quick demos and new worlds.</summary>
    public static TileLayerPipeline CreateDefaultIslandPipeline()
    {
        TileLayerPipeline pipeline = new();
        TileLayerSpec land = new()
        {
            Name = "Land",
            Generator = new FbmHeightMaskGenerator
            {
                Frequency = 0.1f,
                Octaves = 4,
                Threshold = 0.34f,
                RadialIslandFalloff = true,
                FalloffStrength = 0.45f,
            },
        };
        land.Modifiers.Add(new SmoothModifier { Iterations = 2, FillThreshold = 5, ClearThreshold = 3 });
        land.Modifiers.Add(new IslandFilterModifier { MinCells = 8 });
        land.Modifiers.Add(new BorderFrameModifier { Thickness = 1, Solid = false });
        pipeline.Layers.Add(land);

        TileLayerSpec coast = new()
        {
            Name = "Coast",
            Generator = new ShapeStampGenerator { RadiusX = 0f, RadiusY = 0f },
        };
        coast.Modifiers.Add(new CombineLayerModifier { SourceLayerName = "Land", Mode = GridMergeMode.Union });
        coast.Modifiers.Add(new OutlineModifier());
        pipeline.Layers.Add(coast);

        return pipeline;
    }
}
