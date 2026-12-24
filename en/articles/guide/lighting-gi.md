# Lighting and Global Illumination

XEngine's lighting system covers real-time lights and shadows, environment and fog, reflection/light probes, and two global illumination routes: **baked** (lightmaps + probe SH) and **real-time** (Surface Cache GI). The scene environment (sky, ambient light, fog) is configured in one place on the [Scene](xref:XEngine.Runtime.Resources.Scene); this article focuses on components and workflows.

## Light Components

The three real-time light types are components derived from [Light](xref:XEngine.Runtime.Light), attached to GameObjects: `DirectionalLight`, `PointLight`, and `SpotLight`.

Shared fields (on the `Light` base class):

- `Color` + `Intensity`; `Unit` switches photometric units (unitless / lux, with a reference distance);
- `CastShadows` / `ShadowQuality` (hard/soft) / `ShadowStrength` / `ShadowBias` / `ShadowNormalBias`;
- `BakeMode` — **Realtime / Mixed / Baked**: Baked lights drop out of real-time collection entirely and only enter the bake; Mixed lights bake their indirect contribution while their direct light stays real-time;
- `Cookie` — an RGB mask texture: directional lights project it orthographically (`CookieSize`); point/spot lights go into a shared cookie atlas; `CookieIntensity` controls the blend;
- `RenderingLayers` — 8 named bits deciding which renderers are affected (independent of camera culling; see [Standard Render Pipeline](rendering-pipeline.md)).

Directional lights add cascade settings: cascade count (2/4), `ShadowDistance`, uniform or custom split ratios, cascade transition width, and far-range fade-out. Point/spot lights each have their own resolution tiers; spot lights have a smooth falloff between inner and outer cone angles.

## Shadows

All real-time shadows go into a single **shadow atlas** (pipeline asset `ShadowAtlasSize`), with static/dynamic casters managed in separate layers; soft shadows use PCF kernels (Low 4 / Medium 8 / High 16 taps). Directional light shadows sample per cascade, fading out smoothly beyond `ShadowDistance`, or cross-fading into baked shadows in ShadowMask mode. The optional "screen-space shadows" renderer feature extracts directional light contact shadows from the depth map (see [Standard Render Pipeline](rendering-pipeline.md)).

## Environment and Fog

Scene-level settings (the editor's Environment panel, serialized into the `.scene`):

- **Skybox**: procedural / solid color / gradient / custom material; a camera's `ClearFlags` may reuse the scene skybox;
- **Ambient light**: uniform single color or hemispherical (sky/ground two-color); intensity and color feed the GI term of all Lit shaders;
- **Fog**: linear / exponential (squared) distance fog; **height fog** supports two-layer density stacking, height falloff, start/end distances, and directional light transmittance tinting; a scene can also place `FogVolume` components for local volumetric fog (up to 16 participate in the blend).

## Probes and Reflections

- **ReflectionProbe**: two modes, Baked or Realtime; an axis-aligned box influence area, `BlendDistance` controls the edge transition, `BoxProjection` enables box-projection correction, and `Importance` decides the blend weight;
- **LightProbeGroup**: places baked light probes; at bake time probe SH is tetrahedralized, and at runtime dynamic objects sample it through tetrahedral interpolation (`LightProbeVolume` / adaptive probe volumes).

## Baking: Lightmaps and ShadowMask

The editor Lighting window (see [Lighting Window](../editor/lighting-window.md)) drives the CPU photon baker:

- it collects renderers flagged lightmap-static and lights in the scene, unwrapping the atlas with each mesh's UV2 (falling back to UV0 when absent);
- tunables: atlas size (default 1024), texels per unit, iterations, bounce count, sample count, Russian roulette, probe samples, edge padding, geometry-guided a-trous denoising, and whether sky/ambient color serves as ray-end radiance;
- outputs are written to a `<scene name>_lightmaps/` folder: **lightmap atlas pages** (RGBM-encoded PNG or linear EXR), an optional directional lightmap (dominant indirect direction + directionality), an optional **ShadowMask** page (R channel = main directional light occlusion, GBA = mixed additional lights), and probe SH data — all registered into the scene's `BakedLighting`.

Mixed lighting modes decide how baked and real-time results composite: **BakedIndirect** (only indirect is baked; shadows are fully real-time), **Shadowmask** (static shadows are baked into the mask and multiplied with real-time shadows), **DistanceShadowmask** (real-time shadows within `ShadowDistance`, baked shadows beyond, smoothly cross-faded), and **Subtractive** (all direct light baked; real-time shadows push the lightmap toward a subtractive shadow tint).

## Real-time GI: Surface Cache

Fully dynamic, bake-free global illumination (`GiMethod.SurfaceCache`); one code path runs on all six backends:

1. **Surface radiance cache**: outgoing radiance of opaque surfaces is sourced from screen-space color + depth/normal (unified preprocessing);
2. **SSGI gather**: per-pixel cosine-distributed screen-space rays (blue-noise jitter + Halton temporal jitter) march depth, accumulate temporally into the camera history, then composite through an edge-aware bilateral blur;
3. **Irradiance probe volume**: a camera-following tiled probe grid (octahedral-encoded irradiance tiles + depth-moment visibility); each frame a rotating subset of tiles refreshes with EMA blending — covering off-screen and behind-the-camera content that screen-space rays cannot reach;
4. **Shader reconstruction**: Lit shaders sample the probe volume in their GI term (trilinear + bias/visibility) and add SSGI detail on top; statically baked objects keep the lightmap path and dynamic objects keep the probe SH path, without interfering with each other.

Three places to configure:

- **Scene** (`Gi` parameters): on/off, method (ScreenSpace / SurfaceCache), tracing mode (Auto/Software/Hardware), quality tier (Low/Medium/High/Ultra/Custom), intensity, cache size/capacity/per-frame updates, multiple bounces;
- **QualitySettings**: quality tiers scale caches and budgets uniformly;
- **GiVolumeComponent** (attached to a [Volume](postprocessing.md)): overrides scene parameters item by item, blended by camera position — high settings nearby, automatic degradation at distance.

Backends without compute shaders, such as WebGL2/OpenGL, run the fragment path end to end; when half-float render targets are unavailable, SSGI automatically degrades to 8-bit targets (probe refresh is skipped) while everything else keeps working.

## Workflow Recommendations

- Small scenes, or after art lock: bake directly (BakedIndirect/Shadowmask) + probes for the lowest runtime cost;
- Large worlds, day/night cycles, frequent changes: enable Surface Cache real-time GI; statics can go unbaked;
- Both can coexist: statics on lightmaps, dynamics on real-time, with tier switching and Volume overrides for performance scaling.

For image control beyond reflections and GI (Bloom, tone mapping, etc.) see [Post-processing and Volumes](postprocessing.md); for how materials receive GI see [Shaders and Materials](shader-material.md).
