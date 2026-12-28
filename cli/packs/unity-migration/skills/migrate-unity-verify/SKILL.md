---
name: migrate-unity-verify
description: Stage 6 of Unity-to-XEngine migration — offline integrity verification (unity-verify), headless asset refresh & build check, and live editor playmode visual acceptance.
---

# migrate-unity-verify

Use this skill after asset conversion and script rebinding to prove the migrated XEngine project is clean, free of broken references, compiles cleanly, and renders as expected.

## Step 1: Run offline integrity verification (`unity_verify`)

```sh
xengine unity-verify
```
Or run the combined post-script DAG (`unity_rebind_scripts` → `unity_verify`):
```sh
xengine workflow-run --name unity-migrate-verify --inputs '{"defaultAssembly":"","strict":false}'
```

Inspect `.xengine/migration/verify-report.json`. Acceptance requires `passed == true` (`errorCount == 0`):

| Issue code | Severity | How to fix |
|---|---|---|
| `dangling-guid` | error | Referenced asset was skipped, deleted, or not yet converted. Import/convert the missing asset and re-run the affected converter (preserving `.meta` GUIDs). |
| `missing-script` | error | A component `$type` did not resolve. Check assembly/namespace in your ported `.cs` file and re-run `unity-rebind-scripts`. |
| `invalid-material-shader` | error | Material points to `Default/Invalid` or empty shader. Add a rule in `.xengine/migration/shader-map.json` and re-run `unity-convert-materials`. |
| `animator-*` | error / warning | Fix missing parameter, dead transition, or missing motion using `animator_validate` + `edit-animator` tools. |
| `unmaterialized-model-prefabs` | warning | Run `XEngine.Editor --project . --materialize-prefabs .xengine/migration/model-prefab-recipes.json` (or `runtime_model_prefab_materialize`). |
| `unmapped-shaders` | warning | Review `.xengine/migration/unmapped-shaders.json`, port custom shaders, update `shader-map.json`, and re-run `unity-convert-materials`. |
| `pending-script-bindings` | warning | Port remaining custom scripts from `.xengine/migration/scene-script-bindings.json` and run `unity-rebind-scripts`. |

## Step 2: Headless import & script compilation check

```sh
xengine editor-refresh
```
Verify exit code 0 and check `Logs/Editor.log` for zero script compile errors or importer exceptions.

## Step 3: Live Playmode & Visual Acceptance

Open the migrated project in the editor (or attach via MCP `project_open` / `editor_wait`):
1. Call `runtime_state` and verify `isCompiling == false` and `isImporting == false`.
2. Call `runtime_logs` with `minimumSeverity="Error"` — confirm zero runtime errors on scene load.
3. Enter play mode (`runtime_playmode` `action="enter"`), wait a few frames (`runtime_wait`), inspect `runtime_stats` and `runtime_render_debug`.
4. Capture evidence with `runtime_screenshot` and visually compare against the source Unity scene (lighting, shadows, material colors, UI layout, character poses/animations).
5. Exit play mode (`runtime_playmode` `action="exit"`) and optionally verify a desktop player build via `build_project` + `run_headless`.
