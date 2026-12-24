# Effect Graph (VFX) window

The Effect Graph window builds GPU particle effects with a node graph: a vertical arrangement of Contexts → Blocks, plus a property blackboard and an embedded GPU preview. The output is a `.vfx` asset, played in the scene through the **Visual Effect** component (`Effects/Visual Effect`); the classic Particle System remains available for traditional particles. Menu entry: `Window/Effects/Effect Graph` (provided by the `com.xengine.vfx` package); **double-clicking a `.vfx` asset** in the Project window opens it directly; create entry: `Assets/Create → Effects/Effect Graph`.

## Window layout

- **Left property sidebar** (140–320, draggable): the graph's public property blackboard;
- **Central canvas**: context nodes with their attached Block lists;
- **Right embedded preview strip** (140–280, draggable): a real-time GPU preview showing summaries such as the spawn rate (like `Rate 60`);
- **Top tool strip**: the Compile button and compile error display.

Editing the blackboard layers onto a unified snapshot-based Undo; changes can be reverted with Ctrl+Z.

## Graph structure: contexts and blocks

Effects are arranged vertically by lifecycle into four **context** types; Blocks hang inside their context top to bottom and execute in order:

| Context | Role | Common blocks |
|---|---|---|
| **Spawn** | Spawn timing and counts | Constant Spawn Rate, Spawn Over Distance, Burst, Periodic Burst |
| **Initialize** | Initialize particle properties | Set Velocity / Set Color / Set Size / Set Lifetime, Position Shape, Sequential, Inherit Velocity |
| **Update** | Per-frame evolution | Gravity, Color Over Life, Size Over Life, Size Over Speed, the Add/Multiply/Overwrite families (position/color/size/velocity/lifetime/age) |
| **Output** | Presentation | Output Particle Quad (quads), Mesh, Strip, Decal |

Block execution order is the list order; multiple Blocks can be stacked within the same context to combine behaviors.

## Property blackboard

Blackboard properties become adjustable parameters on the component after compilation. The sidebar provides quick buttons:

- **Add Float**, **Add Vector**, **Add Texture**;

Full type support: Float, Float2, Float3, Float4, Color, Texture, Mesh, Texture3D. Property nodes can be referenced in Block parameters, enabling "one graph, many parameter sets" reuse.

## Compilation and preview

- **Compile** compiles the graph into GPU particle settings (`VfxGraphCompiler`); errors are shown inside the window;
- The embedded preview renders the current graph with the actual GPU pipeline, so parameter tuning is visible instantly;
- After saving, the `.vfx` asset's runtime configuration — swapping materials, adjusting capacity, etc. — can be edited in the Inspector.

## Typical workflow

1. Create a new Effect Graph, starting from the template contexts (Spawn → Initialize → Update → Output);
2. In Spawn, use Constant Spawn Rate for the base rate and Burst for spikes;
3. In Initialize, set the initial color/size/lifetime; Position Shape decides the emission volume;
4. In Update, stack Color/Size Over Life for lifecycle animation and Gravity for physical tendency;
5. In Output, pick quad or strip output; compile and check the preview, leaving blackboard properties for the scene to override as needed.

## Related pages

- The runtime of particle systems and Effect Graph: [Particles and VFX](../guide/vfx.md)
- Related packages (rendering and effects): [Rendering and effects packages](../packages/rendering-fx.md)
- Combining effects with the timeline: [Timeline window](timeline-window.md)
