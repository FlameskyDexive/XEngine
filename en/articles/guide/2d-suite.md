# 2D Suite

XEngine's 2D capability has two layers: the **runtime core** (Sprite, renderers, pixel
perfect camera, 2D physics, skeletal deformation) is built into the engine Runtime and is
always available; **workflow packages** (animation, tiles, shapes, importers, pixel perfect
tooling) are provided as the `com.xengine.2d.*` package family and can be installed on
demand. The official meta-package `com.xengine.feature.2d` installs all optional
sub-packages at once (see [Package Overview](../packages/index.md)).

## Runtime Core

- [SpriteRenderer](xref:XEngine.Runtime.SpriteRenderer): draws a
  [Sprite](xref:XEngine.Runtime.Resources.Sprite) on the XY plane. Draw modes Simple /
  Sliced / Tiled (`DrawMode` + `Size` define the drawing rectangle), with `FlipX` /
  `FlipY`, sorting layers (`SortingLayer` / `SortingOrder`), mask interaction with
  [SpriteMask](xref:XEngine.Runtime.SpriteMask), and per-instance overrides at the material
  property block (`MaterialPropertyBlock`) level.
- [SpriteAtlas](xref:XEngine.Runtime.Resources.SpriteAtlas): atlas packing and per-atlas
  rendering to reduce draw calls.
- [PixelPerfectCamera](xref:XEngine.Runtime.PixelPerfectCamera): the runtime core of the
  pixel perfect camera (cropping, scaling alignment).
- [Physics2D](xref:XEngine.Runtime.Physics2D): the built-in 2D physics world; see
  [Physics System](physics.md).
- The `Animation2D` family (`SpriteSkin` / `Bone2D` / `SpriteLibrary` / `SpriteResolver` /
  flipbook animation): sprite skeletal deformation and skin swapping, driven directly by
  the animation state machine and clips; see [Animation System](animation.md).

The sections below are organized by package; each package can be installed and upgraded
independently, or installed together via `com.xengine.feature.2d`.

## 2D Sprite and 2D Common (Built-in)

`com.xengine.2d.sprite` and `com.xengine.2d.common` are mounted automatically with the
editor: the former provides the sprite atlas workflow, SpriteRenderer draw modes,
retained-mode batching, and Sorting Groups; the latter is the shared library of 2D types,
sorting, and utilities, depended on by Sprite, Tilemap, and Pixel Perfect. The runtime core
remains in the engine Runtime; these two packages add the workflow layer on top.

## 2D Animation (Optional)

`com.xengine.2d.animation` provides full editing support for the skeletal deformation
workflow: `SpriteSkin` skinning, `Bone2D` bone hierarchies, `SpriteLibrary` skin-swap
categories, IK (inverse kinematics) solving, and Sprite object reference tracks that can
reference sprite objects on the timeline. After installing the package, bind bones to a
sprite, paint weights, and drive the bones with ordinary animation clips.

## 2D Tilemap and Tilemap Addons (Optional)

`com.xengine.2d.tilemap`: the `Grid`, `Tilemap` tile layers, the `TilemapRenderer`,
palette painting tools, and sparse chunk rendering—large maps generate render data only
for regions that have tiles. The companion `com.xengine.2d.tilemap.extras` provides
advanced tiles and brushes: `RuleTile` (adjacency rules pick sprites automatically),
`AnimatedTile` (multi-frame animated tiles), `WeightedRandomTile` (weighted random
variants), `GameObjectTile` (places prefabs), and extra brushes.

## 2D Shape Sprite (Optional)

`com.xengine.2d.spriteshape` generates 2D shapes from splines:

- `SpriteShapeController` holds an open or closed `SpriteShapePoint` spline;
- `SpriteShapeProfile` maps tangent angle ranges to fill/edge/corner sprite ids;
- `Bake()` triangulates and fills closed splines (cached by content hash) and generates
  CPU edge strips and optional corners per the profile; open splines skip the fill and
  bake only edges;
- `BakeCollider()` copies the spline onto a `PolygonCollider2D` on the same GameObject, so
  terrain, vines, and boundary walls come out in one go (works with the
  [Physics System](physics.md)).

## 2D Pixel Perfect (Optional)

`com.xengine.2d.pixel-perfect` provides the pixel perfect workflow around the runtime's
`PixelPerfectCamera`: camera cropping scaled at integer multiples, stretch-fill when the
window is not an integer multiple, sprite grid snapping, and zoomed preview. `Screen`'s
`scale-mode="pixel"` (see [XUI](ui-xui.md)) and `GameCanvas.PixelPerfect` (see
[XGUI](ui-xgui.md)) use the same integer pixel constraints on the UI side, keeping pixel
art sharp across the whole chain from camera to UI.

## Aseprite Importer (Optional)

`com.xengine.2d.aseprite` imports Aseprite files: it reads layers, cels, tags, slices,
tilesets, and tilemaps. The engine importer outputs a packed `Texture2D` and one `Sprite`
per frame (skipping empty frames); tags plug directly into animation clips—pixel animation
moves from Aseprite into the engine with zero manual hauling.

## PSD Importer (Optional)

`com.xengine.2d.psdimporter` imports Photoshop documents (`.psd` / `.psb`):

- The **primary asset** is the flattened composite image (`Texture2D`), matching what the
  design software shows;
- **Sub-assets** are one `Sprite` per pixel layer, packed into a single atlas and named by
  "group path/layer name" (e.g. `header/title`), so same-named layers in different groups
  do not collide;
- Hidden layers are imported as well and keep their visibility flag; consumers decide its
  semantics.

The parser is ported from an MIT-licensed open source PSD parsing plugin (pure C#, no
native code) and is linked into the offline Host tool—PSD layer trees and pixels can be
parsed without launching the editor. Known boundaries: text layers are imported as pixels
(text engine data is not parsed); no automatic character rigging; blend mode information
is preserved but no cross-layer compositing is performed (the composite takes the flattened
result straight from the file).

A shortcut that connects to UI: `xengine-cli xui-from-psd` converts layered design files
directly into [`.xui` screens](ui-xui.md) by layer naming convention—`btn_*` groups
generate buttons, `txt_*` generates text, `input_*` generates input fields, `img_*` and
unprefixed pixel layers generate images, and unprefixed groups generate containers.

## 2D Tooling (Optional)

`com.xengine.2d.tooling` aggregates the shared 2D editor windows, Inspectors, and palette
tools; once the 2D sub-packages are installed, its windows are the entry point that glues
the editing experiences of the packages above together.

## Installation Advice

For a new 2D or hybrid project, install `com.xengine.feature.2d` directly; when only
individual capabilities are needed (e.g. only Aseprite import), install packages
independently. The built-in 2D Sprite / Common are always present, and installing any
package never replaces the runtime core.
