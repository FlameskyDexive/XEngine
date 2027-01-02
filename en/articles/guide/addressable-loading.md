# Addressable loading and content updates

[Design proposal #70](https://github.com/FlameskyDexive/XEngine/issues/70) builds on [AssetBundles](assetbundles.md).
A game reads its welcome message at `ui/welcome` in the `live` package. The app ships v1. Only the message changes in v2.
**Validate v2 in a separate package before routing new requests to it.** If the download fails, the displayed message and new loads still use v1.

`AddressablePackage` manages catalogs, delta downloads, activation and offline recovery. Run `Tools/validate_addressable_updates.cs` to exercise the runtime with a local simulation of a CDN.

## 1. Give an asset an address

Open **Window → AssetBundles → Bundle Collector** and save these settings to `ProjectSettings/AssetBundles.yaml`.
Create `Assets/Live/UI/Welcome.bytes` containing `v1` and `Assets/Live/Common/Welcome.bytes` containing `unchanged`.

| Level | Settings | Result |
|---|---|---|
| Package | `live`, Enable Addressable and Location To Lower on | This example deliberately discards the original case |
| Group | Enable `Boot`, set Asset Tags to `startup` | Both assets match `startup` |
| Collector | `Assets/Live`, `MainAssets`, `ByPath`, `PackSeparately`, tag `copy` | Strip the collector root and extension to get `ui/welcome` and `common/welcome`, each in its own bundle |

The **content catalog** is a `PackageManifest` for one package version. Each `ManifestAsset` records the address, source path, asset GUID, combined distinct tags and a `BundleId` indexing `BundleList`. Call `GetAllAssetDependencies(entry)` for the full set of required bundles. Indices are local to the catalog.

- **Address.** Lookups within a package use `OrdinalIgnoreCase` even with lowercasing off. Switching to `ByFileName` gives two GUIDs the same key. Collection preview lists both paths in `AddressErrors` and the build fails. Restore `ByPath` or rename an asset. The runtime index logs duplicate addresses and keeps the first entry. Reject ambiguous external catalogs before publication and activation.
- **Asset GUID.** Keeping the `.meta` file across a move preserves identity, although the derived key can change. With addressability on, `NoAddress` and `ByGuid` produce GUID strings. With it off, string lookup uses `AssetPath`. Use the `Guid` overload for exact identity.
- **Missing address.** `IsLocationValid` returns `false` and `GetAssetInfo` returns `null`. Loading an unknown key directly throws `KeyNotFoundException` before returning a handle. Log the package, version and key. Confirm a migration via `TryGetAssetByGuid` if the original GUID is known, use a placeholder for optional content and reject updates missing required assets.
- **Tags.** To prefetch a tag, expand each matching asset's dependencies and deduplicate by `BundleGuid`. The default downloader considers the entire catalog.

## 2. Build and publish

In an open editor project, `config` is the `AssetBundleCollectorPackage` above. Build with `v1` first and ship the entire `v1/live/` directory. Preserve the GUID, change the UI text to `v2`, reimport and build into a new directory.

```csharp
// XEngine.Editor.AssetBundles.Builder
AssetBundleBuilder.Build(config, new()
{
    OutputRoot = Path.Combine(releases, "v2"),
    Version = "v2",
    Platform = AssetBundlePlatform.Any
});
```

Use a separate CDN root per target and channel. This text-only example targets `Any`.

```text
live.version                   → v2
v1/live/live_v1.bytes
v1/live/…                      (v1 bundles)
v2/live/live_v2.bytes
v2/live/live_v2.hash
v2/live/<BundleInfo.FileName>
```

1. Upload every v2 bundle using its manifest `FileName`. Keep version directories immutable because names can repeat across releases.
2. Upload `live_v2.bytes` and `.hash` and check availability. The latter is a `BundleHash` of the concatenated `FileHash` values in manifest order. It omits addresses and tags and cannot authenticate the manifest.
3. Publish the build's `live.version` at the channel root last. Read this pointer once per check, then pin requests to that version directory. Keep previous directories available for clients finishing earlier downloads.

## 3. Startup and offline loading

Point `builtinRoot` at the shipped `v1/live/` directory and `cacheRoot` at writable storage. Keep one controller per package for the lifetime of the game. It holds exclusive access to `cacheRoot/live/`. Finish all updates and release handles before shutdown. The game loop drives `XAssets.Tick()` and XTask. Run both snippets in the same async method with a cancellation token `ct`.

The read-only dictionary `trusted` maps versions to hex SHA-256 digests of the raw manifest bytes. This example ships trusted digests with the application. For dynamic releases, persist authenticated version information for offline use. The verifier runs on a worker thread and should return `false` for unknown or invalid catalogs. The shipped manifest comes from a trusted local directory.

```csharp
using System;
using System.IO;
using System.Security.Cryptography;
using XEngine.Async;
using XEngine.Runtime.AssetBundles;
using XEngine.Runtime.Resources;

XAssets.Initialize();
using var content = new AddressablePackage("live", builtinRoot, cacheRoot,
    AssetBundlePlatform.Any, (version, bytes) =>
        trusted.TryGetValue(version, out var hash) &&
        Convert.ToHexString(SHA256.HashData(bytes.Span)).Equals(hash, StringComparison.OrdinalIgnoreCase))
{
    ProbeAddress = "ui/welcome",
    UpdateTimeout = TimeSpan.FromMinutes(2)
};
await content.RestoreLastGoodAsync(ct);
await XTask.SwitchToMainThread();

var startup = content.Active.GetAssetInfos("startup");
using (var handle = content.Active.LoadAssetAsync<TextAsset>("ui/welcome"))
{
    while (!handle.IsDone) await XTask.NextFrame();
    if (!handle.IsValid || handle.GetAssetObject<TextAsset>() is not { } text)
        throw new InvalidDataException(handle.Error ?? "Missing ui/welcome");
    Console.WriteLine(text.Text);
}
```

On first launch the controller opens the shipped version. On subsequent launches `RestoreLastGoodAsync` tries the committed release, its predecessor and the shipped baseline in order. It stops at the first valid release and attempts to repair the pointer after a fallback. It ignores unpublished directories and reports an error if every release fails validation.

## 4. Check for updates and prepare a release

```csharp
var channel = new DefaultRemoteService("https://cdn.example.com");
var catalog = await content.FetchCatalogAsync(channel, cancellation: ct);
if (catalog != null && catalog.Version == "v2")
{
    await content.PrepareUpdateAsync(catalog, maxConcurrency: 8, cancellation: ct);
    try
    {
        await XTask.SwitchToMainThread();
        ct.ThrowIfCancellationRequested();
        content.CommitUpdate();
    }
    catch
    {
        content.DiscardUpdate();
        throw;
    }
}
```

`FetchCatalogAsync` reads the channel pointer once and returns `null` for the active version. Otherwise it pins the release directory, authenticates the raw manifest and checks package, version, platform, addresses, GUIDs, file names, dependency indices and the required address. Apply your channel's version policy here. The example accepts only v2. Use 1–100 ASCII letters, digits, dots, underscores or hyphens for package names and versions. Single and double dots are reserved. A catalog is valid only for the active package it was fetched against.

`PrepareUpdateAsync` reuses the shipped Common bundle, copies unchanged files from the previous sandbox and downloads missing bundles concurrently. Each directory works independently with the shipped files. Preparation waits for all writers in the background and schedules downloads internally. `UpdateTimeout` applies separately to fetch and preparation. A custom `IDownloadBackend` must honor cancellation and stop writing before returning. Failure or cancellation cleans up the attempt and leaves the active package available. Only one update operation can run per controller.

**Verification.** The controller supports unencrypted XEBN bundles on a regular file system. `BundleGuid` identifies content in the header. Preparation and recovery verify length, CRC32, full-file `FileHash`, header identity, platform and asset index at the paths selected by storage, including cache hits. Set `ProbeAddress` to also read one serialized payload without creating engine objects on a worker thread. CRC and `FileHash` check for corruption. The distribution channel still needs to be trustworthy.

## 5. Switch, recover and release

- **Commit.** Pause new requests on the main thread and call `CommitUpdate()`. It writes current and previous directory identifiers on separate lines of `active.tmp`, flushes the file, atomically replaces the sibling `active` pointer and switches `Active`. If replacement fails, retry the commit or call `DiscardUpdate()` as shown above.
- **Requests and handles.** Resolve each new load through `content.Active`. Existing requests and handles stay with the old package. It retires automatically once all requests finish and their handles are released. After exiting `using` blocks or calling `Release()`, call `content.CollectUnused()` during idle time to reclaim obsolete directories. Current and previous releases stay on disk.
- **Integration.** The controller owns package lifetime. Use its package for queries and loads. It operates independently of the `XAssets.GetPackage` registry and global `AssetDatabase`. Switching leaves the player's existing `BundleAssetBackend` maps and object caches intact.

## 6. Acceptance checks

Run `dotnet run --file Tools/validate_addressable_updates.cs` in an isolated test workspace following the repository instructions. The script runs the real collector, builder, sandbox and downloader. Expect an intentional duplicate address diagnostic followed by `PASS`.

| Scenario | Expected result |
|---|---|
| Change `ByFileName` to `ByPath` | Conflict resolved, address and GUID return the same text, both tags match, missing keys do not resolve |
| Bad catalog, duplicate keys, out-of-range dependencies, traversal or wrong target | Reject the candidate before requesting bundles |
| Interruption, timeout, cancellation, CRC error or failed commit | Clean up once writers stop. Both existing and fresh handles read v1. A failed pointer replacement can be retried |
| Commit v2 and check again | Download one of two bundles and skip the repeated update. Outstanding requests and handles stay on v1. New requests use v2 |
| Change only Common in v3 and restart offline | Reuse the v2 UI bundle and download only Common. Damage a v3 bundle to recover v2. Damage the v2 manifest to recover v1 |
| Further integration tests | Exercise real CDN failures, full disks and process termination on either side of pointer replacement on target devices |
