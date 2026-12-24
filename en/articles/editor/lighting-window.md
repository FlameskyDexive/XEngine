# Lighting window

The Lighting window centrally manages the scene's environment settings and light baking. Menu entry: `Window/Rendering/Lighting`. The window's left side (a dropdown at the top on narrow windows) has five categories: **Skybox, Fog, Ambient, GI, Lightmapping**; the right side of the tool strip has Undo / Redo buttons for lighting settings, and all changes take effect immediately and enter the scene's Undo history.

## Skybox

Mode decides where the background comes from:

| Mode | Parameters |
|---|---|
| Solid Color | A single Color |
| Gradient | Top/bottom colors and the transition Exponent (0.1–5) |
| Material | A custom skybox material (AssetRef slot) |
| Procedural | Procedural sky; the sun direction is taken automatically from the scene's Directional Light |

## Fog

With Mode off there is no fog; when on, each mode provides Color plus:

- **Linear**: Start Distance / End Distance;
- exponential modes: Density (0–0.1).

Local fog volumes (box/sphere/cone, etc.) can also be created in the scene via the `GameObject/Effects/Fog/*` menu; the window here controls the scene-level global fog.

## Ambient light

- **Mode**: Uniform (a single color) or Trilight (sky color + ground color);
- **Strength** (0–5) controls the overall intensity.

Ambient light and the skybox together form the image-based ambient lighting input; for concept details see [Lighting and global illumination](../guide/lighting-gi.md).

## GI (real-time global illumination)

Real-time GI based on probe volumes; the parameters come in three groups:

- **Basics**: Enable; Strength (0–4), Radius (0.25–16), Resolution (levels 0–2), Probe Spacing (0.5–8), Probes Per Frame (1–32, the number of probe points updated per frame).
- **Denoising**: Temporal (temporal toggle and Response 0–0.98), Blur Radius (0–4).
- **Debug views**: Off / Irradiance / Albedo / Validity / Probes, visualizing GI intermediate results directly in the viewport.

## Lightmapping (light baking)

Baking parameters come in four groups:

| Group | Parameters |
|---|---|
| Resolution | Atlas Size (256–4096), Texels / Unit (1–100), Padding/Dilate (0–16 px) |
| Quality | Bounces (0–8), Indirect sample count (1–1024), Probe sample count (16–2048), Backface Cull, Denoise + Denoise Radius (1–8) |
| Environment | Bake Sky / Ambient as GI — bakes the sky and ambient light in as well |
| Advanced | Russian Roulette (0–1, path-termination acceleration), Ignore Albedo (for debugging) |

At the bottom is the **bake card**: it shows a summary of the current parameters (such as "4096px atlas · 2 bounces · 25 texels/unit"); clicking **Generate Lighting** starts the bake — the card switches to a progress bar and status text, with **Cancel** available at any time; when bake data already exists, **Clear** wipes it. Only one scene may bake at a time.

For bake outputs and how Lightmaps are applied, and the trade-off between probe GI and baked GI, see [Lighting and global illumination](../guide/lighting-gi.md).

## Related pages

- Light component (Directional/Point/Spot) parameters: [Lighting and global illumination](../guide/lighting-gi.md)
- Creating lights in the scene: [Hierarchy window](hierarchy.md)
- Post-processing and Volumes (Global Volume configuration): [Post-processing and Volumes](../guide/postprocessing.md)
