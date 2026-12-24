# Hierarchy window

The Hierarchy shows the tree of [GameObjects](xref:XEngine.Runtime.GameObject) in the current scene: creating, organizing, renaming, and deleting objects all start here. Menu entry: `Window/General/Hierarchy`.

## Layout

- **Scene title row**: lists the scene name with expand/collapse arrows; in prefab edit mode it becomes a "back → scene name → prefab name" breadcrumb and provides a Save and Exit button.
- **Tool strip**: the "+" button on the left opens the create menu; the right side has the search box (the magnifier icon switches search mode, with an entry next to it that jumps to the search window).
- **Inline columns**: besides the name, each row has **visibility** (eye icon — hides the object only in the scene, without affecting the runtime enabled state) and **pickable** (hand icon — controls click-selection in the Scene view) columns; the column header menu shows/hides them as needed, and supports sorting by name A→Z.

## Creating objects

Three entry points share the same create menu (the same source as the **GameObject** main menu):

- the "+" button on the tool strip;
- **right-clicking empty space** opens the Create menu directly;
- **right-clicking an existing object → Create** parents the new object under it.

Built-in entries include: Empty Object; 3D Object (Cube / Sphere / Cylinder / Plane / Text Mesh / Terrain, etc.); Light (Directional Light / Point Light / Spot Light / Reflection Probe); Effects (Fog Global/Box/Sphere/Cylinder/Cone, Particle System); Audio (Audio Source / Audio Listener); Volume; Camera; UI (Canvas, Text, Button, Slider, etc., provided with the UI package). Feature packages append their own entries (such as AI's NavMesh Surface, terrain, Spine skeletons, etc.).

## Selection and shortcuts

Supports click selection, Ctrl multi-select, Shift range select, and rubber-band selection; double-clicking an object frames it in the Scene view.

| Shortcut | Action |
|---|---|
| Delete | Delete the selection |
| Ctrl+D | Duplicate |
| Ctrl+C / Ctrl+X / Ctrl+V | Copy / Cut / Paste |
| Ctrl+Shift+V | Paste As Child |
| Ctrl+A | Select all |
| F2 | Rename (the context menu's Rename does the same; multi-select renames in batch) |
| Shift+Alt+A | Toggle Active State |

The context menu is grouped as: Cut / Copy / Paste / Paste As Child, Duplicate, Rename, Enable/Disable, Hide/Show in Scene, Picking toggle, Select Children, Delete.

## Useful entries in the object context menu

- **Isolate Selection / Exit Isolation Mode**: temporarily shows only a subtree, making deep structures easier to edit.
- **Move to View / Move View To**: moves the object to the editor camera's position, or moves the camera to the object's position.
- **Properties**: opens the Properties floating window focused on that object (shortcut Alt+P).
- **Tag / Layer submenus**: batch-change the selected objects' tags and layers.
- **Prefab instance operations** (shown when a prefab instance is selected): Select Prefab Asset (locates the asset in Project), Apply Prefab Overrides, Revert to Prefab, Unpack Prefab (keeps nested prefabs), Unpack Completely (unpacks recursively).

## Scene-level operations

Right-click the scene title row: Save Scene / Save Scene As / New Scene, Select All, Hide All / Show All, disable/enable all picking, collapse/expand the scene.

## Search

The search box filters by name, and the magnifier menu switches search mode; search results are only a filtered view and never modify the hierarchy itself. Combined with **Quick Search** (Ctrl+K) you can search globally across Hierarchy / Assets / menus / settings.

## Related pages

- Editing components and properties: [Inspector window](inspector.md)
- The full prefab workflow: [Prefabs and serialization](../guide/prefab.md)
- Scene file format and multi-scene rules: [Scenes and GameObjects](../guide/scene-gameobject.md)
