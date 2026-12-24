# Owned editor images — provenance ledger

Every image XEngine owns under `XEngine.Editor/Resources/Icons/` is recorded in this file.
`Tools/LicenseHygiene/check_third_party_ip.py` requires each tracked image below
`XEngine.Editor/Resources/Icons/` to appear here (a path or directory prefix per entry).
The tree holds no extracted third-party chrome any more: the last of it left with node IP-A3.5,
and an image named after another engine's mark fails the gate.

## XEngine-owned (original geometry, author: XEngine)

- `XEngine.Editor/Resources/Icons/svg/` — all role-tagged SVG icon sources. Each icon is authored
  once on a 16×16 grid as shapes tagged with a paint role (`data-role`); `EditorVectorIcon` paints
  the roles through the theme map (style B — flat duotone). Every shape is original geometry drawn
  for XEngine; similar subject and hue family to what users know, nothing traced, redrawn or
  derived from another product's artwork. The authoring records and rendered contact sheets live
  under `docs/superpowers/evidence/ip-hygiene/2026-12-18/`.

Added per node:

- **IP-A3.0** (style samples): `docs/.../ip-a3-0-icons/svg/*.svg` (evidence, not a runtime resource).
- **IP-A3.2** (Scene/Game toolbar glyphs): `svg/Chrome/*.svg` — 36 monochrome sources
  (`data-hue="ink"`, tinted with the caller ink / theme accent for active states) drawn through
  `EditorVectorIcon` by SceneViewIcons, SceneTransformToolIcons, SceneToolbarControlIcons,
  SceneDrawModeIcons, GameViewToolbarIcons and GameViewShortcutIcons. Replaces the extracted
  `Resources/Icons/SceneView/*`, `Unity7.Scene.*` and `Unity7.Game.*` bitmaps (deleted).
  Includes original `svg/Chrome/RectTool.svg` for the Scene Rect Tool button.
- **IP-A3.1** (asset type icons): `svg/Types/*.svg` — 40 sources routed through
  `AssetTypeStyles` (Material, Mesh, Texture2D, SceneAsset, PrefabNormal, PrefabModel,
  AnimationClip, AnimatorController, AnimatorOverrideController, BlendTree, Avatar, AvatarMask,
  Animation, Shader, CGProgram, ComputeShader, Cubemap, Sprite, SpriteAtlas, PhysicMaterial,
  PhysicsMaterial2D, AudioClip, AudioMixer, Font, ScriptableObject, TextAsset, MetaFile,
  DefaultAsset, EditorSettings, NavMesh, TerrainData, Terrain, MovieTexture, ParticleSystem,
  GameObject, Folder, FolderOpen, FolderEmpty, FolderFavorite, Package).
- **IP-A3.5** (sweep): `svg/Types/StateMachine.svg` — the state-machine glyph of the Animator's
  state header. The remaining `Types/*.png` (types XEngine never routed to a vector source) and
  the PNG icon loader are deleted; the Animation query builder's type glyphs and the Animator
  state header take their icons from the vector catalogs.

Drawn in code, no image files (listed for provenance):

- **IP-A3.3** — `XEngine.Editor/GUI/AnimationIcons.cs`, `AnimatorGraphNodeFace.cs`,
  `AnimatorGraphEdgeFace.cs`, `AnimationSurfaceIcon`: Animation/Animator window glyphs, node
  and edge skins, range bars.
- **IP-A3.4** — `XEngine.Editor/GUI/EditorChromeIcon.cs`, `EditorConsoleIcons`, `EditorFoldoutIcons`,
  `EditorCheckboxIcons`, `EditorRadioIcons`, `EditorPopupIcons`, `EditorPresetPickerIcons`,
  `EditorLayerIcons`, `HierarchySearchJumpIcons`, `EditorPreviewIcons`, `EditorNotificationPanel`:
  Console, dock, foldout, checkbox, radio, popup, preset picker, layer, preview and notification
  chrome.
- **IP-A3.5a** — `XEngine.Editor/Theming/EditorProjectIcons.cs`, `EditorSubAssetBandIcon.cs`,
  `EditorAssetLabelChipIcon.cs`: Project panel toolbar, tree markers, sub-asset band and the
  material-label chip.
- **IP-A3.5b** — `XEngine.Editor/GUI/HierarchyGlyphIcons.cs`: Hierarchy rows and Inspector
  component headers.
- **IP-R4** (visual polish & runtime gizmos, 2026-12-19):
  - Same-name SVG redraws: `Types/{Animation,AnimatorController,FolderEmpty,PhysicMaterial,PhysicMaterial2D,PrefabModel}.svg`
    and `Chrome/{HandleLocal,Scale,ScaleTool,TransformTool,MoveTool,DrawUnlit,Grid,DrawDebug}.svg`.
  - Code-drawn glyph polish: `EditorConsoleIcons.cs` (Info/Warning/Error), `HierarchySearchJumpIcons.cs`,
    `EditorPreviewIcons.cs` (lamp rays), `HierarchyGlyphIcons.cs` (MissingComponent, AudioSource,
    PrefabModel), `EditorProjectIcons.cs` (Eye iris), and `EditorIcons.cs` (`XEngineLogo` geometric X).
  - Runtime default Scene gizmos (128×128 RGBA PNG, 4× supersampled original vector art):
    `XEngine.Runtime/Assets/Defaults/icon_camera.png`,
    `XEngine.Runtime/Assets/Defaults/icon_light.png`,
    `XEngine.Runtime/Assets/Defaults/icon_audiosource.png`,
    `XEngine.Runtime/Assets/Defaults/icon_particlesystem.png`,
    `XEngine.Runtime/Assets/Defaults/icon_decal.png`.

## PNG pilot candidates — IP-A4

- `png/icon-manifest.json` — shipping manifest for the pilot raster catalog. It records logical keys,
  semantic intent, size variants and the provider/model verification field.
- `XEngine.Editor/Resources/Icons/png/Chrome/` — XEngine-owned flat geometric PNG candidates for DrawDebug, DrawUnlit, Grid,
  HandleLocal, MoveTool and ScaleTool, including the 16/20/24/32px derivatives.
- `XEngine.Editor/Resources/Icons/png/Types/` — XEngine-owned flat geometric PNG candidates for Animation, AnimatorController,
  FolderEmpty, PhysicMaterial, PhysicMaterial2D and PrefabModel, including the 16/20/24/32px derivatives.

The PNG candidates were generated from the XEngine reference proxy atlas and then cleaned by
`Tools/IconPipeline/clean_generated_atlas.py`. The proxy atlas contains only original XEngine
geometric abstractions. No pixels, screenshots or files from another editor installation are
included. The model request is recorded, while the actual provider/model remains unverified until
the generation backend reports it explicitly.
