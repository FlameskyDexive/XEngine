---
name: migrate-unity-audit
description: Stage 1 of Unity-to-XEngine migration — read-only project scan, package & middleware mapping, custom shader inventory, legacy FBX detection, and C# code audit.
---

# migrate-unity-audit

Always run this read-only audit before copying or converting any assets. It produces the migration blueprint under `.xengine/migration/` without modifying the source Unity project.

## Step 1: Full project scan (`unity_scan`)

```sh
xengine unity-scan --unity-project "<SrcUnityDir>" --write-plan
```
Or run the bundled DAG (`unity_scan` + `unity_map_packages` dry preview + `unity_audit_code`):
```sh
xengine workflow-run --name unity-migrate-audit --inputs '{"unityProjectPath":"<SrcUnityDir>"}'
```

Inspect the generated files:
- `.xengine/migration/plan.json` — Unity version, detected render pipeline (Built-in / URP / HDRP), asset counts, risks, ordered stages.
- `.xengine/migration/shader-map.draft.json` — every custom `.shader` / `.shadergraph` referenced by materials, pre-populated as a rule template.
- `.xengine/migration/code-audit.json` — categorized C# scripts (Simple / Medium / Complex / Editor-only), detected API families, and coroutine counts for `XTask` migration.

## Step 2: Inspect unknown Unity YAML files (`unity_inspect`)

When you encounter unfamiliar `.prefab`, `.unity`, `.mat`, `.controller`, or `.asset` files, inspect their ClassIDs and referenced Unity GUIDs offline without guessing:

```sh
xengine unity-inspect --file "<SrcUnityDir>/Assets/Prefabs/Boss.prefab" --max-docs 200
xengine unity-inspect --file "<SrcUnityDir>/Assets/Prefabs/Boss.prefab" --class-id 114
```

## Step 3: Map & install ecosystem packages (`unity_map_packages`)

Preview first, then apply to `Packages/manifest.json`:

```sh
xengine unity-map-packages --unity-project "<SrcUnityDir>" --dry-run
xengine unity-map-packages --unity-project "<SrcUnityDir>" --apply
```

Built-in ecosystem package mappings include:
- UGUI / TextMeshPro → `com.xengine.xgui` (for 1:1 component conversion; or author fresh screens in `com.xengine.xui`)
- Cinemachine → `com.xengine.camerarig`
- Input System → `com.xengine.inputsystem`
- ProBuilder → `com.xengine.geometrybuilder`
- MagicaCloth / DynamicBone → `com.xengine.bonecloth`
- AI Navigation → `com.xengine.ai.navigation`
- Timeline → `com.xengine.timeline`
- Post-Processing → `com.xengine.postprocessing`
- VFX Graph → `com.xengine.vfx`
- Terrain → `com.xengine.terrain`
- 2D Sprite / Tilemap / PSD → `com.xengine.feature.2d` / `com.xengine.2d.psdimporter`
- Spine / FairyGUI → `com.xengine.spine` (`com.xengine.spine38`) / `com.xengine.fairygui`

## Step 4: Check risks before proceeding

1. **Legacy FBX (< 7100 or ASCII 6xxx)**: listed in `plan.json` under `legacyFbxFiles`. Re-export them to binary FBX 7400 or glTF/GLB before `unity-import-raw`.
2. **HDRP projects**: `unity_convert_pipeline` maps supported parameters to Standard Render Pipeline and logs unsupported volumetric/decal/shader features in `pipeline-report.json`.
3. **Custom shaders**: copy `.xengine/migration/shader-map.draft.json` to `.xengine/migration/shader-map.json` and fill in target XEngine shaders before running `unity-convert-materials`.
