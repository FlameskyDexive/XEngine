// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

using XEngine.Echo;
using XEngine.Editor.AssetBundles.BuildPipeline;
using XEngine.Editor.Build.PlatformCache;
using XEngine.Runtime.AssetStreaming;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Rendering.VirtualGeometry;

namespace XEngine.Editor.Build.Profiles;

/// <summary>Split an importer's portable page archive after selecting the platform variant.
/// The cache, project's GUIDs and Resources addresses are unchanged.</summary>
internal static class BuildWorldPages
{
    internal static HashSet<Guid> CollectTextureMaps(HashSet<Guid> assets)
        => EditorAssetBackend.Instance is { } db ? WorldTexturePageBuilder.Select(db.GetAllEntries(), assets) : [];

    // Use exactly the collector closure passed to the writer. Simulation and
    // platform players share the same portable asset directory and page paths.
    internal static Func<Guid, byte[], byte[]> BundleTransform(
        string contentDirectory, PlatformArtifactStore? artifacts, IEnumerable<BundleBuildCollection>? collections,
        bool handheld, bool compressMeshes, IReadOnlyDictionary<Guid, byte[]>? overrides = null, bool simulate = false,
        Action<WorldPageInfo>? pageWritten = null)
    {
        var assets = new HashSet<Guid>();
        var roots = new HashSet<Guid>();
        if (collections != null)
        {
            foreach (var collection in collections)
            {
                assets.UnionWith(collection.AssetToBundle.Keys);
                roots.UnionWith(collection.ExplicitRootAssets);
            }
        }
        var maps = CollectTextureMaps(assets);
        maps.ExceptWith(roots); // Independently addressable textures must remain complete.
        return (guid, payload) =>
        {
            if (overrides != null && overrides.TryGetValue(guid, out byte[]? replacement)) payload = replacement;
            if (compressMeshes) payload = BuildMeshVertexCompression.Transform(payload);
            payload = Transform(payload, contentDirectory, handheld, maps.Contains(guid), guid, artifacts, pageWritten);
            return simulate ? payload : BuildTexturePayloadCompressor.Transform(payload);
        };
    }

    internal static byte[] Transform(byte[] payload, string contentDirectory, bool handheld = false, bool streamTexture = false,
        Guid guid = default, PlatformArtifactStore? artifacts = null, Action<WorldPageInfo>? pageWritten = null)
    {
        bool geometry = payload.Length >= (handheld ? 128 : 256) * 1024 && payload.AsSpan().IndexOf("VGData"u8) >= 0;
        if (!geometry && !streamTexture && payload.AsSpan().IndexOf("XWPAGE1\0"u8) < 0
            && payload.AsSpan().IndexOf(VirtualGeometryBatchData.Signature) < 0
            && payload.AsSpan().IndexOf(VirtualGeometryBatchData.HierarchySignature) < 0
            && payload.AsSpan().IndexOf(WorldTextureAtlas.Signature) < 0) return payload;
        using var input = new MemoryStream(payload, writable: false);
        using var reader = new BinaryReader(input);
        EchoObject echo = EchoObject.ReadFromBinary(reader);
        if (echo.TagType != EchoType.Compound) return payload;
        if (geometry && echo.TryGet("VGData", out var vg) && vg.TagType == EchoType.ByteArray
            && echo.TryGet("SourceTriangleCount", out _))
            return VirtualGeometryPageBuilder.Cook(payload, echo, contentDirectory, handheld, pageWritten);
        if (streamTexture && echo.TryGet("ImageFormat", out _))
            return WorldTexturePageBuilder.Cook(payload, echo, contentDirectory, handheld, pageWritten);
        if (!echo.TryGet("Bytes", out var bytes) || bytes.TagType != EchoType.ByteArray) return payload;
        byte[] data = bytes.ByteArrayValue;
        WorldPageArchive archive;
        if (WorldPageArtifacts.Recognizes(data))
            archive = WorldPageArtifacts.Resolve(artifacts, guid, data, handheld);
        else if (WorldPageArchive.HasSignature(data))
            archive = new WorldPageArchive(data);
        else return payload;
        echo["Bytes"] = new EchoObject(Extract(archive, contentDirectory, pageWritten));
        return Write(echo);
    }

    internal static byte[] Extract(WorldPageArchive archive, string contentDirectory, Action<WorldPageInfo>? pageWritten = null)
    {
        string folder = Path.Combine(contentDirectory, "WorldPages");
        Directory.CreateDirectory(folder);
        return archive.Extract((page, data) =>
        {
            string path = Path.Combine(contentDirectory, page.Path);
            File.WriteAllBytes(path, data.Span);
            pageWritten?.Invoke(page);
        });
    }

    internal static byte[] Write(EchoObject echo)
    {
        using var output = new MemoryStream();
        using (var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true))
            echo.WriteToBinary(writer);
        return output.ToArray();
    }
}