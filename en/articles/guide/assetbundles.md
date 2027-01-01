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
  - `AddressRule` — when addressing is enabled, choose a collector-relative path, file name, GUID or project-relative path. Paths and file names omit the extension. `NoAddress` uses the GUID string.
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

In an AssetBundle player that ships the `live` package, startup registers the package and sets its manifest. The game loop calls `XAssets.Tick()` every frame. Once the package is ready, read the text by address. The `using` declaration releases the handle after the text is retrieved.

```csharp
using System.IO;
using XEngine.Async;
using XEngine.Runtime.AssetBundles;
using XEngine.Runtime.Resources;

static async XTask<string> ReadWelcomeAsync(AssetPackage package)
{
    const string key = "ui/welcome";
    if (!package.IsLocationValid(key))
        throw new InvalidDataException($"{package.Name} / {package.ActiveManifest?.PackageVersion} / {key}");

    using var handle = package.LoadAssetAsync<TextAsset>(key);
    while (!handle.IsDone) await XTask.NextFrame();
    if (!handle.IsValid || handle.GetAssetObject<TextAsset>() is not { } asset)
        throw new InvalidDataException(handle.Error ?? key);
    return asset.Text;
}

string welcome = await ReadWelcomeAsync(XAssets.GetPackage("live"));
```

Both `LoadAssetAsync<T>` and `LoadAssetSync<T>` accept an address or a `Guid`. Keep the handle while using objects such as textures. Call `package.UnloadUnusedAssets()` after all consumers release their handles.

- **EditorSimulate** uses real built or cached bundles in Play to check collection and dependencies.
- **Offline** uses content shipped with the player.
- **Host** combines built-in bundles with a writable sandbox. `SandboxStorage` reads local version and manifest files. Use `AddressablePackage` to fetch a remote catalog, prepare changes and commit when ready.

[Addressable loading and content updates](addressable-loading.md) covers setting up `ui/welcome`, initializing a standalone package, publishing a catalog and keeping a usable version after an update fails.

## Storage and Streaming

Players can use `IAssetStreamProvider` to read from directories, Zip archives, HTTP or a virtual file system. `ContentAddressedAssetCache` supports SHA-256 caching. The Host `ResourceDownloader` uses a separate `SandboxBundleStore` that checks whole-file CRC32 and `BundleHash` by default and stores files by `BundleGuid`.

## Editor Tools

- **Bundle Collector window**: edits packages/groups/collectors and rule aliases in `AssetBundles.yaml`;
- **AssetBundle Build**: runs collect → dependencies → write bundles → manifest in one click;
- **Simulated play**: enters Play with real bundle results (EditorSimulate) to validate addresses and dependencies before release;
- **CLI**: collect and build tasks can be driven via `xengine-cli` and build configurations; see [xengine-cli and MCP](../getting-started/cli-and-mcp.md) and [Build and Release Process](../platforms/build-publish.md).

## Next Steps

- How assets enter the project (GUIDs, importers): [Asset Importing and Importers](assets-importing.md);
- Prefab instantiation and overrides: [Prefabs and Serialization](prefab.md).
