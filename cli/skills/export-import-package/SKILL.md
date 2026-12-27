# export-import-package

Export and import self-contained `.xenginepackage` asset archives (Format v2, with transparent
read support for legacy v1 packages) with full dependency closure, 5-layer version compatibility
analysis, 7-state conflict resolution, optional GUID remapping, transactional rollback, and
additive `ProjectSettings` merging.

## When to use

- "Export this prefab/folder (with materials, textures, scripts, and dependencies) as an `.xenginepackage`"
- "Inspect a `.xenginepackage` before importing to check engine version, missing UPM packages, or conflicts"
- "Import a `.xenginepackage` into a custom subfolder or as a GUID-remapped copy without clobbering existing assets"
- "Automate asset pack export/import in CI or headless scripts"

> For npm-registry UPM packages (`com.xengine.*` under `Packages/manifest.json`), use
> [manage-packages](../manage-packages/SKILL.md) instead. `.xenginepackage` is for project-level
> asset bundles under `Assets/` (plus optional shareable `ProjectSettings/*.yaml`), and records any
> referenced `com.xengine.*` dependencies in its manifest rather than duplicating UPM package source.

## Workflow (read before write)

1. **Inspect first** (`package_inspect` or `--inspect-package`): check `compatibility.level`
   (`Compatible` | `Warning` | `Incompatible`), `missingPackages`, `missingImporters`, and
   `planCounts` (`new`, `update`, `moved`, `collision`, `identical`, `blocked`).
2. **Resolve missing UPM dependencies** if `compatibility.missingPackages` is non-empty (install
   via `package_add` / `xengine-cli package-install` before importing).
3. **Dry-run import** (`package_import(..., dryRun: true)` or `--import-package ... --package-dry-run`):
   validates archive SHA-256 checksums, staging, and schema/importer migrations without touching
   `Assets/` or `ProjectSettings/`.
4. **Commit import** with explicit policy (`safe` | `overwrite` | `skip` | `copy`), optional
   `importRoot` prefix, `remapGuids`, and explicit consent (`allowNewerEngine` / `forceIncompatible`)
   only when the user confirms a downgrade or incompatibility warning.

## Live-editor MCP tools (`XEngine.Editor --serve`)

- `package_inspect(packagePath, conflictPolicy="safe", importRoot=null, remapGuids=false)`
  Read-only inspection against the currently open project.
- `package_export(outputPath, assetPaths, includeDependencies=true, includeScripts=true, includeProjectSettings=false, settingsFiles=null, minEngineVersion=null, displayName=null, packageVersion=null, author=null, description=null, packageId=null)`
  Exports `Assets/`-relative paths (comma/semicolon-separated, or `'*'` for all project assets)
  into a Format v2 `.xenginepackage`.
- `package_import(packagePath, conflictPolicy="safe", importRoot=null, remapGuids=false, importSettings=false, settingsOverwrite=false, allowNewerEngine=false, forceIncompatible=false, dryRun=false)`
  Stages, verifies SHA-256, runs Meta + Echo AST migrations, commits atomically (rolling back on
  failure), triggers two-phase script compilation when C# scripts are included, and incrementally
  refreshes affected assets.

## Headless CLI (`XEngine.Editor`)

All three modes print structured JSON to stdout (diagnostics go to stderr) and return standard
exit codes: `0` = success, `2` = compatibility or consent gate blocked, `1` = invalid args / I/O / rollback error.

```powershell
# Inspect archive (pass --project to also compute 7-state conflict plan against a target project)
XEngine.Editor --inspect-package C:\packs\HeroPack.xenginepackage --project D:\Games\TargetProj

# Export selected assets with dependencies + Tags & Layers settings
XEngine.Editor --export-package C:\packs\HeroPack.xenginepackage `
  --project D:\Games\SourceProj `
  --package-assets "Prefabs/Hero.prefab,Scenes/Demo.scene" `
  --package-settings-files "Tags & Layers.yaml" `
  --package-name "Hero Starter Pack" --package-version "1.0.0" --package-min-engine "1.2.0-f1"

# Dry-run import into a subfolder as GUID-remapped copy
XEngine.Editor --import-package C:\packs\HeroPack.xenginepackage `
  --project D:\Games\TargetProj `
  --package-conflict-policy copy `
  --package-import-root "ThirdParty/HeroPack" `
  --package-remap-guids `
  --package-dry-run

# Commit import (add --package-allow-newer-engine or --package-force-incompatible only after review)
XEngine.Editor --import-package C:\packs\HeroPack.xenginepackage `
  --project D:\Games\TargetProj `
  --package-conflict-policy safe `
  --package-import-settings
```

## Compatibility & safety rules

- **Conflict policies**:
  - `safe` (default): imports new assets, updates matching GUIDs in place (even if moved locally,
    avoiding duplicate GUIDs), skips identical files, and skips path collisions with different GUIDs.
  - `overwrite`: overwrites existing assets (including path collisions).
  - `skip`: imports only `New` assets; skips all existing GUIDs and collisions.
  - `copy`: remaps all imported asset & sub-asset GUIDs and rewrites internal Echo/meta references
    while preserving external GUIDs and GameObject `Identifier`s.
- **ProjectSettings safety**: `ProjectVersion.txt`, `Editor.yaml`, `Build.yaml`, `Packages.yaml`,
  and `AssetBundles.yaml` are blacklisted and never exported or applied. `Tags & Layers.yaml`
  defaults to additive merge (preserving existing local tags, user layers 8–31, and sorting layers).
