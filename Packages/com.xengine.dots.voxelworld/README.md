# XEngine DOTS Voxel World Demo (`com.xengine.dots.voxelworld`)

Clean-room large-world procedural voxel sandbox and performance stress-test built entirely on the XEngine DOTS architecture (`com.xengine.feature.dots`).

## Highlights

- **Zero GameObjects for terrain, flora, items, or mobs** — pure unmanaged ECS entities in 16 KiB Archetype-Chunks.
- **Unmanaged `VoxelSlabPool` (`Allocator.Persistent`)** — uniform sub-chunk compression (0 B for pure air/stone layers) and O(1) free-list slab recycling.
- **AVX2 SIMD terrain & 5 biomes** — parallel `IJobParallelFor` 2D/3D FBM noise, caves, ores, lakes, and trees.
- **Parallel unmanaged lighting & greedy meshing** — skylight + torchlight BFS, 6-axis greedy quad merging, 4-corner smooth voxel AO, and far-ring LOD1.
- **Dual-backend shaders** — `DotsVoxelTerrain.shader` and `DotsVoxelWater.shader` (`SLANGPROGRAM` for Vulkan/D3D12 + `GLSLPROGRAM` for OpenGL) with procedural 16×16 `Texture2DArray`.
- **Living DOTS ecosystem** — up to `80,000` GPU-instanced flora/torches/items, `4,000` hierarchical `Parent→Child` wandering voxel mobs, DDA block dig/place, falling sand/gravel, and Jitter2 explosion debris physics.

## Standalone Runner Modes (`Build~/Runner`)

- `--mode playable` — Interactive first-person sandbox (`WASD`, Space/fly, mouse look, LMB break, RMB place, `1-9` hotbar, `T` blast, `F1-F3` tier switch, `F4` HUD toggle).
- `--mode benchmark` — Automated Tier 1 (`R=12`), Tier 2 (`R=24`), Tier 3 (`R=32` flythrough), and A/B comparison against classic `com.xengine.voxelworld`.
- `--mode capture` — Automated 1280×720 Vulkan & OpenGL GPU screenshot acceptance suite.
