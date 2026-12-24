# FairyGUI

`com.xengine.fairygui` is an official optional package that brings a complete FairyGUI
runtime (the `FairyGUI` namespace) to the engine: UI projects made with FairyGUI Editor
(`.fui` / `*_fui.bytes` binary bundles + texture atlases) can be loaded directly and run
natively on the engine's OpenGL, Vulkan, and Direct3D 12 backends. The package ships with
the editor and stays unmounted in the Package Manager until installed (see
[Package Overview](../packages/index.md)).

It hard-depends on [XGUI](ui-xgui.md) (`com.xengine.xgui`), which is brought in at
install time.

## Project Import and Loading

- The editor importer (`FairyGuiPackageImporter`) imports `.fui` / `*_fui.bytes` files as
  UI package assets; the `Window/FairyGUI/Packages` window manages loaded packages.
- The `UIPackage` binary loader fully supports the v1/v2+ formats, offering both
  synchronous loading and asynchronous loading based on [XTask](../scripting/xtask.md).
- The `GameObject/FairyGUI/` menu creates host components in one click; in-editor MCP tools
  (`runtime_fairygui_state` / `runtime_fairygui_tree` / `runtime_fairygui_set_controller`
  / `runtime_fairygui_play_transition`) inspect the display tree, switch controllers, and
  play transitions in a running editor.

## Display Tree and Rendering

The display tree is `Stage` → `Container` → `DisplayObject` (`Image`, `Shape`, `MovieClip`,
`TextField`, `RichTextField`, `InputTextField`, `GoWrapper`). The rendering layer:

- `NGraphics` builds meshes dynamically and uploads them through the engine's mesh stream,
  supporting `FairyBatching`, soft/hard rectangle clipping, dynamic templates (stencil) /
  color masks, and blend modes.
- `NTexture` wraps engine `Texture2D` / `RenderTexture` / `Sprite`, handling rotated atlas
  UVs and optional separate alpha textures; the material manager pools
  keyword/blend/clipping material variants per frame.
- The built-in `Image`, `Text`, `BMFont`, and `BlurFilter` shaders are registered into the
  engine's built-in assets with dual GLSL and Slang sources.

## Text, Fonts, and Input

- The package ships a dynamic font atlas: pixel raster alignment, SDF override for large
  font sizes, synthetic bold/italic, and automatic fallback for CJK characters such as
  Chinese; AngelCode bitmap fonts are also supported.
- HTML/UBB rich text, the `TypingEffect` typewriter effect, and timers are all driven by
  XTask.
- `Stage` handles input, focus, the input method editor (IME), and audio cues uniformly.

## UI Framework Components

Runtime components align with the original API: `GRoot`, `GComponent`, `GObject`, `GButton`,
`GList`, `GTree`, `GComboBox`, `GSlider`, `GProgressBar`, `GScrollBar`, `Window`,
`PopupMenu`, `ScrollPane`, plus `Controller`, `Relations`, `Gears`, `Transition` keyframe
timelines, `GTween` tweens, `ColorFilter` / `BlurFilter` filters, and `GLoader3D`. When the
Spine package is installed, `GLoader3D` can load Spine skeletal animations through the
`FAIRYGUI_SPINE` bridge (see [Animation System](animation.md)).

## Hosting

| Component | Usage |
|---|---|
| `UIPanel` | Screen overlay (via `FairyOverlayLayer`), screen camera space (via an orthographic `StageCamera`), or placed directly in the 3D world |
| `UIPainter` | Captured by an offscreen camera into a RenderTexture, bound to a 3D `MeshRenderer`'s material (e.g. an in-model screen) |
| `UIContentScaler` | ScaleWithScreenSize / ConstantPixelSize / ConstantPhysicalSize scaling |

## Official example projects

Package Manager → **FairyGUI** → built-in samples page provides six samples covering a
complete component gallery (Basics), a paged inventory list (Bag), keyframe transition
timelines (Transition), a thousand-item virtualized list with gestures (ScrollPane), a
collapsible tree view (TreeView), and XTask-async-driven global/window-level modal waiting
(ModalWaiting).

## Choosing Between the UI Layers

The three UI stacks are not mutually exclusive: XGUI suits assembling GameObject UI directly
in a scene; XUI suits textual, offline-verifiable UI projects produced in bulk by agents
(see [XUI](ui-xui.md)); the FairyGUI package serves teams with existing FairyGUI Editor
workflows, reusing their editor artifacts and component semantics. All three share the same
input and rendering foundation.
