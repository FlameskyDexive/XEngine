# GPU Animation (VAT)

[GPU Animation](../packages/index.md) is an optional official package (`com.xengine.gpu-animation`) that bakes skinned animation into a **Vertex Animation Texture (VAT)** and then renders hundreds to thousands of identically animated characters with GPU instancing (crowds, monster swarms, bullet-curtain units). Playback is driven entirely by the shader sampling the texture over time, with **zero per-instance per-frame CPU cost** — it complements the skeleton-driven [Animator](animation.md), it does not replace it.

## Baking Principles

In the editor, each animation clip is sampled once offline:

- texture column `x = vertex index` (the column width is the next power of two above the vertex count), row `y = frame index`;
- the clip is sampled headlessly through the engine's Playables API, every vertex is **CPU-skinned**, and `texel(j, i) = (pos.xyz, 1)` is written; with "bake normals" enabled a second texture is written as well (needed for shading crowds);
- when generating the mesh copy, `(j + 0.5) / W` is encoded into the **UV2 channel**; the shader fetches this vertex's texel by UV2, with no dependence on vertex IDs;
- multiple clips pack into one **atlas**: each clip records its start row, frame count, duration, and sampling frame rate (`GpuAnimationClipInfo`);
- an optional half-precision (RGBA16F) atlas halves VRAM usage; an optional "pin root to bind pose" keeps crowds running in place.

The output is a `.gpuanim` asset (`BakedGpuAnimation`, Echo-serialized) plus a mesh with UV2; both enter the asset library and get packaged normally (see [AssetBundle and Packaging Collection](assetbundles.md)).

## Bake Entry Points

- **Editor window**: `Window / Animation / GPU Animation Baker` — select a character with a `SkinnedMeshRenderer`, check the clips, set the bake frame rate (default 30) and the normals toggle, and click Bake; humanoid Avatars are supported (via the muscle-space sampling path);
- **Code API**: `GpuAnimationBaker.Bake(new GpuAnimationBakeRequest { Target = …, Clips = …, Avatar = …, Fps = 30, BakeNormals = true, HalfPrecision = false, PinRootToReferencePose = true, Progress = callback })`, returning a `BakedGpuAnimation` + VAT mesh; usable for pipeline-style batch baking.

There is also a **bone skinning texture** variant (`GpuBoneSkinningBaker` / `BakedGpuBoneSkinning`): it bakes per-frame bone matrices instead of per-vertex positions, the mesh keeps its skeleton structure, and it suits cases that still need bone data for attachment following.

## Rendering: GpuAnimatedCrowd

The scene component `GpuAnimatedCrowd` (`XEngine.GpuAnimation` namespace) holds the baked assets and mesh, submitting the whole crowd in one call through the engine's instancing pipeline:

```csharp
var crowd = go.AddComponent<GpuAnimatedCrowd>();
crowd.BakedAsset = ...;   // .gpuanim asset reference
crowd.CrowdMesh   = ...;  // reference to the baked mesh
crowd.Lit         = true; // lit variant (normal map + directional lambert)
crowd.Instances.Add(GpuAnimatedInstance.Place(
    position: new Float3(0, 0, 0),
    phase: 0.3f,          // phase offset [0,1); breaks up group-wide synchronization
    speed: 1.0f,          // playback speed multiplier
    clip: 0,              // clip index in the atlas
    headingDegrees: 90f));
```

Each `GpuAnimatedInstance` independently owns position / rotation / scale / phase / speed / clip index / RGBA tint. The shader fetches the frame from GPU time: `v = fract((time / clip length + phase) * speed)`; bilinear filtering transitions between adjacent frames and Repeat addressing makes loops seamless — so **changing phase or speed requires no resubmission or re-skinning**; it just changes a sampling coordinate.

- **Unlit / lit** shader variants; the lit variant uses baked normals plus the component's `LightDirection` / `LightColor` / `AmbientColor` (directional lambert);
- **Shadow casting during animation**: the crowd casts shadows in its animated pose (the baked pose is the shadow pose);
- `TimeOverride` can pin the shader time to a fixed value for acceptance tests and frame-by-frame inspection;
- playback is driven by GPU time; the whole crowd is submitted as one instanced draw per frame, and instance data (position/phase/speed/tint) updates only when it changes.

## GPU Animation vs. Animator

| | Animator (skeleton) | GPU Animation (VAT) |
|---|---|---|
| Per-unit cost | per-instance CPU skinning + bone updates | one draw call, GPU time sampling |
| Dynamic blending | layering, blend trees, IK, retargeting | only phase/speed/clip switching |
| Best for | protagonists, elite enemies, characters needing interactive feedback | background crowds, large numbers of repeated units |

The common combination: players and key NPCs on the Animator, thousands of fodder units as a VAT crowd. The package samples include a **Crowd** sample (a procedurally skinned banner, self-baked + ten thousand instances) that works as a starting template (Package Manager → GPU Animation → samples page).

## Platforms and Dependencies

The package declares support for Windows / Linux / macOS / Android / HarmonyOS; the render path relies on the engine's GPU instancing and texture sampling capabilities. For installation and versions see [Package Overview](../packages/index.md); the baker is an editor panel (for the corresponding skeletal-animation workflow, see the editor manual's [Animator Window](../editor/animator-window.md) chapter).
