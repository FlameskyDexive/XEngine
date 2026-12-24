# Post-processing and Volumes

XEngine has two coexisting post-processing routes:

1. **Built-in Volume framework** — shipped with the core pipeline: the `Volume` component + `.volumeprofile` assets; effect values blend smoothly between the scene's Volumes based on camera position, executed by the pipeline's built-in stage;
2. **Post Processing package** (`com.xengine.postprocessing`, optional install) — the layer/volume/profile trio: cameras get a `PostProcessLayer`, the scene holds `PostProcessVolume`s, and effects are defined in a `.postprofile`; per-camera per-layer enabling and anti-aliasing.

One visual style needs only one route; both execute in the "post-processing" stage of the [Standard Render Pipeline](rendering-pipeline.md), controlled by quality tiers (the editor's Preview tier automatically skips heavy post-processing).

## Built-in Volume Framework

- **Volume component**: `IsGlobal` (applies globally) or a local box using the Transform's scale as AABB half extents; `Weight` (0–1 weight), `BlendDistance` (falloff distance outside the box), `Priority` (lower priorities apply first, higher priorities override); `Profile` references a `.volumeprofile`;
- **VolumeProfile asset**: a set of `VolumeComponent` effect blocks; every field has a matching `Override…` toggle — only fields with the override checked participate in blending;
- **VolumeManager**: registers all Volumes, computes weights by camera position, and interpolates a blended stack (`VolumeStack`); pipeline stages take effect parameters from the stack.

Built-in effect blocks (`XEngine.Runtime.Rendering` namespace):

| Effect block | Controls |
|---|---|
| `BloomVolumeComponent` | intensity, threshold, iterations, soft knee, diffusion radius, tint, clamp, composite curve |
| `TonemapVolumeComponent` | tone mapping type (AgX etc.), contrast, saturation |
| `DepthOfFieldVolumeComponent` | focus (auto/manual) and other bokeh depth of field |
| `MotionBlurVolumeComponent` | motion blur |
| `ColorAdjustmentsVolumeComponent` | exposure, color temperature, hue, final saturation |
| `ColorGradingLutVolumeComponent` | LUT color grading |
| `VignetteVolumeComponent` | vignette |
| `RadialBlurVolumeComponent` / `ScreenFadeVolumeComponent` | radial blur, screen fade in/out |
| `ScreenSpaceLensFlareVolumeComponent` | screen-space lens flare |
| `CameraFilterVolumeComponent` | camera filters |
| `FogVolumeComponent` / `GiVolumeComponent` | volumetric fog, real-time GI overrides (see [Lighting and Global Illumination](lighting-gi.md)) |

Custom effects: derive from `VolumeComponent`, implement `Interp` (interpolate toward a target state by a factor) and `ResetToDefault` (reset defaults so the stack can reuse the instance), then add `Override…` toggles to fields to join the blend.

`.volumeprofile` is Echo text and can be edited offline:

```bash
xengine-cli volume-inspect --project <project path> --volume Assets/Settings/Default.volumeprofile
xengine-cli volume-patch --project <project path> --volume Assets/Settings/Default.volumeprofile \
  --patches '[{"path":"Components/$values/0/OverrideType","value":"true"},
              {"path":"Components/$values/0/Type","value":"3"}]' \
  --expected-before-hash <hash> --idempotency-key <key> --intent "Default to AgX tone mapping"
```

The scene `Volume` component itself is patched with `scene-component-patch` (`IsGlobal`/`Weight`/`BlendDistance`/`Priority`/`Profile`); see [xengine-cli and MCP](../getting-started/cli-and-mcp.md). New projects' `Assets/Settings/DefaultVolumeProfile.volumeprofile` ships with AgX tone mapping enabled.

## Post Processing Package

Install from Package Manager (an optional official package; see [Package Overview](../packages/index.md)); it supports Windows / Linux / macOS / Android / HarmonyOS.

**Quick start**:

1. Select the camera and add the **Post-process Layer** component (or GameObject / Volume / Post-process Layer);
2. Create a `.postprofile` via `Assets / Create / Rendering / Post-process Profile`;
3. Add effects to the profile (Bloom, Color Grading, Vignette…);
4. Place a **Post-process Volume** in the scene, check **Global**, and bind the profile.

Layer blending logic: it finds all `PostProcessVolume`s affecting the camera via the camera transform (or `volumeTrigger`), blends the final parameters by weight, and injects them into the pipeline as an engine `ImageEffect`; each camera's **Anti-aliasing** dropdown can stack FXAA / SMAA / TAA on top. `breakBeforeColorGrading` skips tone mapping for HDR exports.

Built-in effect list:

| Effect | GPU implementation |
|---|---|
| Bloom | `BloomEffect` |
| Color Grading | `CinematicEffects` + `TonemapperEffect` |
| Vignette / Chromatic Aberration / Grain | `CinematicEffects` |
| Depth of Field | `BokehDepthOfFieldEffect` |
| Motion Blur | `MotionBlurEffect` |
| Ambient Occlusion | `GTAOEffect` (after opaque) |
| Screen-space Reflections | `ScreenSpaceReflectionEffect` (after opaque) |
| Auto Exposure | `AutoExposureEffect` |

**Custom effects**: the settings class derives from `PostProcessEffectSettings`, fields are wrapped in `ParameterOverride`s like `FloatParameter` (with built-in enabled/override semantics), and the renderer derives from `PostProcessEffectRenderer<T>`, registered with `[PostProcess(typeof(renderer), "menu/name")]`:

```csharp
[PostProcess(typeof(ExampleRenderer), "Custom/Example")]
public sealed class ExampleEffect : PostProcessEffectSettings
{
    public FloatParameter intensity = new() { value = 0f };
    public override bool IsEnabledAndSupported() => enabled.value && intensity.value > 0f;
}
```

The package route and the built-in framework never overwrite each other: the layer marks its own `ImageEffect`s as not receiving Volume overrides, so the two parameter sets in one scene do not fight — though we still recommend picking just one route per project convention.

## Division of Labor with the Camera

The camera's `Effects` list is the most primitive attachment (add `ImageEffect`s directly to the camera); the Volume framework layers blending and overrides on top; the Post Processing package adds per-camera toggles and independent anti-aliasing. "After-opaque" effects like GTAO/SSR/SSGI can also go through renderer features (see [Standard Render Pipeline](rendering-pipeline.md)).

## Related Pages

- Pipeline stages and quality tiers: [Standard Render Pipeline](rendering-pipeline.md)
- Real-time GI Volume overrides: [Lighting and Global Illumination](lighting-gi.md)
- Writing full-screen effect shaders: [Shaders and Materials](shader-material.md)
