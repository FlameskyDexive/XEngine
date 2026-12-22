# Changelog

## [0.1.2] - 2026-12-21

- The pipeline-facing references in `Runtime/PostProcessLayer.cs`, `Editor/PostProcessMenu.cs` and
  `Documentation~/index.md` follow the engine's Standard Render Pipeline class rename
  (Common* -> Standard*); the package reads/writes the renamed pipeline and camera-data types.
  Old serialized data keeps loading through the engine's `$type` aliases.
- `PostProcessRuntime.Version` marker aligned with this release.

## [0.1.1] - 2026-12-18

- Package description rewritten in XEngine's own words (was "Unity Post-processing Stack v2 style
  layer, volume, and profile").
- The pipeline-facing references in `Runtime/PostProcessLayer.cs`, `Editor/PostProcessMenu.cs` and
  `Documentation~/index.md` follow the engine Common Render Pipeline (CRP) class rename that landed
  with IP-B1 (Universal* -> Common*); the package now reads/writes the renamed asset and settings
  types. Old serialized data keeps loading through the engine's `$type` aliases.
- `PostProcessRuntime.Version` marker aligned with this release.

## [0.1.0] - 2026-08-16

- Official optional package: listed in Package Manager, copied to `Library/PackageCache` on Install (`installByDefault: false`).
- Runtime / Editor asmdefs, Documentation~, Samples~/QuickStart, CHANGELOG, LICENSE.
- Unity Post-processing Stack v2 style API: `PostProcessLayer`, `PostProcessVolume`, `PostProcessProfile` (`.postprofile`), `ParameterOverride`, `[PostProcess]`.
- Built-in effects drive existing engine ImageEffects: Bloom, Color Grading / tonemap, Vignette, Chromatic Aberration, Grain, Depth of Field, Motion Blur, Ambient Occlusion (GTAO), Screen-Space Reflections, Auto Exposure, plus per-layer FXAA / SMAA / TAA.
- Layer implements `ICameraImageEffectSource` so `DefaultRenderPipeline` gathers effects without a core compile-time dependency on this package.
