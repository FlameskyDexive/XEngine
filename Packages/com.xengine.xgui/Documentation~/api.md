# XGUI API

`com.xengine.xgui` is the first-party retained-mode UI package. Runtime types live in `XEngine.Runtime.UI`. Editor menus, templates, and migration tools live in `XEngine.XGUI.Editor`.

## Host vs package

The engine host keeps `RectTransform`, `GameCanvas`, `CanvasRenderer`, and platform input. The package owns Graphic, layout, events, and controls. Compatibility types such as `UIImage` and `TextComponent` still deserialize; new authoring uses the package names.

## Core

- `Graphic` / `MaskableGraphic` — dirty flags, mesh populate, material properties. `RaycastPadding` expands or shrinks the pointer hit rectangle (left, bottom, right, top). `PixelAdjustPoint` snaps a design-space point when the owning overlay Canvas has `PixelPerfect`.
- `GameCanvas.PixelPerfect` — overlay positions and verts snap to whole framebuffer pixels at `round(design * scale) / scale`. World-space canvases ignore the flag.
- `GameCanvas.RenderCamera` / `TargetRotationDegrees` — screen-space layout uses a camera RenderTexture when no pipeline override is set; 90° and 270° swap width/height.
- Scene switch promotes the remaining `EventSystem` immediately; prefab Canvas/Image instances register and rebuild after `scene.Add`.
- `CanvasHotReload.Rebind` restores Canvas, EventSystem, and Graphic registries after script/package assembly unload so a live scene keeps picking.
- `CanvasDisplayChange.NotifyResize` / `NotifyDeviceLost` / `NotifyDeviceRestored` relayout HUD after framebuffer resize and drop UI GPU meshes across a device loss.
- `CanvasBackendParity` fingerprints overlay `CanvasRenderNode` mesh/clip/sort so OpenGL, Vulkan, and D3D12 screenshot diffs share one contract (max channel delta 3; Null is not a fallback).
- `PlayerXguiAssemblyPolicy` requires `XEngine.XGUI.Runtime` in Player assembly lists and rejects `XEngine.XGUI.Editor` / `XEngine.Editor`.
- `CanvasUpdateRegistry` / `GraphicRegistry` — layout and graphic rebuild queues.
- `VertexHelper` — pooled mesh builder bridge.
- `XguiDefaultResources` — stable package sprite/font keys and GUIDs. Headless runtime falls back to the embedded UI panel and Geist font.

## Graphics

- `Image` — Simple, Sliced, Tiled, Filled. `SetNativeSize()` writes sprite pixels into `SizeDelta`.
- `RawImage` — direct texture + UV rect. Also supports `SetNativeSize()`.
- `Text` — Scribe-backed rich text (TMP-style tags on the existing `Text` / `TextComponent` types; no separate TextMeshPro type). `HorizontalOverflow`, `VerticalOverflow` (`Truncate` / `Overflow` / `Ellipsis`), `BestFit`, `GetPreferredValues()`. Optional `BoldFont` / `ItalicFont` / `BoldItalicFont` / `MonoFont` slots; unset slots fall back to `Font`.
- `RaycastReceiver` — invisible Graphic that participates in pointer hits with an empty mesh (`GameObject/UI/Raycast Receiver`).
- `RectMask2D` / `Mask` — package clip types.

### Text rich tags and link API

Enable with `RichTextEnabled`. Supported tags (Scribe):

- Style: `<b>`, `<i>`, `<u>`, `<s>`, `<mono>` / `<code>`, `<color=...>`, `<size=...>`, `<font=mono>`
- Links: `<link=id>`, `<link="id">`, `<a href="url">`
- Highlight: `<mark=#rrggbbaa>` (default yellow when color omitted)
- Inline sprites: `<sprite name="icon">`, `<sprite index=0>`, `<sprite=0>` (void; needs `SpriteAsset` — a `TextSpriteAsset` table of named/indexed `Sprite`s). Sprites draw on a second UI mesh with `SharedUIMaterial`.
- Effects: `<shake>`, `<wave>`, `<rainbow>`, `<pulse>`, `<fade>`, `<jitter>`, `<typewriter>` (attributes vary)

TMP-style query / click surface on `Text` / `TextComponent`:

- `linkInfo` / `textInfo` (`characterInfo` + `linkInfo` subset)
- `FindIntersectingLink(Float2 designPosition)` / `HitLink(Float2 designPosition)`
- `OnLinkClicked` — raised from `IPointerClickHandler` when a link glyph is clicked (`PointerEventData.DesignPosition`)

```csharp
text.RichTextEnabled = true;
text.SpriteAsset = coins; // TextSpriteAsset
text.Text = "Buy <link=\"shop\">here</link> <sprite name=\"coin\">";
text.OnLinkClicked += id => OpenShop(id);
int i = text.FindIntersectingLink(e.DesignPosition);
```

## Layout

- `LayoutRebuilder.MarkLayoutForRebuild` / `ForceRebuildLayoutImmediate`.
- `HorizontalLayoutGroup`, `VerticalLayoutGroup`, `GridLayoutGroup`.
- `ContentSizeFitter`, `AspectRatioFitter`, `LayoutElement`, `SafeAreaFitter`.
- `CanvasScaler` — Constant Pixel Size, Scale With Screen Size, and Constant Physical Size (`dpi / defaultSpriteDpi`).
- Text reports preferred width/height so a fitter can size to measured text.
- `SafeAreaFitter` constrains a `RectTransform` to `Screen.SafeArea` / `Screen.Cutouts` (normalized anchors by default, with per-edge, symmetric landscape, cutout-only, nested-parent, and live Game View Simulator support).

## Controls

- `Button`, `Toggle`, `ToggleGroup`, `Slider`, `Scrollbar`, `ScrollRect`.
- `ScrollRect` also raises `OnDragBegan` / `OnDragEnded` / `OnWheelScrolled`, exposes `IsDragging`, keeps `_content.ComputedRect` synchronized immediately inside `SetContentPosition`, and `MoveContentTo(Float2)` moves the content to an anchored position with the same clamping as user scrolling (for snap and scroll-to-item hosts).
- `ListView` — virtualized one-dimensional list next to a `ScrollRect`: only the items near the viewport exist, the rest are represented by their sizes, so 100,000 items cost a dozen GameObjects. Bind it with `Init(itemCount, (view, index) => ...)`, take an instance with `NewItem(templateName)` inside the callback (`ListItem.IsNew` tells a fresh instance from a pooled one) and fill it. Items may differ in template (`ItemTemplates`, scene templates or prefabs), size (`SetItemSize` / `NotifyItemSizeChanged`), and gap (`ItemTemplateData.Padding`, `ListItem.Padding`). `Arrange` lays items TopToBottom, BottomToTop, LeftToRight or RightToLeft; `NormalizedPosition` is direction-aware (0 = first item, 1 = last). Supports infinite looping (`LoopCount` + negative `itemCount`), snap-to-item (`SnapEnabled`, `ItemSnapPivot`, `ViewportSnapPivot`, `SnapSpeed`, `SnapVelocityThreshold`, `NearestSnapItemIndex`, `SetSnapTargetIndex`, `ClearSnapTarget`, `FinishSnapImmediately`, `SnapNearestChanged`, `SnapFinished`), animated `ScrollToItem` / `JumpToItem`, `GetShownItemFirstIndexAndOffset`, `GetItemStart` / `GetItemEnd` / `GetItemViewportOffset` / `IsItemInViewport`, `SetItemCount(count, resetPosition)`, `RefreshItem`, `RefreshAllShownItems`, `GetShownItem(index)`, `ShownItems`, `FirstShownItemIndex` / `LastShownItemIndex`; `ItemClicked` / `ItemLongPressed` events. Create it from `GameObject/UI/List View`.
- `GridView` — virtualized two-dimensional uniform grid next to a `ScrollRect`. Supports `FixedType` (`ColumnCountFixed` / `RowCountFixed`), `FixedCount`, four corner `Arrange` directions (`TopLeftToBottomRight`, `BottomLeftToTopRight`, `TopRightToBottomLeft`, `BottomRightToTopLeft`), `ItemSize`, `ItemPadding`, content `Padding` (`Float4` Left/Bottom/Right/Top), optional `AllowCrossAxisScroll`, 2D snapping (`SnapEnabled`, `ItemSnapPivot`, `ViewportSnapPivot`, `NearestSnapRowColumn`, `SetSnapTargetItemIndex`, `SetSnapTargetRowColumn`, `SnapNearestChanged`, `SnapFinished`), `ScrollToItem` / `JumpToItem` / `ScrollToRowColumn` / `JumpToRowColumn`, `GetShownItemByRowColumn`, `RefreshItemByRowColumn`, and runtime setters (`SetGridFixedGroupCount`, `SetItemSize`, `SetItemPadding`, `SetPadding`). Create it from `GameObject/UI/Grid View`.
- `StaggeredGridView` — virtualized masonry / waterfall view next to a `ScrollRect`. Supports four `Arrange` directions (`TopToBottom`, `BottomToTop`, `LeftToRight`, `RightToLeft`), `GroupCount`, `ItemCrossSize` (0 auto-fits viewport width/height), outer/cross paddings, `CrossSpacing`, `MainSpacing`, optional `CustomGroupOffsets`, per-group `ItemPositionManager` Fenwick trees with deterministic shortest-group placement (`ListItem.GroupIndex` / `IndexInGroup`), `SetItemSize` / `NotifyItemSizeChanged` reflow, `RebuildGroups`, `ScrollToItem` / `JumpToItem`, and direction-aware `NormalizedPosition`. Create it from `GameObject/UI/Staggered Grid View`.
- Shared virtualizing base lives in `ItemsView`, positions in `ItemPositionManager` (O(log n) Fenwick tree). Custom inspectors exist for `ListView`, `GridView`, and `StaggeredGridView`. The per-frame pass allocates nothing in steady state.
- `InputField` — `ContentType` / `KeyboardType` filter committed text and select the soft keyboard.
- `Dropdown` — requires the package item template and overlay root. Create it from `GameObject/UI/Dropdown`.
- `EventTrigger` — pointer, drag, scroll, drop, selection, move, submit, cancel.

## Defaults

- Sprite: `Packages/com.xengine.xgui/Runtime/Resources/DefaultSprite.png`
- Font: `Packages/com.xengine.xgui/Runtime/Resources/DefaultFont.ttf`

New Images resolve the package sprite when an editor asset database is present.
