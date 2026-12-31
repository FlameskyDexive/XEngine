// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;

using XEngine.Editor.Build.Android;
using XEngine.Editor.Build.Profiles;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Settings;
using XEngine.Runtime.AssetStreaming;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Rendering.VirtualGeometry;

namespace XEngine.Editor.Build.PlatformCache;

/// <summary>Share the platform artifact store between Play mode and packaging.
/// Each entry retains a single immutable inline archive, never a reference to
/// a build directory. Source replacements are keyed by bytes, not just GUID.</summary>
internal static class WorldPageArtifacts
{
    internal const string Desktop = "world-desktop";
    internal const string Handheld = "world-handheld";
    private const string Encoder = "world-pages-v1";

    internal static PlatformArtifactStore Store(Project project)
        => PlatformCacheManager.Current is { } manager && ReferenceEquals(project, manager.Project)
            ? manager.Store : PlatformArtifactStore.ForProject(project);

    internal static bool Recognizes(ReadOnlySpan<byte> data)
        => VirtualGeometryBatchData.IsSource(data) || data.StartsWith(WorldTextureAtlas.Signature);

    // Use a common desktop layout across PC, desktop browser and editor. Likewise
    // the handheld package is reusable by native or browser-based mobile hosts.
    internal static WorldPageArchive Resolve(PlatformArtifactStore? store, Guid guid, byte[] source,
        bool handheld, bool preview = false)
    {
        bool mesh = VirtualGeometryBatchData.IsSource(source);
        if (!mesh && !source.AsSpan().StartsWith(WorldTextureAtlas.Signature))
            throw new InvalidDataException("Unrecognized world asset");
        string target = handheld ? Handheld : Desktop;
        var kind = mesh ? PlatformAssetKind.Mesh : PlatformAssetKind.Texture;
        // Portable atlas archives carry both original bytes and an optional
        // WebGPU variant. Standalone Android texture settings are independent.
        var etc = handheld && !mesh ? AndroidTexturePayloadEncoder.DiscoverEtc2Encoder(
            Environment.GetEnvironmentVariable("XENGINE_WORLD_ETC2COMP")) : null;
        PlatformVariantKey key = default;
        bool repair = false;
        if (store != null && guid != Guid.Empty)
        {
            key = PlatformVariantKey.Create(guid, kind, PlatformVariantKey.ComputeBytesSha256(source), "",
                handheld ? BuildTarget.Android : BuildTarget.Windows, target,
                source.AsSpan().StartsWith(VirtualGeometryBatchData.HierarchySignature) ?
                    (handheld ? "world-regions-v3" : "world-regions-v2") :
                etc != null ? $"world-atlas-etc2-v2:{etc.Version}:{etc.Sha256}" : Encoder);
            if (store.TryGetEntry(target, guid, out var entry) && entry.VariantKey == key &&
                entry.EntryKind == PlatformArtifactEntryKind.Blob)
            {
                string path = store.GetBlobPath(entry.BlobSha256);
                try
                {
                    if (new FileInfo(path).Length == entry.PayloadBytes)
                    {
                        // Preview reads only the directory. Verify each page at point of use.
                        if (preview) return WorldPageArchive.OpenArtifact(path);
                        // A build must never publish a damaged cache entry.
                        byte[] cached = File.ReadAllBytes(path);
                        if (PlatformVariantKey.ComputeBytesSha256(cached) == entry.BlobSha256)
                            return new WorldPageArchive(cached);
                    }
                }
                catch (IOException) { }
                catch (InvalidDataException) { }
                repair = true;
            }
        }

        bool cacheable = true;
        byte[] data = mesh ? BatchGeometryPageBuilder.Cook(source, handheld) :
            WorldAtlasPageBuilder.Cook(source, handheld, etc, out cacheable);
        if (cacheable && store != null && guid != Guid.Empty)
        {
            string hash = store.PutBlob(target, guid, kind, key, data, repair);
            store.FlushIndex(target);
            if (preview) return WorldPageArchive.OpenArtifact(store.GetBlobPath(hash));
        }
        return new WorldPageArchive(data);
    }
}
