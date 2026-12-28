# Your first game

Prefer to have AI drive the editor? [Copy a prompt to create and playtest a game](ai-first-game.md).

Create a project from scratch, add a self-spinning cube, run it, and build it. The whole flow
takes about ten minutes.

## 1. Create a new project

- **XHub**: pick the *Standard 3D* template on the Templates page → enter a project name and path
  → Create.
- **Editor launcher**: run `XEngine.Editor.exe` directly (no arguments) and create the project
  via New Project in the launcher.

The template generates the default Standard Render Pipeline pipeline/renderer/Volume
configuration, plus a sample scene containing a main camera, a directional light, and a global
Volume.

## 2. Learn the editor layout

The default layout contains these windows (full descriptions in the
[Editor manual](../editor/overview.md)):

| Window | Purpose |
|---|---|
| **Scene** | Editing view of the 3D scene: navigation, selection, transforms |
| **Game** | Preview of the camera output (what the player sees) and render statistics |
| **Hierarchy** | Object tree of the current scene |
| **Inspector** | Component and property editing for the selected object |
| **Project** | Project asset browsing (Assets, Packages) |
| **Console** | Logs and errors |

## 3. Add a cube

Right-click in **Hierarchy** or **Scene** (or use the **GameObject** menu) and choose a 3D
primitive (Cube/Sphere/Capsule, etc.) to create an object. Use the move/rotate/scale gizmos (the
shortcuts match mainstream component-based engines) to place the cube in the camera's view.

## 4. Write a spinning script

Right-click in the **Project** window → Create → C# Script, name it `Spinner`, double-click to
open it in your IDE, and write:

```csharp
using XEngine.Runtime;
using XEngine.Vector;

public class Spinner : MonoBehaviour
{
    public float DegreesPerSecond = 90f;

    public override void Update()
    {
        Transform.Rotate(new Float3(0f, DegreesPerSecond * Time.DeltaTime, 0f));
    }
}
```

Save and return to the editor (the script compiles and hot-reloads automatically), then drag the
script component onto the cube. With the cube selected you can see the `DegreesPerSecond` field
in the **Inspector** and tweak it live.

## 5. Run

Click the play button in the **Game** view to enter Play mode — the cube starts spinning. Click
again to exit Play mode; scene changes made in Play mode are not written back to disk.

## 6. Build

Use `xengine-cli` for headless build and run (see [xengine-cli & MCP](cli-and-mcp.md)):

```bash
xengine-cli build --project <project-path>
xengine-cli run-headless --project <project-path>
```

For platform-specific (Android / HarmonyOS / iOS / Web) build and publishing details, see
[Build and publishing workflow](../platforms/build-publish.md).
