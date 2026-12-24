# C# scripting & hot reload

Gameplay scripts in XEngine are plain C#/.NET 11 code: subclass `MonoBehaviour`, attach it to a
GameObject, and the engine's frame loop drives it (full type listing in
[API reference · XEngine.Runtime](xref:XEngine.Runtime)). There is no "compile button" — when you
save a script, the editor compiles and hot-reloads it automatically, so changes take effect
immediately.

## Creating and compiling

- Scripts live under `Assets/` (by convention `Assets/Scripts/`), each with an accompanying
  `.meta` file that records its GUID.
- Create via right-click in the **Project** window → Create → C# Script; double-click to edit in
  any IDE (the editor generates `.csproj` files you can open directly).
- After saving, everything is automatic: the asset watcher detects the change → requests a
  recompile (about 1 second of debouncing) → background compile → hot reload. A compile progress
  card is shown during compilation, and entering Play mode is temporarily blocked.
- Compilation is not triggered during Play mode; if a compile happens to finish while playing,
  the reload is deferred until Play mode exits, so the running scene is never written back to
  disk.

AI and automation can use `xengine-cli`'s `script-create` / `script-apply-edits` /
`script-delete` for idempotent script edits — see [xengine-cli & MCP](../getting-started/cli-and-mcp.md).

## Compilation units and defines

By default all loose scripts compile into the default game assembly; when you need isolated
compilation, split code with an **assembly definition** (`.asmdef`) asset. Common fields:

| Field | Purpose |
|---|---|
| `Name` | Output assembly name; also the name other assemblies use to reference it |
| `References` | Other assembly definitions this one depends on |
| `IncludePlatforms` / `ExcludePlatforms` | Which platforms the assembly participates in compilation for (mutually exclusive) |
| `AllowUnsafeCode` | Whether `unsafe` is allowed |
| `AutoReferenced` | Whether loose scripts automatically reference this assembly (default true) |
| `DefineConstraints` | The assembly compiles only when all listed defines are present |
| `IsInterpreted` | Marks the assembly as a hot-update interpreted assembly — see [IL Interpreter](ilinterpreter.md) |

Game script assemblies get **exactly two** defines: `XENGINE` and a version define that changes
with the engine version (so one codebase can stay compatible across engine versions). The
compilation target is .NET 11, C# 15, with nullable reference types enabled by default.

> **Do not write platform defines in game code.** `#if XENGINE_WINDOWS`, `#if XENGINE_ANDROID`,
> `#if XENGINE_HARMONYOS`, `#if XENGINE_IOS`, `#if XENGINE_WEB` are all **dead code** in game
> scripts — player-built game assemblies only define `XENGINE` and the version define, so those
> branches are never compiled into the player. Express platform differences with **runtime
> checks** (`Application.RuntimePlatform` etc., see
> [Platform overview](../platforms/build-publish.md)); express platform-strip requirements at the
> assembly level with `.asmdef`'s `IncludePlatforms` / `ExcludePlatforms`.

NuGet packages declared in the project's `Directory.Build.props` are restored along with the
scripts and copied to the script assembly output directory, so script code can directly `using`
the corresponding namespaces.

## Hot reload

After a successful compile the editor performs a full reload:

1. Auto-saves the current scene and editor state;
2. Unloads the old script assembly (a collectible `AssemblyLoadContext`, confirmed released
   with GC);
3. Loads the new assembly into the new context (the `.pdb` is loaded too, so stack traces
   resolve to source lines);
4. Restores the scene, hierarchy, and selection.

Object state in the scene is serialized and restored after the reload; **type static fields and
global event subscriptions do not survive a reload** — the old assembly is unloaded entirely,
and those states must be re-established after reloading. If a hot reload fails, the editor
automatically restarts as a fallback (the scene was auto-saved, so nothing is lost).

Two common limitations:

- **Hot reload is skipped while a debugger is attached**: the CLR cannot unload collectible
  assemblies during a debug session. Start without debugging (Ctrl+F5 in your IDE) to get full
  hot reload; compile changes made while debugging take effect the next time the editor starts.
- Reloads do not run during Play mode (see above).

## MonoBehaviour lifecycle

From attachment to destruction, callbacks fire in the following order (full listing in the
[API reference](xref:XEngine.Runtime)):

| Callback | Timing |
|---|---|
| `OnAddedToScene` | GameObject added to the scene (before OnEnable; fires once per addition) |
| `OnEnable` / `OnDisable` | The component or its hierarchy becomes active/inactive (requires the scene to be active) |
| `Start` | Called once before the first Update |
| `FixedUpdate` | Fixed time step (physics) |
| `Update` / `LateUpdate` | Every frame / after all Updates |
| `OnRenderCollect` | Collects render data per camera (called in both edit and play modes) |
| `OnTriggerEnter/Stay/Exit`, `OnCollisionEnter/Stay/Exit` | Physics triggers and collisions |
| `OnGui` | Runtime UI drawing |
| `DrawGizmos` / `DrawGizmosSelected` | View gizmo drawing |
| `OnRemovedFromScene` | Removed from the scene (after OnDisable) |
| `OnDispose` | Component destroyed |

Key points:

- A component's `Enabled` flag and its parent hierarchy jointly determine its active state
  (`EnabledInHierarchy`); disabling unregisters the frame-update registration, re-enabling
  restores it automatically.
- Components marked `[ExecuteAlways]` also run gameplay callbacks in edit mode, which suits
  editor-time previews; all other components run only in Play/player mode.
- Exceptions thrown inside lifecycle callbacks are caught by the engine and logged to the
  Console (including the type and object name); they do not break the frame loop.
- The full `GetComponent` family (`GetComponents` / `GetComponentInParent` /
  `GetComponentsInChildren` etc.) is mirrored directly on `MonoBehaviour`, and is also reachable
  through the `GameObject` property.

## Working with XTask

Per-frame callbacks are for short, non-blocking logic; for waits, timing, and multi-frame flows
use the engine's zero-allocation coroutine library, [XTask](xtask.md) (`async XTask`). Note:
**`await` is forbidden inside hot-path callbacks (Update/FixedUpdate)**; the script safety
analyzer that ships with script compilation flags such issues directly in the IDE.
