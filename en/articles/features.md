# Feature tour

XEngine is a pure C#/.NET 11 open-source game engine: a component-based object model,
text-first source assets, six rendering backends, and a complete editor toolchain. This article
tours the engine's module capabilities; for a project overview and quick start see the
repository README: <https://github.com/FlameskyDexive/XEngine>. Every capability is implemented
in the repository and covered by an automated test suite (6,000+ xUnit test methods).

## Core runtime & editor

| Module | Capabilities |
|---|---|
| **Object model** | GameObject + MonoBehaviour components, tags and hierarchy, Inspector-configurable persistent callbacks, full lifecycle semantics |
| **Scenes & prefabs** | Scene system with fog and ambient light; nested prefabs with Apply / Revert / Break Instance and override tracking |
| **Editor** | Scene view, Hierarchy, Inspector, Project browser, Console, Game view, Profiler, package manager, preferences, build configuration; dockable panels with persisted layouts, drag-and-drop, multi-select, search filters, asset thumbnails with 3D previews, transform gizmos, full undo/redo, rebindable shortcuts, editor themes, in-editor play preview, script hot reload |
| **Localization** | Editor UI available in 12 languages (EN, DE, ES, FR, IT, JA, KO, PL, PT, RU, TR, ZH) |
| **Scripting** | C# on .NET 11 / CoreCLR; `dotnet build` compiles the Game and Editor assemblies; assembly definitions; managed and native plugins |
| **XTask** | Zero-allocation async/coroutine library (see [XTask async](scripting/xtask.md)) |
| **Serialization** | Echo text serializer + Roslyn source generator — source assets are human-readable, `git diff` friendly, and directly AI-editable |
| **Input** | Input Action system: action phases, composites, and processors; keyboard, mouse, and gamepad ([Input system](guide/input.md)) |
| **Math** | 64-bit math library — `Float4x4`, quaternions, `Transform2D`, AABB, Bounds, frustum, cone, Ray, Plane, Rect, and more |

## Gameplay systems

| Module | Capabilities |
|---|---|
| **3D physics** | Rigidbodies; box/sphere/capsule/cylinder/cone/convex hull/mesh/terrain colliders; wheel colliders with suspension and ground-slip; ball/hinge/fixed/distance/prismatic/universal joints and constraints; character controller; triggers; raycasts and shape queries |
| **2D physics** | Per-scene `PhysicsWorld2D` (1 unit = 1 meter), `Rigidbody2D`, box/circle/capsule/polygon/composite colliders, collision and trigger events, NonAlloc raycasts and shape queries, debug drawing |
| **Animation** | Skeletal animation and blend shapes; Animator state machines (layers, AvatarMask, root motion, CrossFade, blend trees); humanoid bone mapping and retargeting; animation clip editor with curves and events ([Animation system](guide/animation.md)) |
| **Playable & Timeline** | PlayableGraph runtime and custom Playables; visual Timeline editor — tracks, clips, blending, signals |
| **Navigation** | NavMesh baking, `NavMeshSurface` / `NavMeshAgent` / `NavMeshObstacle` / `NavMeshLink`, modifiers and volumes, dynamically rebuilt tile cache, crowd simulation and pathfinding queries (optional package, see [Navigation system](guide/navigation.md)) |
| **Audio** | Spatial 3D audio with attenuation and Doppler; WAV / MP3 / OGG / FLAC; effect chains (delay, distortion, biquad filters, reverb, phaser) and a custom effect interface |
| **UI** | GameObject-driven UI including World Space: `RectTransform` layout, buttons, sliders, layout groups, drag-and-drop events; retained-mode XGUI package (rich text, hyperlinks, inline sprites, safe area, IME input, batching) |
| **2D** | Sprites, atlases, sorting groups, nine-slice, Tilemap with palettes and rule tiles, SpriteShape splines, pixel-perfect camera, 2D skeletal animation, Spine runtimes, PSD and Aseprite importers ([2D suite](guide/2d-suite.md)) |
| **Terrain** | Quadtree-LOD heightmap terrain, Splatmap painting, GPU-instanced grass, tree rendering with distance LOD, terrain holes, and a dedicated sculpting editor |
| **VFX** | Node-based GPU effect graph (spawn/initialize/update/output blocks, flipbooks, mesh output, lit particles, SDF and plane collision, turbulence, soft particles, subgraphs), plus a GPU-instanced classic CPU particle system ([Particles & VFX](guide/vfx.md)) |

## Graphics & rendering

**One RHI abstraction, six graphics backends**: Direct3D 12 · Vulkan · OpenGL · Metal · WebGPU ·
WebGL2. Vulkan, D3D12, and OpenGL are the currently fully validated desktop paths; Metal,
WebGPU, and WebGL2 are being onboarded.

- **Dedicated render thread** and an extensible, scriptable render pipeline
  ([Standard Render Pipeline](guide/rendering-pipeline.md))
- **Universal render pipeline** — `PipelineAsset` / `ScriptableRenderer` / `RendererFeature` /
  Volume / RenderGraph / RTHandle / camera stacking (Forward+, STP, SSGI, APV, LOD cross-fade)
- **Render paths** — Forward-Lit, Forward+, deferred GBuffer, Renderer2D
- **RenderGraph** — transient resources and raster/compute passes
- **Real-time GI** — screen-space GI plus DDGI dynamic irradiance probe volumes, validated on
  all six backends
- **Virtual Geometry** — GPU-driven fine-grained culling, cluster selection, and residency
  management
- **Shader Graph** — node editor plus CLI `inspect` / `patch` / `compile`, outputting GLSL and
  Slang
- **Custom shader language** — `#include`, multi-pass, keywords, and variants
  ([Shaders & materials](guide/shader-material.md))
- **Lighting** — HDR + PBR metallic workflow; per-light shadows for point/spot/directional
  lights, up to 4 cascade levels, point-light cube shadows, dynamic shadow atlases, light
  cookies, rendering layers, reflection probes, baked light probes, and progressive lightmap
  baking ([Lighting & global illumination](guide/lighting-gi.md))
- **Post-processing** — multiple tone mappers, Bloom, FXAA / SMAA / TAA, GTAO, screen-space
  reflections, Bokeh depth of field, volumetric fog, lens flares, screen-space shadows and
  decals, grain/vignette/chromatic aberration; the optional Post Processing package adds the
  Layer / Volume / Profile workflow
- **Volume framework** — global and local blending through `.volumeprofile` assets
- **Renderers** — meshes, skinned meshes, lines, sprites, GPU instancing, frustum culling, LOD
  cross-fade with stencil
- **Extras** — render textures, Texture3D, grab pass (depth-aware refraction/heat
  haze/frosted glass), transparency, procedural/cube/gradient skyboxes, STP temporal
  upscaling, MSAA
- **Debugging** — Frame Debugger (event tree, RT previews, full state inspection) and the
  Rendering Debugger

## Content pipeline

| Module | Capabilities |
|---|---|
| **Asset database** | GUID references via `.meta` files, import cache with automatic re-import on file watching, attribute-based custom importers, deterministic GUID sub-assets, bidirectional dependency tracking, multithreaded loading |
| **Formats** | Models GLTF / GLB / OBJ / FBX; textures PNG / JPG / BMP / TGA / PSD / HDR / DDS / EXR; audio WAV / MP3 / OGG / FLAC; 2D additionally Aseprite and layered PSD with bones |
| **AssetBundles & hot updates** | Bundle build pipeline, Provider/Handle reference counting, manifest version management, virtual file system with streaming, LZ4 compression, layered downloader and decryption ([AssetBundle](guide/assetbundles.md)) |
| **Build system** | Standalone player export, `.xenginepak` packed assets, export-only-used-assets, per-platform build configuration and configuration UI ([Build & publish](platforms/build-publish.md)) |
| **Process-aware** | Every edit records author/intent/delta into a queryable operation journal — equally open to humans and agents |

## First-party packages

Core 2D and rendering primitives are built into the engine; everything else comes as optional
`com.xengine.*` packages installed through the in-editor package manager or `xengine-cli`:

- **2D** — the `feature.2d` meta-package and `2d.*` sub-packages (animation, tilemap, pixel
  perfect, PSD/Aseprite importers, etc.), Spine family runtimes
- **Rendering & FX** — Post Processing, Effect Graph (VFX), RPG particle effects, GPU
  Animation, Bone Cloth
- **Gameplay & tools** — AI Navigation, Camera Rig, Input System, NodePlay, Timeline, Terrain,
  Voxel World, Geometry Builder, Unity asset import
- **UI** — XGUI, XUI, FairyGUI, Hudmesh, WebSurface
- **Scripting & platforms** — XTS TypeScript, IL Interpreter, Ads, plus Android / HarmonyOS /
  iOS / Web build support modules

For the complete catalog and per-package descriptions see the
[package overview](packages/index.md).

## AI-native toolchain (MCP)

XEngine opens itself to AI agents and the CLI (`xengine-cli`) through **MCP over stdio**, on
two channels:

- **Offline host — 120+ tools**: operate the project on disk without a running editor — scene
  and prefab editing, asset import/search/inspection/patching, Animator state machines and
  blend trees, NavMesh, Shader Graph, VFX Graph, Volumes, materials, package management,
  builds and headless runs, and more.
- **In-editor runtime — 20+ tools** (`--serve`): play mode control, live scene modification,
  selection, menus, screenshots, render statistics, frame debugging, animation and VFX
  previews.

Safety guardrails are part of the protocol: a capability catalog with four risk levels,
`dryRun` previews, concurrency-edit hash prechecks, idempotency keys, and a process journal
recording author/intent/delta for every change. There are also 40+ authoring skill documents
for agents to follow per workflow, and a generative asset gateway — `gen_submit` and related
tools connect to multiple generation services (3D models, sprites, skyboxes, audio, images),
with generation recipes written into the asset `.meta` so any asset can be regenerated
reproducibly. See [xengine-cli & MCP](getting-started/cli-and-mcp.md) for details.

## Performance culture

Performance decisions always come from **measured frame times, throughput, allocations, and
GPU cost** — never intuition. The repository enforces this:

- **`XEngine.Analyzers` (PR0001–PR0007)** — Roslyn analyzers targeting per-frame CPU hot
  paths: LINQ disabled, `[HotPath]` detection, allocation detection; relaxing a rule requires
  benchmark evidence and matching tests.
- **Performance contract tests** — zero-allocation probes with per-round reproducible
  allocation byte counts, plus frame-loop contract tests.
- **Byte-level screenshot regression across graphics backends** — rendering changes that alter
  pixels cannot sneak in.

Representative measurements: XTask synchronous completion at 0.93 ns / 0 B allocated; six
Transform paths at 0 B allocated; editor idle at 0.365% of a single core (empty scene,
Release, 30-second sample).
