# Particles and VFX

The engine provides two VFX systems: **CPU particles** (`ParticleSystemComponent`, built
into the Runtime, available on any device) and **Effect Graph** (the `com.xengine.vfx`
optional package, node-based GPU particles, requiring compute shader support). 2D
skeletal/frame animation effects are handled by the animation and Spine packages (see
[Animation System](animation.md)).

## CPU Particles: ParticleSystemComponent

[ParticleSystemComponent](xref:XEngine.Runtime.ParticleSystem.ParticleSystemComponent)
attaches from the `GameObject/Effects/Particle System` menu and is driven by modular
parameters:

- **Emission**: the `Initial` module (initial velocity, color, size, lifetime, random
  ranges) and the `Emission` module (rate, bursts); global parameters `MaxParticles`,
  `Duration`, `Looping`, `PlayOnEnable`, `Prewarm`, `SimulationSpeed`, `RandomSeed`,
  `SimulationSpace` (local/world).
- **Over-lifetime curves**: `SizeOverLifetime`, `ColorOverLifetime`, `RotationOverLifetime`,
  `VelocityOverLifetime`, `ForceOverLifetime`, `LimitVelocityOverLifetime`.
- **Environment interaction**: `Collision` (plane/world collision), `Noise` (noise field
  disturbance).
- **Rendering**: `RenderMode` supports Billboard, Stretch (`VelocityScale` / `LengthScale`
  stretching), and Mesh (`RenderMesh`); `RenderAlignment` controls alignment, the `UV`
  module does flipbook frame animation, plus `SizeBySpeed`, `Trails`, `Light` (particle
  glow), `SubEmitter` (sub-emitters, e.g. explosion sparks), and `ParticleCustomData`
  (custom data channels).

CPU particles suit small-to-medium effects (icon bursts, falling leaves, hit sparks) and
are the fallback on devices without compute shaders and on low-end mobile platforms.

## GPU Particles: Effect Graph

`com.xengine.vfx` provides **node-based GPU particles**; the asset is `.vfx` (Echo text:
`Contexts` / `Blocks` / `Operators` / `Edges`), attached and played via the
`VisualEffect` component (menu `Effects/Visual Effect`). The render pipeline:

1. CPU counts spawns (constant rate, distance-based spawning, periodic bursts,
   instantaneous burst on Play);
2. The **Init** compute shader: writes new particles into a ring buffer, can offset by
   emitter shape (sphere/box/cone/circle), and can override position/color/size with a
   texture attribute map (`AttributeMap`);
3. The **Update** compute shader: integration + alive compaction, blending color/size
   curves by age;
4. **WriteArgs**: generates indirect draw arguments, rendered with `DrawIndexedIndirect`.

Output forms: billboard quads, mesh instances (`OutputParticleMesh`), strip trails
(`OutputParticleStrip`), or planar projected decals (`OutputParticleDecal`). Optional
capabilities include flipbook frame animation, plane collision (ignore/kill/bounce) and
SDF collision (sphere/box/cylinder/cone/3D texture), curl-noise turbulence, GPU events
(spawn child particles OnDie, count OnCollide), Lambert/Blinn-Phong lighting, soft
particles (depth fade), refraction distortion (heat haze), particle point lights,
far-to-near sorting, camera-distance fade, motion vectors, and velocity-aligned
orientation.

**Device requirements**: compute shaders are required (Vulkan preferred). Backends without
compute (OpenGL/WebGL2/Null) keep the Play/Stop interface but do not simulate or draw.

### Blackboard and Templates

`.vfx` assets are edited in the Effect Graph window (`Window/Effects/Effect Graph`,
opened by double-clicking the asset) with a node canvas + blackboard + compile + GPU
preview; `Assets/Create/Effects/Effect Graph` creates new ones. On the instance side,
`SetFloat` / `SetVector3` / `SetVector4` / `SetTexture` override blackboard properties
(`SpawnRate`, `Gravity`, `StartColor`, `MainTexture`, `CollisionMode`,
`TurbulenceIntensity`, etc.); `ResetExposedOverrides()` restores the graph defaults.
Template overview:

| Template | Spawn mode | Description |
|---|---|---|
| Empty | None | Empty graph with the four contexts |
| Loop | Constant rate | Gravity + plane bounce + spherical SDF + billboard output |
| Burst | Burst | One-shot count on Play, killed outside a plane |
| Trail | High rate, short lifetime | Color fade + strip trails |
| Mesh | Constant rate | Mesh instance output (`SetMesh` supported) |
| Subgraph | Hosts a Loop | A subgraph operator inlining the subgraph's Update fade |
| Decal | Constant rate | Decal quads projected onto collision planes |

## Agent and CLI Workflow

`.vfx` is a text asset, naturally suited to toolchain operations:

- Offline: `xengine-cli vfxgraph-create` (build a graph from a template),
  `vfxgraph-inspect` (inspect structure), `vfxgraph-compile` (compile).
- Running editor (`--serve`): `runtime_vfx_state` / `runtime_vfx_preview` for live
  inspection and preview.
- Agent skills: `inspect-vfx-graph` and `edit-vfx-graph` (see cli/skills).

## Choosing Between Systems

Priority: prefer Effect Graph (GPU simulation + massive particle counts + rich output
forms); use CPU particles when target platforms lack compute shaders or the effect volume
is small; for 2D frame animation, use sprite flipbooks directly (the `UV` module or the
animation system's flipbook support).
