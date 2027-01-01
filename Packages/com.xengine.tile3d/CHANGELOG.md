# Changelog

All notable changes to `com.xengine.tile3d` will be documented in this file.

## [0.1.0] - 2027-01-01

### Added
- Clean-room MIT procedural 3D tile world generator (`XEngine.Tile3D`).
- `TileGrid2D`, `DeterministicRng`, and layered `TileLayerPipeline` supporting cross-layer evaluation.
- Generators: `CellularCaveGenerator`, `FbmHeightMaskGenerator`, `ShapeStampGenerator`, `TunnelWalkGenerator`.
- Modifiers: `InvertModifier`, `SmoothModifier`, `MorphologyModifier`, `BorderFrameModifier`, `CombineLayerModifier`, `KeepLargestOrMinIslandsModifier`, `OutlineModifier`.
- `DualGridClassifier` for all 16 dual-grid corner cases and all 16 cardinal 4-neighbor autotile masks.
- `TileMeshBuilder` for chunked extruded 3D meshes with optional coplanar run merging and exposed cliff walls.
- `Tile3DScatterer` for deterministic density-based prop placement.
- `Tile3DWorldBuilder` scene component with live cell painting, dirty-chunk rebuilds, and optional `MeshCollider`.
- Editor creation menu (`GameObject/3D Object/Tile3D World`), custom inspector, sample script, documentation, and xUnit tests.
