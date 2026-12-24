# Project structure

An XEngine game project is a self-describing directory. Understanding its layout, asset formats,
and cache rules is the foundation for safe manual editing, diff-friendly merging, and AI agent
collaboration.

## Top-level layout

```
MyGame/
├── .xengine/
│   └── game.json          # Project identity and metadata
├── Assets/                # All source assets and scripts
├── ProjectSettings/       # Project-level settings (pipeline, physics, Audio, AssetBundles.yaml, etc.)
├── Packages/              # npm-style package manifest and installed packages
├── Library/               # Editor-generated cache (safe to delete and rebuild; never commit or hand-edit)
└── Logs/
```

## Text-first source assets

Every **source asset** under `Assets/` uses the Echo text format — human-readable, visible in
`git diff`, and directly editable:

`.scene` (scenes), `.prefab` (prefabs), `.mat` (materials), `.asset` (ScriptableObject-style
assets), `.controller` (Animator state machines), `.anim` (animation clips), `.shadergraph`,
`.vfx`, `.timeline`, `.volumeprofile`, `.pipeline` / `.renderer` (render pipeline assets),
`.navmesh`, plus each asset's `.meta`.

This means merge conflicts are readable and can be resolved by hand; code reviews can see asset
changes; and AI agents can patch assets precisely.

## .meta files and GUIDs

Each asset has a sibling `.meta` file recording its importer settings and the asset's **GUID**.
Cross-asset references (a material referencing a texture, a scene referencing a prefab) go
through GUIDs, not paths.

- **Move/rename assets** with the editor or `xengine-cli asset-move` (which redirects GUIDs);
  renaming files directly breaks references.
- Commit `.meta` files together with their source assets.

## Library: the binary import cache

The editor caches imported artifacts (model conversion, texture compression, shader compilation,
etc.) in `Library/cache/{guid}.asset`. Note that these cache files also end in `.asset`, but they
are in **Echo binary format**, not source assets:

- Do not hand-edit or commit them (`.gitignore` excludes `Library/` by default);
- Deleting the whole `Library/` is safe — the editor re-imports everything;
- If an "`.asset`" file fails to read with *Invalid value found while reading*, it is almost
  certainly a binary cache under `Library/cache/`, not a source asset — switch to the source file
  path under `Assets/` instead.

## ProjectSettings and the package manifest

- `ProjectSettings/` stores project-level configuration: render pipeline asset references,
  physics parameters, audio settings, and `AssetBundles.yaml` (AssetBundle collection rules, see
  [AssetBundle and build collection](../guide/assetbundles.md)).
- `Packages/manifest.json` declares the `com.xengine.*` packages the project depends on;
  installing and updating happens through the Package Manager or `xengine-cli package-install`
  (see [Package overview](../packages/index.md)).
