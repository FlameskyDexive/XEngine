---
name: migrate-unity-ui
description: Stage 4a of Unity-to-XEngine migration — converting UGUI and TextMeshPro hierarchies to com.xengine.xgui, aligning fonts and sprite slices, and choosing between XGUI, XUI, and FairyGUI.
---

# migrate-unity-ui

Use this skill when migrating UI prefabs and in-scene canvases from Unity UGUI / TextMeshPro into XEngine.

## Choosing the target UI stack

- **Default for 1:1 UGUI / TextMeshPro migration**: **`com.xengine.xgui`** (`XEngine.Runtime.UI`). `unity-convert-prefabs` and `unity-convert-scenes` convert UGUI / TMP hierarchies directly into native XGUI components offline.
- **Data-driven / newly authored declarative screens**: `com.xengine.xui` (`.xui` documents) is preferred for greenfield UI authored from scratch.
- **Projects already using FairyGUI**: install `com.xengine.fairygui` and keep FairyGUI binary UI packages as raw assets via `unity-import-raw`.

Make sure `com.xengine.xgui` is present in `Packages/manifest.json` (`unity-map-packages --apply` installs it automatically when UGUI/TMP is detected).

## Automatic component mapping

During `unity-convert-prefabs` and `unity-convert-scenes`, the converter translates:

| Unity UGUI / TMP component | Native XEngine component | Migrated properties |
|---|---|---|
| `Canvas` (Class 223) | `XEngine.Runtime.GameCanvas` | `_renderMode`, `_pixelPerfect`, `_planeDistance`, `_overrideSorting`, `_sortOrder` |
| `RectTransform` (Class 224) | `XEngine.Vector.RectTransform` | `_anchorMin`, `_anchorMax`, `_pivot`, `_sizeDelta`, `_anchoredPosition` + Transform TRS |
| `CanvasScaler` | `XEngine.Runtime.UI.CanvasScaler` | `_uiScaleMode`, `_scaleFactor`, `_referenceResolution`, `_screenMatchMode`, `_matchWidthOrHeight`, `_referencePixelsPerUnit` |
| `GraphicRaycaster` | `XEngine.Runtime.UI.GraphicRaycaster` | Enabled state |
| `Image` | `XEngine.Runtime.UI.Image` | `_sprite` (via `unity-guid-map.json`), `color`, `_type`, `_preserveAspect`, `_fillAmount` |
| `RawImage` | `XEngine.Runtime.UI.RawImage` | `_texture` (via `unity-guid-map.json`), `color` |
| `Text` / `TextMeshProUGUI` / `TMP_Text` | `XEngine.Runtime.UI.Text` | `_text`, `_fontSize`, `color` |
| `Button`, `Toggle`, `Slider`, `Scrollbar`, `ScrollRect`, `Dropdown`/`TMP_Dropdown`, `InputField`/`TMP_InputField` | Matching `XEngine.Runtime.UI.*` controls | Enabled state + layout tree |
| `Mask`, `RectMask2D`, `Horizontal/Vertical/GridLayoutGroup`, `LayoutElement`, `ContentSizeFitter`, `AspectRatioFitter`, `Outline`, `Shadow` | Matching `XEngine.Runtime.UI.*` components | Enabled state |
| `EventSystem`, `StandaloneInputModule`, `InputSystemUIInputModule`, `EventTrigger` | `XEngine.Runtime.EventSystem` + `XEngine.Runtime.UI.*` | Enabled state |

## Post-conversion UI checklist

1. **Sprite slicing & 9-slice borders**: `unity-import-raw` copies Unity `TextureImporter` `spriteSheet.sprites` slices into `.png.meta` `sprites` settings. Inspect any 9-sliced UI textures with `asset-meta-inspect` and adjust if needed.
2. **Fonts**: `.ttf` / `.otf` files imported via `unity-import-raw` use `FontImporter`. TextMeshPro `.asset` font atlases are not needed — point `XEngine.Runtime.UI.Text` at the native `.ttf` / `.otf` font asset or default UI font.
3. **Serialized `UnityEvent` (`Button.onClick`, `Toggle.onValueChanged`)**: Unity inspector event target bindings reference Unity script method names; wire button click listeners in C# inside your ported UI controller script's `Start()` / `OnEnable()`.
4. **Visual check**: open the converted UI prefab or scene in Play mode and capture via `runtime_screenshot` to confirm anchor stretching across target resolutions.
