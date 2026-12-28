---
name: migrate-unity-assets
description: Stage 3 of Unity-to-XEngine migration — batch import raw assets with Texture/Model meta alignment, convert standalone .anim clips, and convert AnimatorControllers & OverrideControllers.
---

# migrate-unity-assets

Use this skill to import raw assets (models, textures, audio, fonts, `.inputactions`, Spine, raw data) and convert animation clips and controllers into native Echo assets.

## Step 1: Import raw assets & align importer metas (`unity_import_raw`)

```sh
xengine unity-import-raw --unity-project "<SrcUnityDir>" --destination "Assets/Migrated"
```

What `unity-import-raw` does:
- Copies raw assets while **excluding** Unity YAML derived assets (`.mat`, `.anim`, `.controller`, `.prefab`, `.unity`, `.asset`) and `.cs`/`.shader` files.
- Uses XEngine's standard GUID strategy (mints fresh GUIDs on first import; preserves `.meta` GUIDs on overwrite).
- Aligns `TextureImporter` settings (sRGB, normal map flag, filter/wrap mode, mipmaps, maxSize, alpha source, and **2D Sprite Multiple slices**).
- Aligns `ModelImporter` settings (`unitScale`, `animationType` Generic/Humanoid, `importAnimation`).
- Writes `.xengine/migration/unity-guid-map.json` (Unity 32-hex GUID → XEngine GUID) and `.xengine/migration/unity-anim-events.json` (FBX clip loop flags and animation events).
- Flags legacy FBX files (< 7100 or ASCII) in `.xengine/migration/legacy-fbx.json`.

To adjust individual importer settings afterwards, use `asset-meta-inspect` and `asset-meta-patch` (GUID is immutable).

## Step 2: Trigger headless asset import (`editor_refresh`)

Import raw models and textures into `Library/cache` before materializing skinned character prefabs:

```sh
xengine editor-refresh
```

## Step 3: Convert standalone `.anim` clips (`unity_convert_clips`)

Converts Unity ClassID 74 YAML `.anim` files (position, quaternion rotation, Euler→quaternion rotation with continuity, scale, blend-shape weights, generic float curves, 2D sprite frame tracks, and animation events) into native Echo `.anim` clips:

```sh
xengine unity-convert-clips --unity-project "<SrcUnityDir>" --destination "Assets/Migrated"
```

## Step 4: Convert AnimatorControllers & OverrideControllers (`unity_convert_controllers`)

Converts `.controller` and `.overrideController` files (parameters, multi-layer machines, nested sub-state-machines, states, transitions + conditions, 1D/2D/Direct BlendTrees):

```sh
xengine unity-convert-controllers --unity-project "<SrcUnityDir>" --destination "Assets/Migrated"
```

Pass `--drop-transitions` for code-driven state machines where Unity graph transitions were unused editor scaffolding.

Motions resolve automatically to:
1. Standalone converted `.anim` GUIDs via `unity-guid-map.json`, OR
2. FBX/glTF animation clip sub-asset GUIDs derived offline via `SubAssetResolver` (matching `fileIDToRecycleName` from the Unity `.fbx.meta` and pulling loop flags from `unity-anim-events.json`).

Every converted controller is automatically validated via `animator_validate`. If you later want to edit FBX-embedded clips directly in the Animation Window, extract them into standalone `.anim` files using live MCP tool `runtime_extract_anim_clips`.
