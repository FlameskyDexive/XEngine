# Scene view

The Scene view is the editing workbench for the 3D scene: navigate the scene, select objects, place objects with the transform tools, and preview lighting and Gizmos here. Menu entry: `Window/General/Scene` (shortcut group Scene).

## View navigation

| Action | How |
|---|---|
| Orbit | Hold Alt + drag with the left mouse button to rotate around the current pivot point |
| Dolly | Alt + drag with the right mouse button to move in and out; the scroll wheel dollies forward/back at any time |
| Pan | Hold and drag the middle mouse button |
| Fly | Hold the right mouse button for mouse look, move with WASD, Shift to speed up; while flying, the scroll wheel adjusts fly speed, E or Space moves up, Q moves down |

Focusing and alignment:

- **F** frames the camera on the current selection (works for empty objects, cameras, and lights alike).
- **Shift+F** enables frame lock: as long as the object stays selected, the camera keeps following it; any camera navigation (orbit/fly, etc.) breaks the lock.
- **Ctrl+Shift+F** aligns the selected object to the current view (Align With View).
- The top-right corner of the viewport has an **orientation cube**: clicking its faces snaps to orthographic views such as Right / Top / Front / Left / Bottom; clicking the center restores the Free view.
- Clicking **2D** switches to orthographic, axis-aligned 2D mode, which shares the scene content with the 3D perspective mode.

## Transform tools and Gizmos

The tool strip overlaid at the top (Tool Settings) provides:

- **W / E / R / T** switch between the Move (Translate), Rotate, Scale, and Universal tools; once an object is selected, the matching transform Gizmo appears in the viewport.
- **Handle Pivot**: Center (around the selection's center) or Pivot (around the active object's pivot).
- **Handle Orientation**: Global (aligned to world axes) or Local (aligned to the object's rotation).
- Hold **Ctrl** while dragging a Gizmo for grid snapping; you can also enable persistent snapping in the Grid and Snap Settings dialog (move increment defaults to 0.25, rotation to 15°, scale to 1).
- The **Gizmos** dropdown controls Gizmo visibility: selection outlines, 3D icons and icon size, plus per-component toggles for the Gizmos each component draws; the FX menu on the tool strip decides whether the Scene view applies image post-processing effects, and the Scene lighting / Audio toggles respectively control real-time lighting in the editing view and scene audio while not playing.

## Draw modes

The draw mode menu at the top left switches between:

- **Shaded** — the default shaded view;
- **Wireframe** / **Shaded Wireframe** — wireframe, and shaded plus wireframe;
- **Unlit** — a flat-color view without lighting;
- **Debug** — a set of debug draw modes (use the debug button on the right to pick one).

## Grid and overlays

The Scene view's information floats over the viewport as **overlays**; they can be dragged to regroup, and toggled as a whole from the tool strip's Overlays menu:

- **Grid**: the scene grid. The Grid Settings dialog adjusts grid size (linked across all three axes), opacity, grid plane position and rotation (Copy from Active Object aligns the grid to the selected object in one click), and can restore it to the world origin.
- **Camera preview**: a small window rendered from the tagged Main Camera's viewpoint (or the first camera in the scene); it can be resized and can optionally match the Game view aspect ratio.

## Selection and picking

- Click to pick an object; **consecutive clicks at the same spot cycle** through overlapping objects (click cycling).
- Holding the left button and dragging out a **rubber-band rectangle** selects multiple objects at once; the click that finishes the rectangle does not trigger picking again.
- Once selected, objects can be edited in the Inspector and are highlighted in sync in the Hierarchy (both share the same Selection).

## Drag and drop and in-scene creation

- Dragging an asset from the Project window into the Scene viewport creates an object according to the asset type (models, prefabs, etc.); dropping it onto an object also supports interactions such as reference assignment.
- The Scene view shares selection state with the Hierarchy; delete, duplicate, and similar operations use the same shortcuts as the Hierarchy (Delete, Ctrl+D, Ctrl+C / Ctrl+V).

## Related pages

- The full workflow for transform tools and object creation: [Hierarchy window](hierarchy.md)
- Gizmos, debug drawing, and rendering troubleshooting: `Window/Analysis/Rendering Debugger` (see the [Editor overview](overview.md))
- Lighting, skybox, and other environment settings: [Lighting window](lighting-window.md)
