# Game view

The Game view shows what the player actually sees — the output rendered by the cameras in the scene. Menu entry: `Window/General/Game`; `Window/General/New Game View` opens another instance, and multiple Game views can sit side by side to compare different resolutions or Displays.

## Play mode

- **Ctrl+P** enters/exits Play mode (the `Edit` menu has the same entries); scene changes made in Play mode are not written back to disk — the editing state is restored on exit.
- **Ctrl+Shift+P** pauses/resumes; **Ctrl+Alt+P** steps a single frame.
- The **On Play** menu on the right side of the tool strip (Play Focused / Play Unfocused) decides whether focus automatically switches to that Game view when entering Play; with "Play Focused" enabled, other editor shortcuts are suppressed while the Game view holds focus, avoiding conflicts with in-game keys.
- When the game locks the cursor, press **Esc** to release it.

## Tool strip

| Control | Description |
|---|---|
| **View Mode** | Toggles between Game (raw picture) and Simulator (device simulation) |
| **Display** | Chooses which Display's cameras render (up to 8 Displays, matching the Display setting on the camera component) |
| **Resolution / Aspect** | New and reset Game views default to 1920×1080 (Full HD). Choose Free Aspect or another resolution as needed. Saved layouts retain their selection. |
| **Scale** | A zoom slider plus numeric readout (e.g. 1.5x): enlarges or shrinks the picture on top of the panel fit |
| **Stats** | Opens the render statistics overlay (see the next section) |
| **Gizmos** | Draws Gizmos overlaid on the game picture |
| Mute button | Mutes audio during playback |
| **Frame Debugger** | Opens the Frame Debugger to analyze the current picture (shows status text while open) |

## Stats panel

Stats is the **grouped collapsible panel** in the top-right corner; its data comes from the most recent frame of game rendering (the last frame is kept while paused):

- **Hardware**: preview resolution, graphics device information;
- **Scene**: scene statistics such as visible-object collection/culling/actually drawn counts and LOD-hidden counts;
- **Draws**: draw calls, instanced calls, batches, triangle and vertex counts, static/dynamic batching group counts;
- **Memory**: memory metrics such as mesh vertex upload bytes;
- **XEngine**: engine-internal counters.

Each group remembers its default expanded state; a **Profiler** button at the bottom of the panel jumps straight to the Profiler window (`Window/Analysis/Profiler`) for per-frame CPU analysis.

## Device simulator

With View Mode switched to **Simulator**, the picture is placed inside a device shell:

- Built-in presets for common devices (such as iPhone 15 Pro, iPhone SE, Pixel 8, Galaxy S23, iPad Pro 11, iPad mini, etc., each labeled with its resolution);
- **Rotate** toggles landscape/portrait in one click;
- The **Safe Area** overlay shows notch/rounded-corner safe-area guide lines.

## Behavior in edit mode

- **Warn if No Cameras Rendering**: shows a hint text and warning when the scene has no renderable camera.
- **Clear Every Frame in Edit Mode**: clears and redraws every frame in edit mode so the Game view does not retain the previous frame's picture; when turned off, the edit-mode picture is preserved (useful when capturing screenshots with external tools).

## Frame capture

In the graphical editor, `xengine screenshot` and the MCP tool `runtime_screenshot` capture a frame from the Game view. The Frame Debugger also uses the Game view's render target for its per-event replay preview.

In the headless editor, both tools render a frame on demand without opening the Game view. OpenGL requires a window and does not support [headless screenshots](../getting-started/cli-and-mcp.md#headless-screenshots).

## Related pages

- Camera components and multiple Displays: [Scenes and GameObjects](../guide/scene-gameobject.md)
- How Stats numbers map to the render pipeline (batching, culling, LOD): [Standard Render Pipeline](../guide/rendering-pipeline.md)
- When post-processing applies in the Game view (Render Post Processing on the camera, etc.): [Post-processing and Volumes](../guide/postprocessing.md)
- Per-event GPU draw analysis uses the Frame Debugger; per-frame CPU analysis uses the Profiler: see the Window/Analysis group in the [Editor overview](overview.md)
