# Changelog

## [0.2.1] - 2027-01-02

- Include stable script and assembly definition metadata for read-only npm installations.

## [0.2.0] - 2027-01-02

- Keep tile IDs stable through sheet replacement and re-slicing. Review ambiguous tiles, reimport changes and shared TileSet edits before applying.
- Assign an aligned Obstacle Tilemap for navigation through doors and walls.

- Unified both map implementations into Tilemap, TilemapRenderer and TilemapCollider2D. Tile, AnimatedTile and GameObjectTile support both asset formats.
- Kept Grid in the engine. Install 2D Navigation for weighted pathfinding or install 2D Feature to get both packages.
- Added redirects for saved scenes and tile assets. See the package guide for script renames.

## 0.1.1

- Moved rendering, collision, navigation, importers, editor tools and benchmarks into the optional package. Install or upgrade by replacing the package directory while the editor is closed.
- Retained the 0.1.0 TerrainTilemap component, serialized cell values and brush IDs. Added TerrainTilemapRenderer and TerrainTilemapCollider2D alongside the engine's built-in components.
- Added regression tests for upgrading a saved layer and for using existing Tile, AnimatedTile, GameObjectTile, GridBrush and TilePalette assets.

- Paint different terrains on each atlas edge and corner, sample existing conditions with Alt-click, and mix transitions with 16- and 47-tile layouts.
- Paint terrain rules directly on atlas tiles in any order. Tile Palette supports side, corner and eight-direction matching, duplicate indicators and undo for local brushes and shared TileSets.
- Added shared Grid controls, camera Y sorting, selection-based Animated Tile and terrain creation, and Sprite, Prefab and TileSet drops in Tile Palette.
- Added direct painting, sampling and selection fills for layer collision and shared TileSet movement costs, with undo per stroke.

- Added Tile Palette drag-and-drop for Tile assets and animated sprites with per-cell speeds, shared layer timing and UV-only updates for same-texture frames.
- Added play-mode prefab placement on Terrain Tile and Prefab Tile, with per-cell instance lookup, cleanup on erasure and editor preview sprites.
- Added weighted Tilemap path queries and NavMesh Agent 2D for XY movement, diagonal clearance and automatic replanning.
- Added reusable TileSet assets with terrain brushes, tile metadata, default collision rules and per-tile sorting origins. Use Save as TileSet to share an embedded palette.
- Added Tilemap Renderer Individual mode for sprite interleaving and retained Chunk mode for ground layers. The editor window now appears under Window → 2D → Tile Palette.

- Kept rectangle and polygon patches on their owning physics body. Reuse the one-way contact filter across edits and restore the previous callback on teardown.
- Reduced Box2D shape counts for concave tiles and multiple holes by sharing compatible two-way regions along each chunk row. Preserved valid shallow convex corners to close small gaps between pieces.
- Merged adjacent two-way rectangular frames with independent hole walls within each chunk row. Reused convex hulls and preserved neighbouring contacts when patching gaps.
- Added independent Physics Material 2D and one-way overrides for each solid contour and hole wall. Existing polygons inherit their tile settings.
- Added multiple solid contours, holes and nested islands per terrain or atlas tile. The Inspector supports rectangle drawing and vertex editing. Polygon edits now replace only the affected cells' shapes.
- Added collision rules for terrain IDs and atlas indices, including two slope presets, editable concave polygons, one-way surfaces and per-tile Physics Material 2D overrides.
- Added an optional Terrain Tilemap Collider 2D with per-terrain and fixed tile filters, Scene outlines and Box2D collision. Edits are batched and merged into rectangles within each changed 32×32 chunk.
- Paint and Erase now combine independently with Freehand, Box and Fill in both toolbars. Pick restores the previous combination and leaves the eraser size untouched.
- Added connected erase with a red preview and a single undo step. A multi-tile brush can now fill a connected region with a repeating pattern.
- Middle-drag to pan the Scene, Tile Painter board or palette without switching brushes. Panning cancels pending rectangles.
- Added Box Erase, palette-sized erasers and Shift-drag erasing. Keep the target layer selected when a stroke ends or is cancelled.
- Added Undo and Redo to Tile Painter with shared editor history, separate atlas edits, named strokes, and a macOS Shift+Cmd+Z shortcut over painting surfaces.
- Empty layers now show a texture picker and a large drop target. Reapply detected slices to a single-tile atlas with one click.
- Shared Paint, Box, Pick, Erase and Fill between Scene and Tile Painter with B/U/I/D/G shortcuts.
- Added rectangular stamps, predicted terrain edges, a layer selector and texture drop with grid slicing.
- Added Terrain Tilemap layers, the dockable Tile Painter and a Scene brush with stroke undo.
- Added 47-tile terrain connections, edge and corner modes, manual atlas tiles and custom rules.
- Added three starter terrains, a two-layer island sample and CLI regression tests.
- The package can now be embedded independently with no optional package dependencies.

## [0.1.0] - 2026-08-14

- Added the first-party package scaffold, documentation, and assembly definitions for 2D Tilemap.
- Official optional package (`installByDefault: false`); no longer auto-mounted as a built-in.
