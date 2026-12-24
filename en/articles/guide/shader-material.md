# Shaders and Materials

XEngine shaders are **dual-DSL text assets** (`.shader`): one file holds both a GLSL and a Slang implementation, and the engine picks per backend — OpenGL/WebGL2 consume the GLSL source directly, while modern backends such as Vulkan/D3D12 compile the Slang source to bytecode. A material (`.mat`) references one shader and fills in a set of property values. Both asset types can be hand-edited, and a Shader Graph node graph (`.shadergraph`) can generate the `.shader` visually.

## .shader Structure

```text
Shader "My/HeroPbr"

Properties
{
    _MainTex   ("Albedo", Color) ...
    _Metallic  ("Metallic", Range(0,1)) = 0
}

Pass "Forward"
{
    Tags { "LightMode" = "Forward" }
    Blend Off
    ZWrite On

    GLSLPROGRAM
    Vertex  { ... }
    Fragment { ... #include "XEngineCG" ... }
    SLANGPROGRAM
    ...
}
```

Key points:

- **Pass and LightMode tags** decide which pipeline stage picks up a Pass: `Forward`, `Prepass` (unified depth/normal preprocessing), `GBuffer`, `GiAlbedo` (real-time GI capture), `ShadowCaster`, `Decal`, `Fullscreen`, etc.; multiple Passes execute in declaration order;
- the **Properties** block declares material-tunable properties (colors, floats, ranges, textures, vectors) that the engine uploads automatically;
- `Blend` / `ZTest` / `ZWrite` / `Cull` raster state is configured per Pass;
- shared function libraries come in via `#include`: `XEngineCG` (core utilities), `VertexAttributes`, `StandardSurface`, `StandardLighting` (Slang side) / `Lighting` (GLSL side), plus the lighting cookies, GI probes, and LightBVH clustered lighting under `ShaderLibrary/`; Lit shaders ultimately hook into the pipeline through entry points like `CalculateForwardLighting` / `StandardCalculateLighting`.

Built-in shader families cover common needs: Standard PBR (with the full set of Prepass/GBuffer/Shadow Passes), Unlit, particles, lines, sprites and 2D lighting (SpriteLit / Light2D / Shadow2D), the UI series, three skybox types (procedural / gradient / cubemap), refraction, volumetric fog, mesh and Gizmo, and post-processing effect shaders (Bloom, TAA, GTAO, UberPost, etc.). Player builds strip shader variants according to the enabled renderer features.

## Materials (.mat)

`Material` (`XEngine.Runtime.Resources.Material`) = a shader reference (GUID) + a categorized property bag (colors/floats/integers/vectors/textures) + a list of enabled keywords:

- **Surface type** (`_Surface`): Opaque / Transparent — transparent faces enter the 2500+ render queue;
- **Render queue**: `RenderQueue`; -1 defers to the shader Pass (Geometry 2000, AlphaTest 2450, Transparent 3000, Overlay 4000);
- **Keywords**: shader variant toggles declared with `[Toggle(_KW)]` / `[KeywordEnum]`, checked in the Inspector and stored in the material;
- **Shadow casting toggle**: the `_CastShadows` property can make a material cast no shadows;
- for runtime batch parameter changes use `MaterialPropertyBlock` (no asset changes, no batching breaks).

Materials are edited in the Inspector (see [Inspector](../editor/inspector.md)); the offline toolchain:

```bash
xengine-cli material-inspect --project <project path> --material Assets/Mat/Player.mat
xengine-cli material-patch --project <project path> --material Assets/Mat/Player.mat \
  --patches '[{"path":"_properties/_colors/_MainColor/R","value":"0.5"}]' \
  --expected-before-hash <hash> --idempotency-key <key> --intent "Make the player red"
```

Patch paths look like `_properties/_floats/_EmissionIntensity` and `_properties/_textures/_MainTex/AssetID` (textures bind a GUID); `--expected-before-hash` provides drift protection, and changes are written to the operation journal.

## Shader Graph

The [Shader Graph window](../editor/shader-graph-window.md) authors shaders as node graphs; the asset is a `.shadergraph` (Echo text: property table + node table + edge table):

- **Master nodes** set the target: **Unlit** (outputs Albedo/Emission), **Lit** (PBR: Albedo/Normal/Metallic/Smoothness/Emission, wired into pipeline lighting and GI), **Decal**, **Fullscreen**;
- **Properties** carry display names, types, default values, and property attributes (`[HDR]`, `[Toggle(_FEATURE_ON)]`, `[KeywordEnum]`); consecutive groups with the same name collapse into a Foldout;
- the **node library** covers math, vectors, texture sampling, UV, gradients, fresnel, and other common operations; wires are the data flow;
- **compilation** produces `.shader` text (with both `GLSLPROGRAM` and `SLANGPROGRAM` sections complete; Lit targets automatically hook in the lighting libraries; decal/fullscreen targets emit Passes with the matching LightMode tags). Compilation is a derived step: recompile after changing the graph.

Offline tools: `shadergraph-inspect` / `shadergraph-patch` / `shadergraph-compile` (`--out` specifies the output `.shader` path).

## Custom Shader Workflow

1. Hand-write a `.shader` (start by copying the built-in `Unlit.shader`) or drop in a Shader Graph;
2. For PBR/lighting/GI, hand the fragment to the `StandardLighting` entry point instead of computing clustered lighting yourself;
3. Create a `.mat` with the shader and drag it onto a `MeshRenderer`;
4. Use keyword properties for variant toggles rather than copying shaders; player-build variant stripping is driven automatically by renderer feature toggles (global toggles live in the `StandardRenderPipelineGlobalSettings` asset).

## Related Pages

- Where lighting and GI come from inside a shader: [Lighting and Global Illumination](lighting-gi.md)
- Full-screen post effects: [Post-processing and Volumes](postprocessing.md)
- Pipeline stages and render paths: [Standard Render Pipeline](rendering-pipeline.md)
