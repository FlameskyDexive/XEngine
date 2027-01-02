# Tile3D Procedural Grid Documentation

`com.xengine.tile3d` is a standalone, MIT-licensed procedural 3D tile world generator for XEngine. Runtime types live in `XEngine.Tile3D` and editor integrations live in `XEngine.Tile3D.Editor`.

## Quick Start

```csharp
using XEngine.Runtime;
using XEngine.Tile3D;

GameObject go = new("Island");
Tile3DWorldBuilder builder = go.AddComponent<Tile3DWorldBuilder>();
builder.Width = 48;
builder.Height = 48;
builder.CellSize = 1f;
builder.WallHeight = 1.5f;
builder.Seed = 2027;
builder.MergeRuns = true;
builder.Rebuild();
```

## Core Concepts

1. **`TileGrid2D`** — compact row-major boolean occupancy grid with safe bounds checks, 4/8-neighbor counts, cardinal bitmasks (`N=1, E=2, S=4, W=8`), and dual-grid corner bitmasks (`SW=1, SE=2, NW=4, NE=8`).
2. **`TileLayerPipeline`** — evaluates an ordered list of named `TileLayerSpec` entries (each with one `ITileLayerGenerator` and zero or more `ITileLayerModifier` stages). Later layers can combine against earlier cached layers via `CombineLayerModifier`.
3. **`DualGridClassifier`** — maps dual-grid corner masks and 4-neighbor cardinal masks to canonical rotated tile shapes (`0/90/180/270` degrees).
4. **`TileMeshBuilder`** — builds chunked extruded XEngine `Mesh` buffers with world-space tiled UVs, exposed skirt walls, and optional coplanar horizontal run merging.
5. **`Tile3DScatterer`** — deterministically emits world-space prop placements filtered by cell category (interior, shore, corner) with minimum spacing, yaw jitter, and scale jitter.
6. **`Tile3DWorldBuilder`** — attaches chunked `MeshRenderer` (and optional `MeshCollider`) children to a `GameObject` and supports `PaintCell(layer, x, y, value)` + `RebuildDirtyChunks()` for live authoring.
