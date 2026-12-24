# Shader Graph window

The Shader Graph window builds shaders with a node graph: a property (blackboard) sidebar on the left, a central node canvas, and compile preview; the output is a standard shader asset that materials reference as usual. Menu entry: `Window/Rendering/Shader Graph`; **double-clicking a `.shadergraph` asset** in the Project window also opens it. Create entry: `Assets/Create/Shader Graph/Standard/Lit Shader Graph` (or Unlit).

## Window layout

- **Left property sidebar** (width 140–360, draggable): the graph's public property list — the parameters exposed on the material;
- **Central canvas**: nodes and connections, with dragging, zooming, and rubber-band selection (canvas shortcuts match the general graph editor: Ctrl+S save, Delete delete, Ctrl+C/V, F frame, Space recenter);
- **Top tool strip**: Compile, save, and status text (Compiled / Compile failed / Saved); compile errors are shown inside the window.

## Properties (blackboard)

After adding properties in the sidebar, reference them in the canvas through Property nodes. Six types are supported:

| Type | Description |
|---|---|
| Float / Float2 / Float3 / Float4 | Numbers and vectors |
| Color | Color |
| Texture2D | Texture sampling input |

## Node library

| Category | Nodes |
|---|---|
| Input | Color (outputs RGBA/RGB/R/G/B/A), Float, Property, UV (outputs X/Y) |
| Sampling | Sample Texture 2D (UV input; outputs RGBA/RGB/A) |
| Math | Add, Subtract, Multiply, Divide, Lerp (A/B/T), Power, Clamp (In/Min/Max), Saturate, OneMinus, Abs, Split (splits R/G/B/A/RGB), Combine |
| Geometry | Position, Normal, View Direction, Vertex Color, Fresnel |
| UV transforms | Tiling and Offset (UV/Tiling/Offset → Out) |
| Master nodes (Master Stack) | **MasterLit** (lit), **MasterUnlit** (unlit), **MasterDecal** (decal), **MasterFullscreen** (fullscreen post-processing) |

Each master node exposes vertex/fragment output port groups; connecting computation results into the matching ports completes the shading logic. Template graphs (such as the default Unlit template) demonstrate the minimal wiring of `Sample Texture 2D × Color → master node Albedo`.

## Compilation

- **Compile** deterministically compiles the graph into the XEngine shader DSL: the same graph **generates both GLSLPROGRAM and SLANGPROGRAM program blocks**, which are then used across the six graphics backends by the engine's shader compiler (the Slang/glslang toolchain);
- The Lit target automatically wires in the forward-lighting include (light list, shadow sampling — the same as ordinary materials);
- On compile failure the window shows the error message; fix the connections or port types and retry;
- After saving, materials referencing the shader update immediately.

## Workflow suggestions

1. Start from a Lit or Unlit template created from the Create menu;
2. First define in the property sidebar the parameters to expose on the material (Tiling, main color, intensity, etc.);
3. Use math nodes to transform inputs into the master node ports, compiling to verify as you go;
4. Choose MasterLit / MasterFullscreen targets respectively for complex lighting / post-processing effects.

## Related pages

- The shader DSL and material system: [Shaders and materials](../guide/shader-material.md)
- Fullscreen graphs working with the post-processing stack: [Post-processing and Volumes](../guide/postprocessing.md)
- Pipeline integration and render paths: [Standard Render Pipeline](../guide/rendering-pipeline.md)
- Shader graph asset API: [ShaderGraphAsset](xref:XEngine.Runtime.Rendering.ShaderGraphAsset)
