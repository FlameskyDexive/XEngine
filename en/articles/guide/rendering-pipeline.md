# Standard Render Pipeline

XEngine's built-in pipeline is the **Standard Render Pipeline (SRP)**: one set of C# pipeline code runs on six RHI backends (D3D12 / Vulkan / OpenGL / Metal / WebGPU / WebGL2), providing four render paths — Forward, Deferred, Forward+, Deferred+ — plus an optional 2D renderer. The project configures the pipeline through two Echo text assets:

- **Pipeline asset** (`.pipeline`, `StandardRenderPipelineAsset`) — global defaults: HDR, render scale, shadow atlas, anti-aliasing, upscaling filter; new projects get `Assets/Settings/Pipeline/New Standard Render Pipeline Asset.pipeline`;
- **Renderer asset** (`.renderer`, `StandardRenderData`) — render path and renderer features, referenced by GUID from the pipeline asset's `Renderer` field.

Assign the pipeline asset to the project in the Graphics section of [Project Settings](../editor/preferences-and-settings.md); each quality tier can also override it with its own pipeline asset (see "Quality Tiers" below).

## Pipeline Asset (.pipeline)

| Field | Description |
|---|---|
| `Hdr` | High dynamic range rendering (pairs with post-processing tone mapping) |
| `RenderScale` | Internal render resolution ratio (0.1–2) |
| `ShadowAtlasSize` | Shadow atlas edge length (512–8192, powers of two) |
| `ShadowDistance` / `MaxShadowCascades` / `ShadowsEnabled` | Directional light shadow range and cascades |
| `SoftShadowQuality` | Soft shadow sampling tier (Low 4 / Medium 8 / High 16 taps) |
| `Antialiasing` | None / **MSAA** / **TAA** (a camera's own FXAA/SMAA takes precedence over the pipeline default) |
| `MsaaSamples` | MSAA sample count (2/4/8, clamped to device capability) |
| `UpscalingFilter` | Auto / Linear / Point / **FSR** / **STP**; with TAA or STP the temporal history is reused for upsampling |
| `AllowPostProcessAlphaOutput` | Keep target alpha through post-processing in HDR |
| `Renderer` | GUID pointing at a `.renderer` |

## Renderer Asset (.renderer)

| Field | Description |
|---|---|
| `RenderingPath` | **Forward** (default) / **Deferred** (GBuffer + deferred lighting) / **ForwardPlus** / **DeferredPlus** — the two Plus paths use LightBVH clustered lighting |
| `Kind` | **Standard 3D** (default) or **Renderer2D** — the 2D renderer lights sprites with Light2D and does not use 3D shadow atlases |
| `LodCrossFade` | LOD cross-fade: none / dither / stencil |
| `DepthPriming` | Reserved field |
| `RendererFeatures` | A serializable list of renderer features |

Transparent objects always go through Forward; Overlay cameras are skipped in the Deferred path. The basic Forward flow has 7 built-in stages (from pipeline preparation to final output); Deferred adds two more stages, GBuffer and deferred lighting. LightBVH clustered lighting contributes to additional-light evaluation on all 3D paths.

## Renderer Features

The engine's built-in screen-space features are registered to the renderer on demand (code calls `StandardRenderPipeline.Default.AddRendererFeature(...)`; tests and the editor go through the same entry point):

- **GTAO** — horizon-based ambient occlusion (after opaque);
- **Screen-space reflections (SSR)**;
- **Screen-space GI (SSGI)** — a screen-space gather for real-time GI (see [Lighting and Global Illumination](lighting-gi.md));
- **Screen-space decals** — pairs with the `DecalProjector` component in the scene;
- **Screen-space shadows** — directional light contact shadows.

Enabling any feature automatically spins up the required position/depth/normal preprocessing; for the same feature type, a camera `ImageEffect` and the feature are mutually exclusive — they never apply twice.

## Quality Tiers

`QualitySettings` has two tiers, **Preview** and **Full**: editor views default to Preview (shadow atlas capped at 2048, heavy post-processing skipped), while player builds and Play mode use Full. Each tier can also bind its own pipeline asset override (the per-tier pipeline in Quality settings); switching tiers at runtime re-resolves the active pipeline immediately. Tiers also control LOD bias, anti-aliasing defaults, and color space.

## Cameras and Render Path Interaction

The [Camera](xref:XEngine.Runtime.Camera) component drives per-frame rendering:

- `ClearFlags` (skybox / solid color / depth only / don't clear) and `ClearColor`;
- `CullingMask` culls by layer; `RenderingLayers` adds another layer of lighting filtering on the light/renderer/decal side;
- **Camera stack**: a Base camera holds a `CameraStack`; Overlay cameras (`RenderType` = Overlay) composite onto the Base camera's color in order, and the last camera performs the output blit;
- the `Viewrect` normalized viewport supports split screen; `Depth` orders multiple Base cameras;
- `Target` can render to a RenderTexture; `HDR` and `RenderScale` can be overridden per camera;
- the `Effects` list attaches camera-level `ImageEffect`s (Bloom, DoF, TAA…; see [Post-processing and Volumes](postprocessing.md)).

Scripts participate in per-frame renderable and light collection through `OnRenderCollect(camera, renderables, lights)`.

## Virtual Geometry

High-poly scenes can switch to virtual geometry rendering: the `VirtualGeometryRenderer` component replaces `MeshRenderer`, selecting and culling per **cluster** driven by screen-space error:

- `PixelError` — the allowed screen-space error (pixels); the shadow pass relaxes it by `ShadowPixelErrorScale`;
- `UseGpuCulling` — backends with compute shaders (Vulkan/D3D12/Metal) use GPU culling, the rest use CPU;
- meshes build multiple detail levels per cluster; the resident GPU vertex buffer has a byte budget, and idle clusters are evicted per frame.

Statistics (visible cluster/triangle counts) are exposed on the component for tuning.

## Debugging and Statistics

The Game view has built-in render statistics (frame time, draw calls, and effective values such as `RenderStats.Last.MsaaSamples`); the runtime rendering debugger and frame debugger inspect stage by stage and draw by draw (covered further in the editor manual and [CLI skills](../getting-started/cli-and-mcp.md)).

## Related Pages

- Lighting, shadows, and global illumination: [Lighting and Global Illumination](lighting-gi.md)
- Shaders, Shader Graph, and materials: [Shaders and Materials](shader-material.md)
- Post-processing and Volumes: [Post-processing and Volumes](postprocessing.md)
