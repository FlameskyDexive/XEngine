# XEngine Documentation

Welcome to the official XEngine documentation. XEngine is an open-source (MIT-licensed)
real-time 2D/3D game engine — runtime, editor and toolchain all written in modern C#,
running on .NET 11. It uses the component-based development model (GameObject +
MonoBehaviour, Hierarchy / Inspector / Project / Console editor windows, prefabs, `.meta`
GUID assets) and treats AI agents as first-class citizens at the kernel level: MCP tool
surfaces are built into the engine, letting agents read and edit scenes, assets, animation
graphs and shaders, run projects and verify results.

> 本站默认语言为中文；右上角 **中文 / English** 可切换语言。 The site defaults to Chinese;
> use the **中文 / English** switch in the top-right corner to change language.

## Make your first game with AI, no terminal required

**[Copy a prompt to launch the editor, make a game and playtest it →](articles/getting-started/ai-first-game.md)**
Open an empty folder in a coding assistant to start a crystal collection game. For an existing game, ask the assistant to add a feature or just playtest and report issues with screenshots.

## Showcase

First-hand captures of the editor and real projects (more screenshots live in the GitHub
README gallery):

<img src="docs/readme/editor-overview.gif" width="100%" alt="XEngine editor overview" />

<p><sub>The editor in full: authoring a 2D action sample project on the Vulkan backend
(Spine skeletal animation + virtual gamepad).</sub></p>

<img src="docs/readme/sanguo-editor-scene.png" width="100%" alt="A full-scale 3D level open in the XEngine editor" />

<p><sub>A full-scale 3D level open in the editor over Vulkan: real-time GI, terrain,
vegetation and LODs, with per-object Inspector authoring.</sub></p>

<img src="docs/readme/render-alignment.png" width="100%" alt="Ground materials before and after the rendering alignment pass" />

<p><sub>Rendering alignment audit: ground materials before vs after the fix, in D3D12 Full
and Scene-view preview — pixel-level audits keep the Standard Render Pipeline honest.</sub></p>

## Highlights

- **One RHI, six graphics backends** — D3D12 · Vulkan · OpenGL · Metal · WebGPU · WebGL2
  share a single abstraction layer.
- **Standard Render Pipeline** — Forward+, real-time global illumination (DDGI / Surface
  Cache), virtual geometry, Shader Graph.
- **Text-first assets** — `.scene`, `.prefab`, `.shadergraph`, `.vfx`, `.timeline` files are
  all diffable text: merge conflicts are readable, agents can patch them precisely.
- **Zero-allocation XTask async** — engine frame-loop-driven `async XTask`, replacing
  Task/Thread/iterator coroutines.
- **AI-native tooling** — the `xengine-cli` offline tool surface plus the in-editor
  `--serve` runtime surface, fully typed, risk-rated and previewable.
- **Official package ecosystem** — 2D suite, Spine, Timeline, VFX, terrain, navigation, UI,
  hot update, and more.

## Quick start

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

Start from [Installation & requirements](articles/getting-started/installation.md), then
follow [Your first game](articles/getting-started/first-game.md) to create your first
project.

## Documentation map

:::row:::
:::column:::
**[Getting started](articles/getting-started/installation.md)**
<br/>Install the engine, create a project, build and run, understand project structure.
:::column-end:::
:::column:::
**[Editor manual](articles/editor/overview.md)**
<br/>Every editor window explained, one page at a time.
:::column-end:::
:::row-end:::
:::row:::
:::column:::
**[Subsystem guides](articles/guide/scene-gameobject.md)**
<br/>Rendering, lighting, animation, physics, UI, audio, VFX and more.
:::column-end:::
:::column:::
**[Scripting](articles/scripting/csharp.md)**
<br/>C# scripts, XTask async, TypeScript scripting, hot update, behavior graphs, Timeline.
:::column-end:::
:::row-end:::
:::row:::
:::column:::
**[Platforms & publishing](articles/platforms/build-publish.md)**
<br/>Build and publish for Windows / Android / HarmonyOS / iOS / Web.
:::column-end:::
:::row-end:::
