---
name: migrate-unity-scripts
description: Stage 5 of Unity-to-XEngine migration — porting Unity C# scripts to XEngine APIs (including Coroutine/UniTask to XTask), setting up AssetBundles collectors, and running unity-rebind-scripts.
---

# migrate-unity-scripts

Use this skill after `.xengine/migration/code-audit.json`, `scene-script-bindings.json`, and `scriptable-objects.json` have been generated.

## Step 1: Work from the prioritized porting queue

Read `.xengine/migration/code-audit.json` and port scripts in ascending complexity order (`Simple` → `Medium` → `Complex`), skipping `EditorOnly` scripts unless the game needs an XEngine custom editor tool.

Write ported scripts into the XEngine project using `script-create` or `script-apply-edits`.

## Step 2: Core API & namespace translation table

| Unity C# API / concept | Native XEngine C# API |
|---|---|
| `using UnityEngine;` | `using XEngine.Runtime;` + `using XEngine.Vector;` (math types: `Float2`, `Float3`, `Float4`, `Quaternion`, `Matrix4x4`, `Color`) |
| `using UnityEngine.UI;` / `TMPro` | `using XEngine.Runtime.UI;` (`com.xengine.xgui`) |
| `using Cinemachine;` / `Unity.Cinemachine` | `using XEngine.CameraRig;` (`com.xengine.camerarig`) |
| `using UnityEngine.InputSystem;` | `using XEngine.InputSystem;` (`com.xengine.inputsystem`) |
| `using UnityEngine.AI;` | `using XEngine.Runtime.Navigation;` / `using XEngine.AI.Navigation;` |
| `using UnityEngine.SceneManagement;` | `SceneManager` in `XEngine.Runtime` |
| `IEnumerator` Coroutines (`StartCoroutine`, `WaitForSeconds`, `yield return null`) / `UniTask` | **`XTask` (`using XEngine.Async;`)**: author `async XTask` / `async XTaskVoid` (call `.Forget()`), use `await XTask.Delay(...)`, `await XTask.NextFrame`, `await XTask.WaitUntil(...)`, `CancellationToken` (`cts.CancelAfterSlim(...)`). Never use `System.Threading.Tasks.Task` or `IEnumerator` coroutines for frame-driven gameplay. |
| `Rigidbody` | `Rigidbody3D` |
| `Vector3` / `Vector2` / `Mathf` | `Float3` / `Float2` / `Maths` (`XEngine.Vector`) |
| `gameObject.SetActive(bool)` | `GameObject.Enabled = bool` |
| `GetComponent<T>()` / `AddComponent<T>()` | `GameObject.GetComponent<T>()` / `GameObject.AddComponent<T>()` |
| `Instantiate(prefab)` | `PrefabAsset.Instantiate()` / `GameObject.Instantiate(...)` |
| `Resources.Load` / `Addressables` | Prefer `AssetRef<T>` fields or `AssetDatabase.Get(guid)`; for dynamic loads outside `Resources/`, configure a collector in `ProjectSettings/AssetBundles.yaml` (`EnableAddressable: true`) and test in Play mode. |

## Step 3: Preserve class names & serialized field names for automatic rebind

`unity-rebind-scripts` matches recorded `scene-script-bindings.json` and `scriptable-objects.json` entries by C# class name and copies recorded scalar fields + mapped `AssetRef<T>` GUIDs directly into `.scene`, `.prefab`, and `.asset` files.

- Keep the C# class name identical to the source Unity script class name (or update `scene-script-bindings.json` if renamed).
- Keep serialized field names matching the Unity field names (mark private serialized fields with `[SerializeField]`).

## Step 4: Rebind scenes, prefabs, and ScriptableObjects (`unity_rebind_scripts`)

Once ported scripts are in place under `Assets/`:

```sh
xengine unity-rebind-scripts --dry-run
xengine unity-rebind-scripts
```

Check `unresolvedScripts` in the output. Any remaining unresolved script name means either the script has not been ported yet or its class name changed. Re-running `unity-rebind-scripts` is idempotent — it updates existing components in place without duplicating them.
