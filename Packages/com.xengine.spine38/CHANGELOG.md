# Changelog

## [0.2.4] - Unreleased

- Fixed installation with the Editor's bundled XGUI 0.2.0 by updating the package dependencies.

## [0.2.3] - 2026-12-21

- Pipeline references follow the engine's Standard Render Pipeline class rename
  (`CommonRenderPipeline` -> `StandardRenderPipeline` in `SkeletonRenderer`, and
  `CommonAdditionalCameraData` -> `StandardAdditionalCameraData` in the test suite); no API
  or behaviour change.

## [0.2.2] - 2026-12-18

- Pipeline references follow the engine's Common Render Pipeline (CRP) class rename
  (`UniversalRenderPipeline` -> `CommonRenderPipeline`) in the runtime docs and the test
  suite; no API or behaviour change.
- Documentation only: the screenshots that accompanied the explicit-material evidence
  (`Documentation~/evidence/explicit-material/` — the reference capture and the two XEngine-side
  captures of the same third-party game scene) are no longer shipped with the package; the
  evidence is a text record.

## [0.2.1] - 2026-12-18

- Fixed first-frame invisible rendering for Spine skeletons using authored `.mat` materials under async asset streaming by synchronously ensuring `Material.ShaderRef` is loaded in `SkeletonRenderer.PreloadExplicitMaterial()`.
- Added `SpineAtlasOptimizerMenu` (`Tools/Spine/Optimize Spine Atlases (Dry Run)` / `Tools/Spine/Optimize Spine Atlases (Apply)`) for one-click Spine 3.8 atlas cropping and repacking.

## [0.2.0] - 2026-12-17

- Complete 11-shader dual GLSL+Slang Spine 3.8 shader suite (`Skeleton`, `SkeletonAdditive`, `SkeletonLit`, `SkeletonStraightAlpha`, `SkeletonMultiply`, `SkeletonScreen`, `SkeletonDiffuse`, `SkeletonTintBlack`, `SkeletonFill`, `SkeletonGhost`, `SkeletonUI`) with compile-time source embedding, ColorSpace-aware PMA/straight alpha math, and Porter-Duff separate alpha blending (eliminating dark halos and alpha-hole corruption).
- Added `BlendModeMaterials`, `CustomSlotMaterials`, `CustomMaterialOverride`, `MaterialPropertyBlock` (`SetPropertyBlock`/`GetPropertyBlock`/`HasPropertyBlock`), `TintBlack` (`UV2`/`UV3`), `AddNormals`, `ZSpacing`, `SortingLayerName`, `SortingGroup` integration, `MaskInteraction`, `FlipX`/`FlipY`, and multi-camera-safe `LateUpdate()` mesh rebuild on `SkeletonRenderer`.
- Added `SkeletonAnimator` / `SkeletonMecanim`, `SkeletonGhost` (pooled fading afterimage trail), `BoundingBoxFollower` (`PolygonCollider2D` sync), `SkeletonUtility` / `SkeletonUtilityBone` / `SkeletonUtilitySubmeshRenderer`, and `SpineUpdateMode` + full lifecycle/TrackEntry events on `SkeletonAnimation`.
- Fixed `BoneFollower` Z-overwrite (`FollowZPosition = false` default) and added `FollowLocalScale`, `FollowSkeletonFlip`, auto-parent binding, and `UpdateWorld` sync.
- Fixed `SkeletonGraphic` `Color^2` double-tinting, switched default UI material to `Spine/SkeletonUI` (respecting `IMaterialModifier`s), called `SetSlotsToSetupPose()` after `SetSkin`, and upgraded `BoneFollowerGraphic`.
- Fixed `SpineRuntimeTextureLoader` in-memory `ResWeak` lookup, `SpineAssetPaths` >4 KB JSON version sniffing and multi-atlas discovery, `Spine38SkeletonImporter` / `Spine38AtlasImporter` import-order races, `Spine38RuntimeTools` dedup, and `SpineInspectorPreview` `RenderTexture` leak.

## [0.1.5] - 2026-09-23

- Preload explicitly assigned skeleton materials once per GUID before the first mesh submission.
- Skip an unresolved explicit material instead of drawing it with the default Spine shader.

## [0.1.4] - 2026-09-20

- Match atlas pages against the configured page filename, preventing later pages from binding the first page texture.
- Cover four distinct page references and an unmatched page with a regression test.
## [0.1.3] - 2026-09-20

- Preserve valid skeletons whose setup pose has no visible attachments, allowing effect animations and later skin selection to reveal their contents.
- Cover reveal/hide animation transitions and skeleton/cache identity with a regression test.

## [0.1.2] - 2026-09-20

- Accept validated Spine 3.8.75 JSON and binary exports (04bc987).
- Cover both readers with 3.8.75 regression tests and update the documented compatibility contract.

## [0.1.1] - 2026-09-16

- Bind atlas page textures 1:1 and keep runtime `Texture2D` instances even when AssetID is empty.
- Pose `SkeletonAnimation` / `SkeletonGraphic` in edit mode so `AnimationName=walk` actually plays.
- Inspector preview on the skeleton asset and on scene components.
- Getting Started scenes pin Spineboy; sample atlas/json/png ship with `.meta`.
- Walk acceptance samples the PMA atlas instead of a solid silhouette.

## [0.1.0] - 2026-09-15

- Official optional Spine 3.8 package. Vendored spine-csharp 3.8 (`8b4844bd4`, 3.8.95+).
- Mutually exclusive with `com.xengine.spine` via package.json `conflicts`.
- Importers for `.atlas` / `*.atlas.txt`, `.skel` / `*.skel.bytes`, and Spine 3.8 JSON.
- `SkeletonRenderer` / `SkeletonAnimation`, PMA shaders, `SkeletonGraphic`, `BoneFollower`.
- Getting Started sample: Spineboy ESS + PMA walk scenes.
- Users of this package must hold their own Spine Editor license.
