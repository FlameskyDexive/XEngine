# xengine-cli & MCP

`xengine-cli` is the engine's built-in AI tooling layer: the same binary provides **one-shot
commands** and exposes the full typed tool surface to AI agents via **MCP over stdio**. Humans can
type the commands directly, and agents can call the same capabilities through MCP.

## Two connection modes

| Mode | How to start | Use case |
|---|---|---|
| **Offline Host** | `xengine-cli serve` | No engine needed: read/write `.scene`/`.meta`/log/code files directly |
| **In-process server** | `XEngine.Editor --serve` | Drive a **running** editor: runtime state, logs, Play mode, live scene |

The two modes expose different tool surfaces: the Offline Host focuses on structured editing of
assets and scenes, while `--serve` additionally opens runtime tools such as `runtime_state` /
`runtime_logs` / `runtime_playmode` / `runtime_live_scene`.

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

- `.mcp.json` — MCP wiring for the Offline Host (and the optional live `xengine-live` server);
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
