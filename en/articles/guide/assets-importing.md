# Asset Importing and Importers

Drop external files (models, textures, audio, fonts, …) into `Assets/` and the editor automatically assigns an importer, producing a same-named `.meta` (import settings + GUID) and imported artifacts under `Library/cache/`. Importing is incremental: unchanged files reuse their cache directly; changing the source file or the `.meta` settings triggers an automatic re-import. The whole process is driven by the background asset watcher, and you can also Reimport manually from the Project window.

## Supported Asset Types

| Category | Extensions | Artifacts |
|---|---|---|
| Models | `.gltf` `.glb` `.fbx` `.obj` | prefabs, meshes, animation clips, Avatars |
| Textures | `.png` `.jpg` `.jpeg` `.bmp` `.tga` `.dds` `.psd` `.hdr` `.exr` | Texture2D / Cubemap / Sprite |
| Sprite documents | `.aseprite` `.ase` `.psd` | multi-layer sprites, sprite sheets |
| Audio | `.wav` `.mp3` `.ogg` `.flac` | AudioClip |
| Video | `.mp4` `.mov` `.m4v` `.webm` `.mkv` | VideoClip |
| Fonts | `.ttf` `.otf` | FontAsset |
| Shaders | `.shader` (dual-DSL text) | compiled shaders |
| Engine text assets | `.scene` `.prefab` `.mat` `.asset` `.anim` `.controller` `.shadergraph` `.vfx` `.timeline` `.volumeprofile` `.pipeline` `.renderer` `.navmesh` etc. | loaded directly (Echo text, no conversion needed) |
| Native plugins | `.dll` `.so` `.dylib` | platform-native libraries |
| Package-specific | `.gpuanim` (GPU Animation), `.spinedata`, etc. | handled by the corresponding package's importer |

Packages can ship their own importers (e.g. the GPU Animation package registers `.gpuanim`); they take effect as soon as the package is installed.

## .meta and Import Settings

Each asset's `.meta` records the GUID and importer settings. Settings are edited in the import panel at the bottom of the Inspector (see [Inspector](../editor/inspector.md)); essentially it writes back `.meta` text. Common settings:

- **Textures**: max size (default 2048), alpha source, sRGB/linear, mipmaps, texture type (default/sprite/normal), cubemap layout and convolution (linear HDR in `.hdr` / `.exr` keeps the raw pixels without overly heavy conversion);
- **Models**: scale, axis, mesh optimization strategy (vertex welding, normal/tangent computation strategy, MikkTSpace tangents), animation clip trimming, skeleton binding (Humanoid/Generic Avatar), whether to generate colliders, material remapping;
- **Audio**: compression format, sample rate, whether to preload.

Model import (`.gltf` / `.glb` / `.fbx` / `.obj`) produces a read-only prefab plus sub-assets such as meshes and animation clips; the generated object hierarchy, skinning, Blend Shapes, and light/camera nodes follow the source file. Material remapping can point imported materials at `.mat` assets already in the project.

## GUIDs and References

All cross-asset references (a material referencing a texture, a scene referencing a prefab, a material referencing a shader) store GUIDs, not paths:

- **Moving/renaming** must go through the editor or `xengine-cli asset-move` — it rewrites all references in sync;
- before **deleting**, the editor lists the assets that reference it;
- sub-assets (meshes/animations inside a model) are addressed by "primary asset GUID + sub-asset name" and can also be dragged around as independent assets.

## Import Cache and Common Pitfalls

Imported artifacts live in `Library/cache/{guid}.asset` — note that it is also called `.asset`, but unlike source `.asset` files (Echo text) it is an **Echo binary** cache:

- do not commit it or hand-edit it; deleting the whole `Library/` folder is safe (everything is re-imported);
- a read error of *Invalid value found while reading* almost always means a cache file was read by mistake — switch to the source path under `Assets/`;
- AI tools' `asset_search` / `asset_inspect` exclude `Library/` by default, so they never trip over the cache.

## Offline Toolchain

`xengine-cli` can inspect and edit without launching the editor:

```bash
xengine-cli asset-search --project <project path> --query <keyword>   # search assets by name (Library/ excluded automatically)
xengine-cli asset-inspect --project <project path> --asset <path>    # read .meta / GUID / importer
xengine-cli asset-data-patch --project <project path> --asset <path> --patches '...'  # edit asset fields
```

Companion skills (inspect-assets, edit-pipeline, edit-shader-graph, etc.) describe the field semantics of each asset type; see [xengine-cli and MCP](../getting-started/cli-and-mcp.md).

## Next Steps

- How these assets are loaded at runtime by GUID / address: [AssetBundle and Packaging Collection](assetbundles.md);
- Material and shader assets: [Shaders and Materials](shader-material.md);
- Animation clips and state machines: [Animation System](animation.md).
