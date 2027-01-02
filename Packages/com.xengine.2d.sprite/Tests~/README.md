# Sprite Atlas integration checks

Build the solution, put the matching `xengine` CLI on PATH and run `python3 -B -u validate.py` from this directory on a Metal-capable Mac. Follow the repository's scratch-directory policy for the parent process and build. The script creates a disposable project, opens a headless editor, captures a frame to initialize Metal, saves a scene, closes and reopens it, then removes the project on exit.

- `SliceChecks` starts with old texture metadata. Rename, move, duplicate and reslice. Check saved scene, Prefab, clip and Tile references on reload. PSD checks cover legacy keys and moved Photoshop layers.
- `BakeChecks` verifies trim and pivot compensation, extrusion pixels, paired maps, invalid inputs and cleanup for both graphics and CPU-only bakes.
- `AtlasProbe` packs overlapping selections, rejects an ambiguous build and disables the conflicting atlas.
- `AtlasExportChecks` collects the saved scene and compares loose files, XEnginePak and a shared AssetBundle with the same builds using explicit, byte-identical source overrides. The overrides disable sharing for the baseline. It compares asset files or containers before writing external settings and the player manifest. It also checks unused and preview pages, identical images with distinct pivots, trimmed and partial inputs, independent bundles, source residency and byte-for-byte GPU readback against imported RGBA data.
- `AtlasBatchProbe` adds a folder of 16 distinct images, compares Metal render targets for 1,000 ordered sprites including flips, checks Tilemap and AnimatedTile UVs and reimports a source.
- `BatchChecks` checks mask, layer, sorting group, secondary binding, multi-scene and nested collection behavior. Both timed runs use the same objects and GUID-backed source sprites. After 128 warm-up iterations each, they change frames, collect, sort and build renderables 10,000 times. The allocation assertion covers the calling thread during these loops. The camera and GPU readback run separately. Stable sliced and tiled draw proxies have their own allocation checks.

The printed CPU times cover sprite collection only. The camera reports encoded instanced sprite draw commands, independent of other passes. Driver cost, total frame allocations, import costs and startup memory are outside these measurements.

## 2D Feature release checks

Run `python3 -B Tools/validate_2d_packages.py` from the repository root to check exact dependency versions, metadata and GUIDs. Use `--fix-missing` to create companions for new scripts and assembly definitions. Move existing companions with their assets to preserve references.

Before publishing, pass `--tarballs DIR` with the staged npm archives. Include all release dependencies and omit `Tests~` and build outputs. This checks the npm names and dependency pins, and compares every shipped file, including the Beacon Keep sample, to the working tree. The separately published Camera Rig and NodePlay packages keep their existing versions.

## Battle effects

On a Metal-capable Mac with .NET 11 and the engine dependencies, run from the repository root.

```sh
python3 -B Packages/com.xengine.2d.sprite/Tests~/validate-effects-mac.py all
```

The script creates and cleans an isolated copy under `/Volumes/MacData/tmp`. Use `solution`, `probe` or `bench` to select one part. The probe requires a Metal device. It includes cached auxiliary sheet packing, export selection and fallback, scene serialization, Physics2D sweeps, socket motion, step preview, ribbon geometry, signed light response and actual color readbacks. The battle sample runs for ten swings. The Release BenchmarkDotNet cases compare simulation steps at fixed populations with and without circle sweeps. They exclude rendering and asset loading.
