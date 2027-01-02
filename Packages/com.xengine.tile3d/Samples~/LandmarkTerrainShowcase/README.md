# Landmark Terrain Showcase

Original clean-room MIT diorama sample for `com.xengine.tile3d`, demonstrating:

- Multi-tier layered terrain generated via `TileLayerPipeline` (ocean, dilated golden beach sand, smoothed grass plateau, layered rock cliff walls, raised cobblestone sanctuary terrace, and promenade path).
- Seamless stylized albedo textures stored under `Textures/`:
  - `grass_meadow.png`
  - `cliff_rock.png`
  - `sand_shore.png`
  - `stone_cobble.png`
  - `water_caustics.png`
  - `ruin_masonry.png`
- Original procedural 3D landmarks built in code with zero external meshes:
  - Coastal Watchtower / Lighthouse
  - Waypoint Ruin Arch
  - Sanctuary Crystal Obelisk
- Deterministic prop scattering via `Tile3DScatterer` (multi-tier pine trees and coastal boulders).
