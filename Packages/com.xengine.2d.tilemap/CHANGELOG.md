# Changelog

## Unreleased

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
