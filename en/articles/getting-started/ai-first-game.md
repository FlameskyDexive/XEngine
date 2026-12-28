# Make your first game with AI, no terminal required

Choose a folder and paste one prompt into your coding assistant. In the first example, the assistant opens XEngine, makes a game about collecting three crystals, plays it and returns screenshots and test results.

## Which folder should I open?

1. [Install the XEngine editor](installation.md). If you only have [XHub](xhub.md), install an editor version under **Installations** first. The full editor includes the tools. You can skip separate CLI installation and PATH setup.
2. Open a folder in a coding assistant such as Codex or Claude Code with access to **edit local files, run commands and launch desktop apps**. A chat window without local tools can't operate the editor.
3. Choose a prompt below. Click **Copy prompt** or select and copy the whole block, then paste it into the chat. Only grant access to trusted projects. Check the path if prompted to allow file access or launch the editor.

| Goal | Folder to open | Prompt |
|---|---|---|
| Start a new game | A new empty folder, such as My Games | A |
| Add a feature | The project folder containing `Assets`, `ProjectSettings` and a `.xengine` project file | B |
| Playtest without editing | The same project folder | C |

## A · Create and playtest a new game

Use this as written, or change the rules and matching tests together.

```text
Use XEngine on my computer and run all the commands yourself.

1. Find the editor via XHub's installations.json or the install folder I give
   you. Locate tools/xengine-cli (.exe on Windows) beside the editor. On macOS
   the tools folder sits beside XEngine.app. Use the full path to check --help.
   If missing, ask where I installed the editor. In the current empty folder,
   use the arguments create CrystalRun --open --wait ready.
   Preserve existing files. If creation succeeds but opening times out,
   check the status and reopen the same project.
2. Work inside CrystalRun. Read AGENTS.md and the relevant guides under
   .xengine/harness/skills. Target this project for all further operations.
   Wait for imports and compilation, then check available editor tools.
3. Make a top-down game. Move a blue square with WASD. Collect three yellow
   crystals by touching them. Show progress in the top left, a win message
   after all three and an R key restart. Simple shapes are fine. Save the
   scene and scripts so the game can be played again after reopening.
4. Enter Play and simulate input. Check movement, one point per crystal,
   progress from 0/3 to 3/3, the win message, and that R restores all three
   crystals and resets the score. Inspect the game view and logs. Fix issues
   and run the checks again.
5. Release simulated keys and exit Play. Leave the editor open. Return the
   project location, how to play, actual start and win screenshots and
   individual test results. List remaining issues and mark anything you
   could not test as unverified, with a reason.
```

Next time, open **CrystalRun** inside My Games in your coding assistant.

## B · Add a feature to an existing game

Save any work in the editor first. Replace the middle paragraph with your feature request.

```text
Implement and test a feature in this XEngine project. Read AGENTS.md if present
and the relevant skills. Inspect the scenes, scripts and unsaved changes.
Use this project's XEngine MCP if connected. Otherwise locate the bundled
tool via .mcp.json or XHub's installation records. Verify its path and version,
then call it by full path targeting this project. Open or reuse the editor,
wait until ready and preserve existing work. Skip project initialization.

Add pause and resume. Press P to pause gameplay and display "Paused".
Press it again to resume. Follow the current UI and input conventions.
If P is taken, pick a free key and tell me which one.

Save, enter Play and simulate the key presses. Check that the character and
game timer, if present, stay still while paused and controls work after resume.
Check existing gameplay and logs. Fix and retest issues. Reset simulated input
and exit Play. Report changes, screenshots before and during pause, results for
each test and reasons for any unverified items.
```

## C · Playtest and report issues only

```text
Playtest this XEngine game. Leave source code, scenes, assets and project
settings unchanged. Read the project notes to learn the controls. Use this
project's XEngine MCP if connected. Otherwise locate the bundled tool via
.mcp.json or XHub's installation records and verify its path. Use the full
path and explicitly target this project to open or reuse its editor.
Wait for imports and compilation. Preserve any unsaved work.

Enter Play and simulate player input. Test startup, core actions, win or loss
and restart where applicable. Check game screenshots for blank screens,
overlapping elements and clipped text. Check logs for errors and exceptions.
Reset simulated input and restore the original Play state when done.

Mark each check passed, failed or unverified with actual observations.
For each issue include steps to reproduce, expected and actual behavior,
and screenshot or log paths. Describe any blockers.
```

## How do I know the game was tested?

For A, compare the two screenshots. Look for three crystals and **0/3** at the start, then **3/3** and a win message. Check what happened to the score and crystals when the assistant pressed **R**. If the report stops at successful compilation, send this follow-up.

```text
Continue playtesting the same project. Enter Play, use runtime_input for key
presses and runtime_wait for frame updates. Read the logs and capture the
game view. Check what actually changed on screen. Reset input at the end.
If the tools are unavailable, diagnose why and list the untested features.
```

## What if the assistant can't connect?

- **Command not found?** Send the assistant the editor installation path. Extract the entire archive. On macOS keep `tools` and `harness` beside `XEngine.app`. If the tools are missing, get the complete editor package.
- **No MCP connection?** MCP lets the assistant call engine tools. Some assistants don't load the project's `.mcp.json` automatically. An assistant with local command access can use the engine tools directly.
- **The editor is already open?** Choose **AI/MCP → Enable IPC for this session** in the editor toolbar and ask the assistant to reconnect. Avoid pressing keys while the test runs, as manual input can interrupt simulated input.

Copy this diagnostic prompt if you get stuck.

```text
Diagnose the XEngine connection. Check the project path and editor version.
With MCP, use editor_status, project_open, editor_wait and tool_list.
Otherwise check the xengine entry in .mcp.json or engineRoot in
.xengine/harness.json. If stale, find XHub's installations.json under
%LOCALAPPDATA%\XEngine\XHub on Windows, ~/Library/Application Support/XEngine/XHub
on macOS or ${XDG_DATA_HOME:-~/.local/share}/XEngine/XHub on Linux.
Use the full path to the editor's tools/xengine-cli (.exe on Windows) to
check --help. Leave PATH unchanged. Target this project, run doctor and
status, and open it if needed. Wait for ready. Inspect logs, compilation
errors and available runtime tools. Preserve project locks and unsaved changes.
Avoid force-quitting. Resume the previous task once connected. If blocked,
tell me which path to supply or which option to click.
```

See [xengine-cli and MCP](cli-and-mcp.md) for tool details or follow [Your first game](first-game.md) for a hands-on editor walkthrough.

<script src="../../../docs/copy-prompts.js" lang="en"></script>
