# Changelog

All notable changes to `com.xengine.fairygui` will be documented in this file.

## [0.1.1] - Unreleased

- Updated the XGUI dependency to match the Editor's built-in 0.2.0.
- Restored runtime assembly access to the engine's rendering helpers.
- Converted 26 script and folder metadata files to XEngine format, preserving their GUIDs.

## [0.1.0] - 2026-12-17

### Added
- Full port of the FairyGUI runtime (`FairyGUI` namespace) for XEngine from `fairygui/FairyGUI-unity` (MIT, `master@8cc8f21`) as an official optional package (`installByDefault: false`).
- Core display & rendering layer: `ByteBuffer`, `ToolSet`, `EventDispatcher`/`EventContext`/`EventListener`, `NTexture`, `MaterialManager`, `UpdateContext`, `BlendModeUtils`, `VertexBuffer`, `NGraphics`, `DisplayObject`, `Container`, `Image`, `Shape`, `MovieClip`, `Stage`.
- Dual `GLSLPROGRAM` / `SLANGPROGRAM` shaders (`Image.shader`, `Text.shader`, `BMFont.shader`, `BlurFilter.shader`) registered via `FairyShaderLibrary`.
- Text, fonts, input, and animation: package-owned Scribe atlas `DynamicFont` (pixel-grid coverage, SDF-to-coverage, CJK fallback, synthetic italic/bold), AngelCode `BitmapFont`, `TextField`/`RichTextField`/`InputTextField`, `HtmlParser`/`UBBParser`/`RTLSupport`, `TypingEffect` & `Timers` over `XTask`, `GTween`, `StageEngine`, and `NAudioClip`.
- Complete UI framework & binary package loader: `UIPackage` (`.fui` magic `0x46475549`, sync & `XTask` async), `GRoot`, `GComponent`, `GObject`, `GButton`, `GList`, `GTree`, `GComboBox`, `GSlider`, `GProgressBar`, `GScrollBar`, `GLoader`, `GLoader3D`, `Window`, `PopupMenu`, `DragDropManager`, `ScrollPane`, `Controller`, `Relations`, `Gears`, `Transition`, `Gesture/*`, `ColorFilter`, and `BlurFilter`.
- Multi-mode hosting & extensions: `UIPanel` (`ScreenSpaceOverlay` via `FairyOverlayLayer`, `ScreenSpaceCamera` via `StageCamera`, `WorldSpace`), `UIPainter` (`CaptureCamera` offscreen RT), `UIContentScaler`, `GoWrapper`, and optional `FAIRYGUI_SPINE` bridge (`Extensions/Spine/SpineLoader.cs`).
- Editor integration: `FairyGuiPackageImporter` (`.fui` / `*_fui.bytes` → `FairyGuiPackageAsset`), `GameObject/FairyGUI/*` menus, `PackagesWindow`, six custom inspectors, and in-process MCP tools (`runtime_fairygui_*`).
- Six official samples under `Samples~/`: `Basics`, `Bag`, `Transition`, `ScrollPane`, `TreeView`, and `ModalWaiting`.
