# Console window

The Console gathers all logs from the engine, the editor, and game code — the first stop when troubleshooting runtime problems. Menu entry: `Window/General/Console`. Even with the window closed, the status bar footer scrolls the latest log summary.

## Tool strip

| Control | Description |
|---|---|
| **Clear** | Clears the current logs |
| **Collapse** | Collapses identical content: identical log entries merge into one with a repeat count (aggregated across the whole list, not limited to adjacent rows) |
| **Error Pause** | Automatically pauses Play mode when an Error log appears, freezing the scene for inspection |
| **Filter** | Filters the log list by keyword |
| Options menu (⋮) | See the next section |

## Options menu

- **Auto clear**: Clear on Play (on by default), Clear on Build, Clear on Recompile — clear old logs before entering Play, before starting a player build, and before script recompilation respectively (recompilation during a build is exempt, to preserve build diagnostics).
- **Log Tests** submenu: one-click sample logs for the Log / LogWarning / LogError / LogSuccess levels, used to verify the logging pipeline.
- **Display**: Show Time shows timestamps; Log Entry sets how many lines each log expands by default (single line / multiple lines); Use Monospace font switches to a monospace font, making aligned stacks easier to read.
- **Stack Trace**: None / Script Only / Full — controls how much stack detail logs carry.

## Log levels and details

Logs come in four levels — **Log / Warning / Error / Success** — distinguished at the start of each row by color and icon; each list row shows the message summary, the level icon, and (with Collapse on) the repeat count. Clicking a log shows the full message and stack in the **detail panel** below:

- **Copy Details** copies the full text for pasting into an issue;
- **Open Source File** jumps straight to the source location of the stack;
- **Show in Explorer** locates the source file in the file manager.

The list's scrolling behavior is friendly to log chasing: the scroll position stays stable, and it only auto-follows new entries when already pinned to the bottom — it won't yank you away from history while you are reviewing it.

## Play and build integration

- Entering Play clears the previous round of logs per Clear on Play;
- Clear on Build clears before a player build starts, so build diagnostics begin from a clean state;
- Clear on Recompile clears before script recompilation (recompilation during a build is not cleared, preserving diagnostics);
- **Error Pause** pauses playback when an Error-level log is detected — while paused you can still inspect scene object state and component values in the Inspector.

## Integration with code

Game code logs through `Debug.Log` / `LogWarning` / `LogError` (API in [Debug](xref:XEngine.Runtime.Debug)); the editor's own output (importers, the build pipeline, package resolution, etc.) lands in the same window. While Play mode is on, game logs stream in live; combined with **Error Pause** you can pause immediately and inspect the scene state at that moment.

## Recommended workflow

1. Type keywords into Filter to narrow the scope, or turn on Collapse to see repetition first;
2. Set Stack Trace to Script Only, then double-click a stack or use the context menu's Open Source File to jump to code;
3. Use Clear on Play to guarantee clean logs per run when reproducing timing issues;
4. For crashes or logic faults, enable Error Pause + Play so the scene freezes in place before you dig in.

## Related pages

- Runtime performance data and per-frame analysis: Window/Analysis/Profiler (see the [Editor overview](overview.md))
- Logging APIs and debugging practice: [Scenes and GameObjects](../guide/scene-gameobject.md)
- Capturing logs from headless runs: [xengine-cli and MCP](../getting-started/cli-and-mcp.md)
