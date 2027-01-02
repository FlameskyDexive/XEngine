# 2D Feature

In Package Manager, choose **2D Feature** and click **Install**. The single manifest entry
`com.xengine.feature.2d` installs Tilemap, 2D Navigation, Tilemap Extras, Animation, 2D Combat, 2D Encounters, Progression, 2D Levels, SpriteShape,
Pixel Perfect, the PSD and Aseprite importers, 2D Tooling, Common and Sprite.

## Play Beacon Keep

Select **2D Feature → Samples → Beacon Keep → Import**. Open `Assets/Samples/2D Feature/Beacon Keep/Scenes/BeaconWorld.scene` and press **Play**. Click terrain or a landmark to travel, right click to stop and use **Map** to see the full valley. Visit the village for extra health, the tower for faster map travel and the shrine for faster dungeon movement. **Dungeon** guides the fox across the bridges to the keep. Use **Map** inside the dungeon to return to the gate. This route does not load or write saves.

Open `BeaconKeepDemo.scene` for an automatic dungeon run without saving. Move or attack to take control of the fox swordsman. All four characters share one 25-pose sprite sheet in `Resources/BeaconKeep/Actors.png`.

For manual play, open `BeaconKeep.scene` (side view, slot 0) or `BeaconKeepTopDown.scene` (top-down, slot 1). Walk up to the chest, run across the wooden bridge, land on the altar and approach the gate. You can also click the objects directly. In top-down mode, click a diamond. Left click to slash, hold to move and right click to shoot. Use the jump button or middle mouse button to leap through platforms in side view. See the [controls and save settings](../Samples~/BeaconKeep/README.md).

If you previously imported the standalone version, use the existing copy or move it out of Assets before importing again. Both versions use the same script assembly and scene GUIDs.

## Included packages

- **2D Combat** adds attack windows to GAS timelines. Install the Blade and Spark sample from 2D Combat to try both movement modes.
- **2D Encounters** supplies enemy perception, NodePlay combat tasks, navigation and wave directors. Import Twin Arenas from 2D Encounters to play the bridge and courtyard encounters.
- **2D Levels** connects rooms, goals and checkpoints with **Progression** inventory, equipment, skills and local save slots.
- **Grid** is built into the engine and works without the feature.
- **Tilemap** includes Tile Palette, TileSet, terrain rules, rendering and 2D collision.
- **2D Navigation** provides weighted grid pathfinding. Use a NavigationGrid2D for an invisible
  grid, or drag a Tilemap into the Grid field of a NavMesh Agent 2D to read its TileSet costs.

You can also install Tilemap and 2D Navigation individually. Neither requires the other.
Common and Sprite are available by default.
