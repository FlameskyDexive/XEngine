# FairyGUI for XEngine (`com.xengine.fairygui`)

`com.xengine.fairygui` brings full FairyGUI runtime parity (`FairyGUI` namespace) to XEngine so projects authored with FairyGUI Editor (`.fui` / `*_fui.bytes` binary packages + texture atlases) run natively across XEngine's OpenGL, Vulkan, and Direct3D 12 backends.

## Installation

`com.xengine.fairygui` is an official optional package (`installByDefault: false`). Install it from the XEngine **Package Manager** (or via `xengine-cli package-install`) or add `"com.xengine.fairygui": "0.1.1"` to your project's `Packages/manifest.json`. This version uses the Editor's built-in XGUI 0.2.0.

## Architecture

- **Display Tree**: `Stage` → `Container` → `DisplayObject` (`Image`, `Shape`, `MovieClip`, `TextField`, `RichTextField`, `InputTextField`, `GoWrapper`).
- **Mesh & Batching**: `NGraphics` builds dynamic meshes via `VertexBuffer` and uploads through XEngine's `Mesh.AssignStreams`, supporting `FairyBatching`, soft/hard rect clipping, dynamic Stencil/ColorMask masks, and `BlendMode`.
- **Textures & Materials**: `NTexture` wraps XEngine `Texture2D` / `RenderTexture` / `Sprite` with rotated atlas UV math and optional separate alpha textures; `MaterialManager` pools per-frame keyword/blend/clip material variants.
- **Shaders**: Dual `GLSLPROGRAM` / `SLANGPROGRAM` shaders (`Image`, `Text`, `BMFont`, `BlurFilter`) registered into `BuiltInAssets` via `FairyShaderLibrary`.
- **Text, Fonts & Input**: Package-owned Scribe atlas (`DynamicFont` with pixel-grid coverage, SDF-to-coverage for large sizes, synthetic italic/bold, automatic CJK fallback), AngelCode `BitmapFont`, HTML/UBB rich text, `TypingEffect` & `Timers` over `XTask`, `GTween`, and `Stage` input/focus/IME/audio.
- **UI Framework & Loader**: Full `UIPackage` binary loader (magic `0x46475549`, v1/v2+, sync and `XTask` async), `GRoot`, `GComponent`, `GObject`, `GButton`, `GList`, `GTree`, `GComboBox`, `GSlider`, `GProgressBar`, `GScrollBar`, `Window`, `PopupMenu`, `ScrollPane`, `Controller`, `Relations`, `Gears`, `Transition`, `ColorFilter`, `BlurFilter`, and `GLoader3D` (with optional `com.xengine.spine` bridge under `FAIRYGUI_SPINE`).
- **Hosting Modes**:
  - `UIPanel` (`RenderMode.ScreenSpaceOverlay` via `FairyOverlayLayer`, `RenderMode.ScreenSpaceCamera` via orthographic `StageCamera`, and `RenderMode.WorldSpace` in 3D scenes).
  - `UIPainter` (offscreen `CaptureCamera` → `RenderTexture` bound onto a 3D `MeshRenderer`).
  - `UIContentScaler` (`ScaleWithScreenSize`, `ConstantPixelSize`, `ConstantPhysicalSize`).
- **Editor & AI Tooling**: `.fui` / `*_fui.bytes` asset importer (`FairyGuiPackageImporter` → `FairyGuiPackageAsset`), `GameObject/FairyGUI/*` menus, `Window/FairyGUI/Packages` (`PackagesWindow`), custom inspectors, and in-process MCP tools (`runtime_fairygui_state`, `runtime_fairygui_tree`, `runtime_fairygui_set_controller`, `runtime_fairygui_play_transition`).

## Samples (`Samples~/`)

Import any of the six official examples from **Package Manager → FairyGUI → Samples**:

- `Samples~/Basics` — Full widget gallery (buttons, rich text, progress bars, sliders, lists, masks, windows).
- `Samples~/Bag` — Inventory window with paged `GList` and selection preview.
- `Samples~/Transition` — Keyframed `Transition` timelines (`BOSS`, `BOSS_SKILL`, `TRAP`, `GoodHit`, `PowerUp`, `PathDemo`).
- `Samples~/ScrollPane` — 1,000-item virtualized `GList`, nested item `ScrollPane`s, drag-and-drop, and `LongPressGesture`.
- `Samples~/TreeView` — Collapsible hierarchical `GTree` / `GTreeNode` viewer.
- `Samples~/ModalWaiting` — Global and window modal waiting overlays driven asynchronously with `XTask`.
