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

Offline tools edit assets and scenes. A connected editor also provides runtime tools such as
`runtime_state`, `runtime_logs`, `runtime_playmode` and `runtime_live_scene`.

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
