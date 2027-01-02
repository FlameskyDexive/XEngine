# xengine-cli & MCP

**No terminal required.** [Copy a prompt](ai-first-game.md) and let AI open the editor, build a game and playtest it.

`xengine-cli` is the engine's built-in AI tooling layer: the same binary provides **one-shot
commands** and exposes the full typed tool surface to AI agents via **MCP over stdio**. Humans can
type the commands directly, and agents can call the same capabilities through MCP.

The examples use `xengine` and `xengine-cli` as shorthand. If the command isn't found, substitute the full path to the executable in the editor's `tools` folder. Windows filenames end in `.exe`. On macOS look beside `XEngine.app` for `tools`.

## Connection modes

| Mode | How to start | Use case |
|---|---|---|
| **Automatic** | `xengine serve --editor-mode auto` | Start or reuse the project editor when the client connects |
| **Attach** | `xengine serve --editor-mode attach` | Connect to an existing editor without starting one |
| **Offline Host** | `xengine-cli serve` | No engine needed: read/write `.scene`/`.meta`/log/code files directly |
| **In-process server** | `XEngine.Editor --serve` | Drive a **running** editor: runtime state, logs, Play mode, live scene |
| **Headless editor** | `xengine serve --headless --project ./MoonDemo` | Edit, play and capture game frames without a window |

Offline tools edit assets and scenes. A connected editor also provides runtime tools such as
`runtime_state`, `runtime_logs`, `runtime_playmode` and `runtime_live_scene`.

## Headless editor

Save your work and close any graphical editor using the project. Run these commands from the parent directory of an existing project. For a new project, start with `xengine create MoonDemo --open --headless`.

```bash
xengine open ./MoonDemo --headless
cd MoonDemo
xengine status
xengine scene new
xengine object create Lamp
xengine component add Lamp DirectionalLight Intensity=2.5
xengine prefab create Lamp Prefabs/Lamp.prefab
xengine scene save-as Scenes/Lights.scene
xengine play
xengine screenshot
xengine stop
xengine close
```

Check for `isHeadless: true` in `xengine status`. The editor compiles scripts, imports assets and restores the last scene. Commands reuse the same process, which sleeps between requests in Edit mode. Run `xengine close` to release the project lock. Unsaved changes prevent closing.

Creating a prefab links the source object as an instance, so save the scene afterwards. To edit an existing prefab, save the scene and run `xengine prefab open Prefabs/Lamp.prefab`. After editing, run `xengine prefab save`, `xengine prefab close` and `xengine scene save` in order.

Run `xengine editor refresh` after external asset changes. For script changes, use `xengine restart` to restart in headless mode. The editor opens no window or audio device. Panel tools still need the graphical editor. Use `xengine run-headless` for a built player's simulation.

`xengine play` runs the current scene, including unsaved changes. Close any prefab first. `xengine stop` restores the pre-Play scene and its unsaved state. Changes made during Play are temporary.

### Headless screenshots

**OpenGL does not support headless screenshots.** XEngine’s OpenGL backend requires a window, so `xengine open --headless --graphics opengl` returns `invalid_arguments` before launch. When starting a new session, omit `--graphics` or use `--graphics auto` to select the platform default.

| Platform | Default capture backend | Other options |
|---|---|---|
| Windows | Vulkan (`vulkan`) | Direct3D 11 (`d3d11`), Direct3D 12 (`d3d12`) |
| macOS | Metal (`metal`) | Vulkan via MoltenVK (`vulkan`) |
| Linux | Vulkan (`vulkan`) | None |

On Windows, run these commands from the project directory to open the editor with Direct3D 11 and capture a frame.

```sh
xengine open --headless --graphics d3d11
xengine screenshot
```

If the project is already open, save changes and run `xengine restart --headless --graphics vulkan` to switch to Vulkan. A plain `xengine restart` keeps the current headless session’s backend.

Both `xengine screenshot` and the MCP tool `runtime_screenshot` work in Edit and Play modes. Play mode captures include game UI. Both tools return the path to a 1920×1080 PNG under `.xengine/screenshots/` in the project. If you see `No active camera for Display 1`, enable a camera that renders to Display 1 and has no target texture.

The first capture creates the graphics device and may compile shaders. The session reuses the device until close and renders only on request. Check `captureBackend` in `xengine status` for the selected backend. After capture, check `graphicsDevice` in `xengine command runtime_state` for the actual device. If the selected backend is unavailable, capture fails without switching backends.

## Editions

The same binary serves two audiences, detected automatically from the project layout and also
settable explicitly with `--edition`:

- **user (game projects)**: registers game development tools (scenes, assets, builds, package
  management, etc.).
- **engine-dev (engine development)**: inside the engine repository it additionally registers
  engine source tools such as `code_symbols` and `run_tests`.

Use `xengine_capabilities` to query the full tool list of the current connection (groups, risk
levels, dryRun support).

## Common game development commands

```bash
xengine-cli doctor                  # environment self-check
xengine-cli game-init --create-project --editor <XEngine.Editor.exe>   # create a project
xengine-cli scene-list --project <p>            # scenes and hierarchy
xengine-cli scene-object-create --project <p> … # create/modify objects
xengine-cli asset-search --project <p> …        # asset search
xengine-cli build --project <p>                 # headless build
xengine-cli run-headless --project <p>          # run the built output
xengine-cli package-search / package-install    # package management
```

For the complete command surface, see the tool table in `cli/skills/README.md` in the engine
repository.

## Agent scaffolding (harness)

Creating a game project seeds the agent scaffolding automatically; existing projects manage it
with `xengine-cli harness-install / harness-status / harness-upgrade`:

- `.mcp.json` — the `xengine` service with automatic editor connection for compatible clients;
- `AGENTS.md` — project-level agent guide (Echo asset format, operation journal, AssetBundle
  collection rules, etc.);
- `.xengine/harness/skills/` — authoring skill documents matched to the project;
- `.xengine/harness.json` — version and provenance records.

## Working principles

- **Read before write**: inspect structures with the inspect tools before modifying them.
- **dryRun previews**: write operations support `dryRun` (paired with `--intent` describing the
  goal) — confirm the delta before anything lands on disk.
- **Provenance**: every edit is recorded in the project's operation journal
  (author/intent/delta), traceable and replayable.
