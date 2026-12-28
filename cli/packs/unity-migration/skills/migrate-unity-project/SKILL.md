---
name: migrate-unity-project
description: End-to-end orchestrator for migrating an opened Unity project into a 100% native XEngine project using xengine CLI, declarative workflow DAGs, and modular sub-skills.
---

# migrate-unity-project

Use this skill when converting an **opened Unity project folder** (`Assets/`, `Packages/manifest.json`, `ProjectSettings/`) into a clean, **100% native XEngine project** (Echo assets, Standard Render Pipeline, XEngine packages, and XEngine C# APIs).

> Scope: This workflow targets opened formal project directories only (not `.unitypackage` archives). All outputs are native XEngine files; XEngine's standard GUID generation policy is never modified (new assets mint fresh GUIDs; overwrites preserve `.meta` GUIDs; cross-references resolve via `.xengine/migration/unity-guid-map.json`).

## Prerequisites (no engine source required)

1. Verify `xengine` is on `PATH` (install from Editor `AI/MCP -> Install CLI to PATH`, XHub `Install CLI`, or `xengine cli install`):
   ```sh
   xengine cli status
   ```
2. Create or open the target XEngine project and mount this Workflow Pack:
   ```sh
   xengine create <TargetProjectDir>
   cd <TargetProjectDir>
   xengine harness pack enable unity-migration
   ```

## Six-stage migration flow

Execute stages in order. Each stage is **idempotent** and writes traceable state under `.xengine/migration/`.

| Stage | Sub-skill to read | Key CLI / MCP commands | Primary outputs |
|---|---|---|---|
| 1. Audit & Packages | `migrate-unity-audit` | `workflow-run --name unity-migrate-audit` / `unity-map-packages --apply` | `plan.json`, `package-map.json`, `shader-map.draft.json`, `code-audit.json` |
| 2. Settings & Pipeline | `migrate-unity-rendering` | `unity-migrate-settings`, `unity-convert-pipeline`, `unity-convert-materials` | `ProjectSettings/*.yaml`, `.pipeline`, `.renderer`, `.volumeprofile`, `.mat`, `unmapped-shaders.json` |
| 3. Raw Assets & Animation | `migrate-unity-assets` | `unity-import-raw`, `editor-refresh`, `unity-convert-clips`, `unity-convert-controllers` | Raw assets + aligned `.meta`, `unity-guid-map.json`, `.anim`, `.controller` |
| 4a. UI (UGUI/TMP → XGUI) | `migrate-unity-ui` | `unity-convert-prefabs`, `unity-convert-scenes` | Native `com.xengine.xgui` trees (`GameCanvas`, `CanvasScaler`, `Image`, `Text`, `Button`, layouts) |
| 4b. Prefabs & Scenes | `migrate-unity-scenes` | `unity-convert-prefabs`, `--materialize-prefabs`, `unity-convert-scenes` | Direct `.prefab`, FBX-first materialized skinned `.prefab`, `.scene` with `Camera Rig`, lighting, physics |
| 5. Scripts & Rebind | `migrate-unity-scripts` | `script-create`, `unity-rebind-scripts` | Ported `.cs` (using `XTask`), rebound scene/prefab components, native ScriptableObject `.asset` |
| 6. Verification & QA | `migrate-unity-verify` | `workflow-run --name unity-migrate-verify`, `editor-refresh`, `runtime_playmode`, `runtime_screenshot` | `verify-report.json` (0 errors), live playmode screenshots |

## One-shot declarative DAGs

When migrating a full project with default mappings:

```sh
# 1. Read-only audit + plan generation
xengine workflow-run --name unity-migrate-audit --inputs '{"unityProjectPath":"<SrcUnityDir>"}'

# 2. Apply recommended XEngine packages (XGUI, Camera Rig, InputSystem, Spine, etc.)
xengine unity-map-packages --unity-project "<SrcUnityDir>" --apply

# 3. Optional: customize .xengine/migration/shader-map.json from shader-map.draft.json

# 4. Run full offline asset, pipeline, material, animation, prefab & scene conversion
xengine workflow-run --name unity-migrate-assets --inputs '{"unityProjectPath":"<SrcUnityDir>","destinationRoot":"Assets/Migrated","pipelineFolder":"Assets/Settings/Pipeline"}'

# 5. If skinned character prefabs were queued, import raw models + materialize authoritative prefabs:
xengine editor-refresh
# Then materialize via headless editor or live MCP runtime_model_prefab_materialize:
# XEngine.Editor --project . --materialize-prefabs .xengine/migration/model-prefab-recipes.json

# 6. Port C# scripts guided by .xengine/migration/code-audit.json, then rebind & verify:
xengine workflow-run --name unity-migrate-verify --inputs '{"defaultAssembly":"","strict":false}'
```

## Resuming / Incremental re-runs

- Never delete `Assets/**/*.meta` on re-runs: every converter preserves existing `.meta` GUIDs when overwriting so existing scene/prefab references stay valid.
- Use `--include "Characters/**"` and `--exclude "Tests/**"` on `unity-import-raw`, `unity-convert-materials`, `unity-convert-clips`, `unity-convert-controllers`, `unity-convert-prefabs`, and `unity-convert-scenes` to migrate incrementally by module.
