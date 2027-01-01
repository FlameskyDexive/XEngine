# com.xengine.tile3d

Clean-room MIT procedural 3D tile world generator for XEngine.

- Layered 2D occupancy grid pipeline (`TileLayerPipeline`) with deterministic seeding.
- Built-in generators (cellular caves, FBM noise islands, geometric stamps, tunnel walks) and modifiers (smooth, erode/dilate, invert, border, boolean combine, connected-component island pruning, outline extraction).
- 16-case dual-grid and cardinal 4-neighbor autotile classification (`DualGridClassifier`).
- Chunked extruded 3D mesh generation with optional coplanar strip merging and cliff skirts (`TileMeshBuilder`).
- Deterministic prop scatterer (`Tile3DScatterer`) and live-paintable `Tile3DWorldBuilder` component.

See [Documentation~/index.md](Documentation~/index.md) for usage examples.
