# Examples & templates

XEngine provides out-of-the-box starting points through **project templates**; sample content
is carried by each official package's built-in `Samples~` and by the showcase material on the
public repository's homepage — the main repository itself does not bundle a full sample
project.

## The Standard 3D template

New project templates currently offer *Standard 3D*: it generates the default Standard Render
Pipeline configuration — pipeline asset, renderer, and Volume settings — plus a sample scene
you can open directly, containing:

- **Main camera** — a standard perspective camera, ready to preview the scene;
- **Directional light** — the scene's main light;
- **Global Volume** — the post-processing entry point wired to the default `.volumeprofile`.

The template's output matches the project structure described in
[Your first game](../getting-started/first-game.md): `Assets/` source assets,
`ProjectSettings/`, the `Packages/` manifest, and the rebuildable `Library/` cache.

## Creating from a template

Three paths, all running the same project-creation flow:

- **XHub**: pick *Standard 3D* on the Templates page → enter a project name and path → Create
  (see the [XHub guide](../getting-started/xhub.md));
- **Editor launcher**: run `XEngine.Editor.exe` directly (no arguments) and use New Project in
  the launcher window;
- **CLI**: `xengine-cli game-init --create-project --editor <XEngine.Editor.exe>` creates the
  project (see [xengine-cli & MCP](../getting-started/cli-and-mcp.md)).

## In-package samples

Most official optional packages ship a `Samples~` directory; select the package in the Package
Manager and import samples from its details page, landing them in the matching directory under
the project's `Assets/`. For example:

| Package | Bundled examples |
|---|---|
| Terrain | Starter Terrain (sculpted hills + grass + trees + wind zone) |
| Effect Graph | Simple Loop / Simple Burst (GPU particle introduction) |
| FairyGUI | Six UI samples including Basics / Bag / Transition |
| NodePlay | Three ready-made graphs: behavior tree / state machine / dialogue tree |
| XUI | Login Screen / Settings Flow / Pixel Button |
| Spine | Introductory and advanced sample scenes |

For the full package catalog see the [package overview](../packages/index.md).

## Sample gallery

The public repository does not bundle large sample projects; project screenshots, feature
demonstrations, and links to available samples are on the repository README:
<https://github.com/FlameskyDexive/XEngine>.
