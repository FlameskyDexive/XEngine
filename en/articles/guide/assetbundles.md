# AssetBundle and Packaging Collection

XEngine runtime asset delivery offers four packaging modes (`AssetPackagingMode`); AssetBundle is the one aimed at hot updates and large-scale projects:

| Mode | Form | Best for |
|---|---|---|
| LooseFiles | per-GUID `.asset` files under `Assets/` | easiest debugging |
| XEnginePak | a ZipArchive-style `.xenginepak`, streamable, auto-split into volumes | desktop releases |
| **AssetBundle** | a set of `*.bundle` per package + a package manifest | hot updates, split-package downloads |
| Embedded | embedded in the player assembly | Web/WASM builds |

This article covers the third one. In-editor development does not need it — the editor reads the project asset library directly; the collect rules below only take effect when entering Play or building.

## Collect Rules: Package → Group → Collector

The collect configuration lives in `ProjectSettings/AssetBundles.yaml` (Echo text, also editable in the Bundle Collector window). The hierarchy:

- **Package**: the unit loaded at runtime (`AssetPackage`). The default package is named `default`; it can enable addressable addressing, address lower-casing, and a package-level extension blacklist (e.g. `png,meta` never enters the package).
- **Group**: a set of collectors sharing pack rules and tags; it can be disabled as a whole.
- **Collector**: a single collect rule that specifies:
  - `CollectPath` — a directory under `Assets/` or a single file;
  - `AssetTypeFilter` — a type filter (empty = collect all);
  - `PackRule` — packing granularity: one bundle per directory / one bundle per top-level asset / one bundle per subdirectory / merge everything;
  - `AddressRule` — where addressable addresses come from: relative path (no extension) / file name / GUID / disabled (GUID-only loading) / project-relative path;
  - `FilterRule` — collect primary assets, primary + sub-assets, or sub-assets only;
  - `Tags` — tags applied to collected assets (can drive download grouping).

## Build Pipeline

The Bundle Collector / build task chain runs four steps:

1. **Collect** — enumerate assets by the collect rules, producing an asset → bundle mapping and a dependency graph;
2. **ComputeDependency** — walk the reference closure (material → texture/shader, prefab → mesh/material) to complete the list of dependency bundles;
3. **WriteBundles** — write out the bundle containers;
4. **WriteManifest** — write out the package manifest (two-level asset/Bundle tables, dependencies, addresses, hashes, and CRC).

### Bundle Container Format

Each `.bundle` is a self-describing XEBN container: an 84-byte header (magic, version, platform, compression mode, three offsets for index/data/manifest, content hash, header CRC32) + a varint index table + a data region + a trailing manifest (primary assets, directly dependent bundle names, content CRC). The data region defaults to **LZ4 chunked compression**; it can also be stored uncompressed to skip decompression cost. The payload is per-asset Echo binary blobs, byte-identical to the editor import cache — the same asset follows the same deserialization path in the editor and at runtime. The container supports an optional manifest/payload decrypter interface.

## Runtime API

The runtime entry point is `XAssets` (in the `XEngine.Runtime.AssetBundles` namespace): it creates named packages, drives the async scheduler per frame (`XAssets.Tick`), and executes load operations within a per-frame time slice (default 2 ms).

```csharp
using XEngine.Async;
using XEngine.Runtime.AssetBundles;

XAssets.Initialize();
var package = XAssets.CreatePackage("default");

// 1) Request the version, 2) load the manifest, then load by address/GUID.
//    Async operations implement GetAwaiter and can be awaited directly
//    (or waited on synchronously with WaitForCompletion).
string? version = await package.RequestPackageVersionAsync();
PackageManifest? manifest = await package.LoadPackageManifestAsync(version);
package.SetActiveManifest(manifest);

var handle = package.LoadAssetAsync<PrefabAsset>("Assets/Prefabs/Enemy.prefab");
while (!handle.IsDone)                          // or poll IsDone/Progress, or WaitForAsyncComplete()
    await XTask.NextFrame();
GameObject? go = handle.GetAssetObject<PrefabAsset>()?.Instantiate();
scene.Add(go);

handle.Release();                              // release the reference when done
package.UnloadUnusedAssets();                  // unloads assets and bundles whose refcount hit zero
XAssets.UnloadAllUnusedAssets();               // global fallback (e.g. low-memory warnings)
```

Three play modes (`AssetPlayMode`):

- **EditorSimulate** — editor simulation: no bundles are built or read; the storage layer connects directly to the project asset library. Play validates addresses and dependencies against real collect results, and is forced to use those real collect results (no fallback to uncollected assets);
- **Offline** — all bundles ship inside the app (built-in storage), no downloads;
- **Host** — built-in bundles serve as the baseline + a sandbox directory holds delivered updates; manifests come from a remote version endpoint, and missing bundles are downloaded by `CreateResourceDownloader` (tunable concurrency, replaceable HTTP backend).

Loading surface: `LoadAssetAsync<T>(location | guid)` / `LoadAssetSync<T>` return reference-counted `AssetHandle`s; the address is determined by the collector's AddressRule, and assets without an address load by GUID.

## Storage and Streaming

The storage layer consists of pluggable `IAssetStreamProvider`s: local directories, read-only directories, Zip archives, HTTP remotes, and an **asset virtual file system** (mounting multiple providers under a unified path such as `Assets/Bundles/...`). Downloads land through a content-addressed cache: named after the expected SHA-256, atomically placed after verification, and reused automatically on repeated downloads.

## Editor Tools

- **Bundle Collector window**: edits packages/groups/collectors and rule aliases in `AssetBundles.yaml`;
- **AssetBundle Build**: runs collect → dependencies → write bundles → manifest in one click;
- **Simulated play**: enters Play with real bundle results (EditorSimulate) to validate addresses and dependencies before release;
- **CLI**: collect and build tasks can be driven via `xengine-cli` and build configurations; see [xengine-cli and MCP](../getting-started/cli-and-mcp.md) and [Build and Release Process](../platforms/build-publish.md).

## Next Steps

- How assets enter the project (GUIDs, importers): [Asset Importing and Importers](assets-importing.md);
- Prefab instantiation and overrides: [Prefabs and Serialization](prefab.md).
