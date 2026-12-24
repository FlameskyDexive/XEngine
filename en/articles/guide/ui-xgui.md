# XGUI (Built-in UI)

XGUI is the engine's first-party retained-mode UI package (`com.xengine.xgui`): UI exists
as a tree of GameObjects + components, sharing the same object model as scenes, prefabs,
and animation. Runtime types live in [API Reference · XEngine.Runtime.UI](xref:XEngine.Runtime.UI);
the host engine side retains [RectTransform](xref:XEngine.Vector.RectTransform),
[GameCanvas](xref:XEngine.Runtime.GameCanvas), and platform input.

## Layering: Host and Package

The engine host is responsible for the Canvas container, [CanvasRenderer](xref:XEngine.Runtime.UI.CanvasRenderer)
mesh submission, and platform input; the package owns Graphic, layout, events, and controls.
New code uses the package-side type names such as `Graphic`, `Image`, `Text`, and `Button`;
legacy Runtime compatibility components (such as `UIImage`, `TextComponent`) remain
deserializable and are bridged to the package types via type redirection.

## Canvas and Scaling

- **Canvas**: overlay Canvases lay out at the design resolution and scale with the window;
  camera-space and world-space Canvases are used for UI in 3D scenes. 90°/270° screen
  rotation swaps width and height so Scale With Screen Size correctly re-flows portrait
  layouts.
- **CanvasScaler**: three scaling modes—Constant Pixel Size, Scale With Screen Size
  (adapts to a reference resolution), Constant Physical Size (based on
  `dpi / defaultSpriteDpi`).
- **PixelPerfect**: `GameCanvas.PixelPerfect` aligns overlay UI positions and vertices to
  integer physical pixels; world-space Canvases ignore this switch.
- **Safe area**: `GameObject/UI/Safe Area` adds a `SafeAreaFitter` that insets the stretched
  rectangle to the window safe area, avoiding notches, status bars, and gesture bars.

## Graphics and Text

- `Image`: four draw modes—Simple / Sliced / Tiled / Filled; `SetNativeSize()` writes the
  sprite's pixel size into the RectTransform (exposed as the **Set Native Size** button in
  the Inspector).
- `RawImage`: displays a texture directly, with UV rect support and `SetNativeSize()`.
- `Text`: rich text based on the engine text system (Scribe). With `RichTextEnabled`, style
  tags are supported (`<b>`, `<i>`, `<u>`, `<color>`, `<size>`, `<font=mono>`, etc.), links
  (`<link=id>` and `<a href>`), highlight `<mark>`, inline `<sprite>` (atlas provided by
  `TextSpriteAsset`), and animation tags such as `<shake>`, `<wave>`, `<rainbow>`,
  `<typewriter>`.
- **Hyperlink interaction**: `FindIntersectingLink` / `HitLink` query links by design-space
  coordinates; the `OnLinkClicked` event fires when a link glyph is clicked; optional
  bold/italic/monospace font slots fall back to the main font when unset.
- `RaycastReceiver`: an invisible Graphic with no visible mesh that still participates in
  pointer hits, used as a click hot zone.
- Clipping: the package owns two clipping components, `RectMask2D` and `Mask`;
  `CanvasGroup` controls group-wide transparency and interactivity.

## Layout

- Layout groups: `HorizontalLayoutGroup`, `VerticalLayoutGroup`, `GridLayoutGroup`.
- Fitters: `ContentSizeFitter` (sizes to content), `AspectRatioFitter`, `LayoutElement`.
- `LayoutRebuilder.MarkLayoutForRebuild` marks a deferred rebuild; `ForceRebuildLayoutImmediate`
  rebuilds immediately. Text reports its desired width/height to the layout system, and
  fitters size themselves based on the measured text.
- Overflow control: text supports wrap, overflow, truncate (`Truncate`), ellipsis
  (`Ellipsis`), and `BestFit` (adaptive shrinking between minimum and maximum font sizes).

## Interactive Controls

The control set includes `Button`, `Toggle` / `ToggleGroup`, `Slider`, `Scrollbar`,
`ScrollRect` (scroll view), `InputField`, `Dropdown`, and `EventTrigger` (forwarding
pointer/drag/scroll/submit events).

The `InputField` content type (ContentType) both filters submitted text and selects the
soft keyboard type that pops up on mobile (including password/PIN secure input); Android and
HarmonyOS players map that choice to the system input method and restart the soft keyboard
on focus changes. `Dropdown` relies on a disabled row template and a separate overlay root
node in the package template; create it from `GameObject/UI/Dropdown`.

## Control Templates

The editor provides a complete set of control templates under the `GameObject/UI/` menu:
Button, Canvas, Dropdown, EventSystem, Image, InputField, Mask, Panel, RawImage,
RaycastReceiver, RectMask2D, SafeArea, ScrollView, Scrollbar, Slider, Text, Toggle,
ToggleGroup. The package ships default sprites and a default font; GUIDs stay stable across
reinstalls.

## Batching and Diagnostics

Adjacent Graphics with the same material, texture, and clipping state are merged into
persistent mesh pages at submission time: a single leaf color change rewrites only that page
and does not trigger a whole-tree rebuild; static frames skip mesh upload. The
`Window/Analysis/XGUI Diagnostics` window shows read-only counts of overlay/world nodes, UI
batches, draw calls, mesh uploads, and clipping chains, for troubleshooting UI cost.

## Migrating Legacy Scenes

- `Tools/XGUI/Scan Legacy UI`: read-only scan of the UI components already mounted in a
  scene, the upgradeable compatibility components, and missing serialized types.
- `Tools/XGUI/Upgrade Legacy UI in Scene`: upgrades the safely mappable components (Image,
  Text, Button, Slider, Scrollbar, ScrollRect, InputField, RectMask, layout groups) to
  package components within a single Undo step, preserving serialized fields and
  inter-component references.
- `Dropdown` is deliberately left for manual migration: rebuild it from the template above
  after upgrading.
- Script/package hot reload clears static registries; `CanvasHotReload.Rebind` reconnects
  the still-alive Canvases, EventSystems, and Graphics without waiting for OnEnable.

## Relationship to the Other UI Layers

For a textual, offline-verifiable UI authoring workflow, use [XUI (XML UI layer)](ui-xui.md)
on top of XGUI; to load UI projects made with FairyGUI Editor, use the [FairyGUI](ui-fairygui.md)
package—both build on XGUI as the rendering and interaction foundation.
