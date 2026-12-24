# XTS: TypeScript scripting

XTS is the official optional package `com.xengine.xts`: write gameplay in TypeScript, with type
checking and bundling done by the editor toolchain, running on top of QuickJS (namespace
`XEngine.XTS`, full type listing in
[Package docs · XTS](../packages/scripting-platform.md)). Content updates deliver only
**signed JavaScript and assets** — native libraries and AOT player binaries are never replaced
by content updates; the hot-update surface and the execution environment are version-locked.

It fits: handing gameplay logic to TypeScript-stack teams, shipping live-ops hot updates as pure
content, or iterating event logic without re-issuing the player package. For C#-based hot
updates see [IL Interpreter](ilinterpreter.md).

## Installation

The package ships with the editor but is **not installed by default**. Add
`"com.xengine.xts": "0.1.3"` to the project's `Packages/manifest.json`, or install it in the
Package Manager; removing the entry uninstalls it, leaving no QuickJS code, native libraries, or
toolchain behind.

## Core concepts

| Concept | Description |
|---|---|
| **Script environment** (`XtsRuntime`) | An isolated QuickJS runtime with its own heap limit and execution deadline; all calls happen on the creating thread (the engine main thread) |
| **Modules** | ES modules registered by name; imports resolve only within the environment — no default global bridge, no CLR reflection |
| **Host callbacks** | C# functions statically registered at build time and callable from TS; missing bindings error **at activation time**, with no reflection fallback |
| **Native manifest** | `Native/native-manifest.json` records per-platform native libraries, ABI, SHA256, and build identity; player builds reject platforms whose verification fails |

## Workflow

Editor menu **Window → XTS**: create a TypeScript project → generate host declarations and
bindings → `tsc --noEmit` type checking + esbuild bundling (ES2020) → attach the `XtsBehaviour`
component to a GameObject to drive the script. Scripts are delivered as **editor-time build
artifacts**; TypeScript is never compiled at runtime.

## Host boundary

- Only primitive types cross the native ABI: `bool` / `int32` / `float64` / `bigint` (i64) /
  `string` / `null` / `undefined`.
- Structured values are passed **as JSON values** through generated glue code — no live CLR
  references ever appear.
- Script functions handed to the host exist as **handles**; the host calls through handles, and
  released handles become invalid.
- Bindings are statically declared at build time: open generics, `ref`/`out`, and pointer types
  are rejected with diagnostics at build time.

## Script surface and resource limits

In v1 the script domain is **single-threaded**: `Atomics` / `SharedArrayBuffer` are disabled,
there are no Node.js APIs (`node:*` imports fail the build), and there is no runtime dynamic
evaluation — content is delivered as plain JS text, QuickJS bytecode is version-locked and never
ships with content updates. Upgrading the QuickJS version is a deliberate package release
(re-locking the hash), not a content update.

| Limit | Default | Behavior when exceeded |
|---|---|---|
| JS heap | Configurable per environment (`XtsRuntimeOptions.MemoryLimitBytes`) | Eval/pump returns `Limit`; the environment must be rebuilt to recover |
| JS stack | QuickJS default | Stack overflow exception inside the script |
| Execution deadline | Configurable per eval/task batch | Execution interrupted with "interrupted"; the environment stays usable |
| Promise jobs per frame | 64 (`XtsFramePump.MaxJobsPerFrame`) | The remainder is carried over to later frames |

## Memory and lifecycle

Script objects are pinned for the lifetime of their environment. The safe recovery from a heap
limit failure is **rebuilding the environment** (a safe point), not patching the old one: on
rebuild the script's own `exportState()` exports state, and `importState` restores it after the
rebuild; if restoring throws, the rebuild is aborted and the old domain is kept. The frame pump
`XtsFramePump` advances the environment's promises and callbacks every frame.

## Platform support

The XTS player runtime supports Windows x64 and HarmonyOS ARM64 — see
[Windows](../platforms/windows.md) and [HarmonyOS](../platforms/harmonyos.md).
For how the content-update pipeline ties into build and publishing, see
[Build & publish](../platforms/build-publish.md).
