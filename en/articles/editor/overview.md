# Editor overview

The XEngine editor (`XEngine.Editor`) is a pure C#/.NET 10 desktop application: self-drawn UI, a dockable multi-window (Dock) layout, sharing the same runtime and six-backend RHI as the player. This manual walks through every window page by page; this page gives the overall structure and general concepts.

## Launching and the launcher

When `XEngine.Editor.exe` is run without a project argument, the editor first opens the **launcher window**: the left side lists recent projects (with favorite stars and a search box), the right side shows the New Project form, and the bottom carries a rotating tips strip. After selecting or creating a project you enter the main editor. Passing `--project <project path>` on the command line skips the launcher and opens the project directly; `File → Open Project` returns to the launcher at any time.

Common launch arguments (full list in [Installation and requirements](../getting-started/installation.md)):

| Argument | Effect |
|---|---|
| `--project <path>` | Open the given project directly, skipping the launcher |
| `--play-on-load` | Automatically enter Play mode once the project is ready |
| `--restore-scene <path>` | Load the given scene instead of the last scene when opening the project |
| `--buildmode <path>` / `--output <path>` / `--platform <platform>` | Headless build |
| `--refresh-assets` | Refresh assets headlessly, then exit (requires `--project`) |
| `--serve` | Expose the AI tool channel (MCP) inside the running editor; see [xengine-cli and MCP](../getting-started/cli-and-mcp.md) |
| `--graphics=<backend>` | Select the graphics backend (d3d12 / vulkan / opengl, etc.) |

## Default layout and workspace

When you create a project from the Standard 3D template, the template generates Standard Render Pipeline pipeline/renderer/Volume configuration plus a sample scene containing a **Main Camera** (camera + audio listener), a **Directional Light**, and a **Global Volume**. The default layout arranges the common windows as a classic multi-zone workbench: Scene, Game, Hierarchy, Inspector, Project, Console.

All windows are dockable panels: dragging tabs re-arranges the layout and dragging one out makes it float; the layout is saved with the project (`Edit → Save Layout` saves manually). The same window can be opened in multiple instances — for example `Window/General/New Game View` opens another Game view.

## Main menu bar

| Menu | Contents |
|---|---|
| **File** | New Scene (Ctrl+N), Open Scene (Ctrl+O), Save Scene (Ctrl+S), Save Scene As (Ctrl+Shift+S), Open Project, Build Project (Ctrl+Shift+B), Exit |
| **Edit** | Undo/Redo (Ctrl+Z / Ctrl+Y), clipboard (Ctrl+X/C/V), Duplicate (Ctrl+D), Select All (Ctrl+A), Play/Pause/Step (Ctrl+P / Ctrl+Shift+P / Ctrl+Alt+P), Quick Search (Ctrl+K), Project Settings, Save Layout, Preferences |
| **Assets** | Refresh, Create, Import Package, Reimport All, and more |
| **GameObject** | Creates the various object types (Empty Object, 3D Object, Light, Effects, Audio, Camera, Volume, UI, etc.); same source as the Hierarchy context menu |
| **Component** | A component catalog organized by category; with an object selected, add components from here (same source as the Inspector's Add Component) |
| **Tools** | Entry points for tools from the editor and feature packages |
| **Window** | Entry points for all windows (see the table below) |
| **Help** | Help and about information |

## Window menu and window list

| Submenu | Windows |
|---|---|
| **General** | Scene, Game, New Game View, Hierarchy, Inspector, Properties, Project, Console, Preferences, Project Settings |
| **Animation** | Animator, Animation, Timeline, GPU Animation Baker (the last two are provided by the animation-related packages) |
| **Analysis** | Profiler, Rendering Debugger, Frame Debugger |
| **Effects** | Effect Graph |
| **Rendering** | Lighting, Shader Graph |
| **Package Management** | Package Manager |
| **Search** | Quick Search (also Ctrl+K) |

## Keyboard shortcuts

Shortcuts live in the **rebindable** shortcut manager: `Edit → Preferences → Shortcuts` lets you view every entry, change bindings, detect conflicts, and restore defaults in one click; overrides are stored in the editor settings file and persist across sessions. Selected defaults:

| Shortcut | Action |
|---|---|
| Ctrl+S / Ctrl+Shift+S | Save scene / Save scene as |
| Ctrl+N / Ctrl+O | New scene / Open scene |
| Ctrl+Z / Ctrl+Y | Undo / Redo |
| Ctrl+P / Ctrl+Shift+P / Ctrl+Alt+P | Enter/exit Play / Pause / Step one frame |
| Ctrl+K | Quick Search global search |
| W / E / R / T | Move / Rotate / Scale / Universal transform tools |
| F / Shift+F | Frame selected object / lock follow |
| Ctrl+D, Delete, F2 | Duplicate, delete, rename |
| Alt+P | Open the Properties window |

The Scene, Hierarchy, and Project windows also have their own shortcut groups (such as Hierarchy's Ctrl+Shift+V Paste As Child); see the corresponding pages and Preferences → Shortcuts for the full lists.

## Assets and serialization

Source assets under `Assets/` (scenes, prefabs, materials, meshes, shadergraph, vfx, etc.) are stored as human-readable Echo text — directly diffable and generatable by external tools; import results are cached in the binary caches under `Library/`, which must not be edited by hand. For project structure and .meta/GUID details see [Project structure](../getting-started/project-structure.md).

## Page-by-page navigation

- [Scene view](scene-view.md) — 3D scene editing: navigation, selection, transform tools, Gizmos
- [Game view](game-view.md) — player view preview, resolution and device simulation, Stats
- [Hierarchy window](hierarchy.md) — scene object tree, creating and organizing
- [Inspector window](inspector.md) — editing component and asset properties
- [Project browser](project-browser.md) — Assets/Packages asset management
- [Console window](console.md) — logs, filtering, and stacks
- [Preferences and Project Settings](preferences-and-settings.md) — editor preferences and project configuration
- [Lighting window](lighting-window.md) — skybox, fog, ambient light, GI, and baking
- [Package Manager window](package-manager.md) — browsing, installing, and updating packages
- [Animator window](animator-window.md) — animation state machine editing
- [Timeline window](timeline-window.md) — cutscenes and timeline sequencing
- [Shader Graph window](shader-graph-window.md) — visual shader editing
- [Effect Graph window](effect-graph-window.md) — visual particle effect graphs
