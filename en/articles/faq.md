# FAQ

## How do I choose or switch graphics backends?

The editor and the player share the same RHI abstraction, with six backends: D3D12, Vulkan,
OpenGL, Metal, WebGPU, and WebGL2 (platform availability in
[Platforms and publishing](platforms/windows.md)). On Windows desktop the default is to
auto-select an available backend; pass `--graphics=vulkan|d3d12|opengl` at startup to specify one
explicitly. When you hit rendering problems, switching backends first is the common
troubleshooting step. See [Installation & requirements](getting-started/installation.md).

## Why does the headless editor return `invalid_arguments` for OpenGL?

XEngine’s OpenGL backend requires a window and cannot capture headless screenshots. In the project directory, run `xengine open --headless` followed by `xengine screenshot`. Windows defaults to Vulkan and also accepts `--graphics d3d11` or `--graphics d3d12`. See [Headless screenshots](getting-started/cli-and-mcp.md#headless-screenshots) for other platforms and how to switch backends.

## What does "Invalid value found while reading" mean when opening a `.asset` file?

Check the path first: source assets under `Assets/` are in Echo **text** format and can be read
directly, while import caches under `Library/cache/` also end in `.asset` but are in Echo
**binary** format and cannot be read or edited as text. This error almost always means you hit
the latter — switch to the source file path under `Assets/` instead. Deleting the whole
`Library/` is safe; the editor re-imports everything. See
[Project structure](getting-started/project-structure.md).

## Why does moving or renaming an asset directly break references?

Cross-asset references (a material referencing a texture, a scene referencing a prefab) go
through the **GUID** in the `.meta` file, not the path, so renaming the file directly leaves the
reference unable to find its target. Move or rename using the editor's built-in operations or
`xengine-cli asset-move` — they redirect references along the way; commit `.meta` files together
with their source assets. See [Project structure](getting-started/project-structure.md) and the
[Project window](editor/project-browser.md).

## Where do changes made in Play mode go?

Entering Play mode is a trial run: scene changes made while playing are **not written back to
disk** and disappear when you exit Play mode. To keep changes, exit Play mode and make them in
edit mode. See [Your first game](getting-started/first-game.md).

## What are the limits of script hot reload?

After you save a script, the editor compiles and hot-reloads it automatically, keeping serialized
field values intact in the Inspector, so you can keep iterating without restarting the editor.
Hot reload is not unlimited — large changes that affect assembly structure, replacing native
plugins, and similar cases may still require reopening the scene or restarting the editor. For
behavior details and limitations, see [C# scripting and hot reload](scripting/csharp.md).

## Why can't I use platform compilation macros in game scripts?

Game assemblies are **compiled uniformly** for all target platforms, so compile-time macros that
strip code per platform are unavailable in game scripts. To branch on the runtime platform, check
the current platform/runtime environment at runtime instead; build-time differences are handled
by each platform's build configuration (see
[Build and publishing workflow](platforms/build-publish.md)).

## How do I verify downloaded build artifacts?

Each Release ships an `xengine-release.json` recording the SHA-256 of every platform zip, so you
can compare checksums after downloading. The extracted archive root should contain the critical
native dependencies: `slang-compiler.dll`, `dxcompiler.dll`, `dxil.dll`, `wgpu_native.dll` —
missing ones prevent shader compilation or graphics backend initialization. See
[Installation & requirements](getting-started/installation.md).
