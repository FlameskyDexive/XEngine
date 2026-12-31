#!/usr/bin/env dotnet
#:project ../XEngine.Runtime/XEngine.Runtime.csproj
#:property AssemblyName=XEngine.Runtime.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_batch_delivery.cs -- source.bytes Content [more/Content | player.apk ...]
// Compare what ships, including every external page, to the unpaged authoring DAG.
// Group boundaries, vertex remaps, compressed sizes and IO page sizes may differ.
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;
using XEngine.Echo;
using XEngine.Runtime.AssetBundles;
using XEngine.Runtime.AssetStreaming;
using Batch = XEngine.Runtime.Rendering.VirtualGeometry.VirtualGeometryBatchData;

if (args.Length < 2) throw new ArgumentException("Expected authoring .bytes and one or more Content directories or APKs");
using var meta = JsonDocument.Parse(File.ReadAllBytes(args[0] + ".meta"));
Guid id = meta.RootElement.GetProperty("guid").GetGuid();
var source = new Batch(File.ReadAllBytes(args[0]));
if (!source.HasHierarchy || source.Archive != null) throw new InvalidDataException("Expected an unpaged batch hierarchy");
const string prefix = "assets/xengine/Content/";
for (int i = 1; i < args.Length; i++)
{
    string path = args[i];
    Console.WriteLine($"Checking {path}");
    using var apk = Directory.Exists(path) ? null : ZipFile.OpenRead(path);
    using IAssetStreamProvider provider = apk == null
        ? new ReadOnlyDirectoryAssetStreamProvider(path)
        : new CallbackAssetStreamProvider("APK", name => apk.GetEntry(prefix + name)?.Open(), (_, _) => []);
    byte[] bytes = ReadDirectory(path, apk, id);
    await Verify(source, new Batch(bytes, provider), bytes.Length);
}

static byte[] ReadDirectory(string path, ZipArchive? apk, Guid guid)
{
    // Resolve the GUID from the actual package, not the editor cache or staging area.
    if (apk == null)
    {
        foreach (string item in Directory.EnumerateFiles(path, "*.bundle", SearchOption.AllDirectories))
        {
            using var bundle = AssetBundle.LoadFromFile(item);
            if (bundle.Contains(guid)) return Bytes(bundle.ReadAssetData(guid));
        }
        foreach (string item in Directory.EnumerateFiles(path, "*.xenginepak"))
        {
            using var file = File.OpenRead(item);
            if (ReadPak(file) is { } data) return data;
        }
    }
    else
    {
        foreach (var item in apk.Entries)
        {
            if (!item.FullName.StartsWith(prefix, StringComparison.Ordinal)
                || !item.FullName.EndsWith(".xenginepak", StringComparison.OrdinalIgnoreCase)) continue;
            using var file = item.Open();
            if (ReadPak(file) is { } data) return data;
        }
    }
    throw new InvalidDataException($"Asset {guid:D} is missing from {path}");

    byte[]? ReadPak(Stream file)
    {
        using var pak = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
        if (pak.GetEntry($"{guid:D}.asset") is not { } entry) return null;
        using var reader = new BinaryReader(entry.Open());
        return Bytes(EchoObject.ReadFromBinary(reader));
    }

    static byte[] Bytes(EchoObject? asset) => asset is not null && asset.TryGet("Bytes", out var bytes)
        && bytes is { TagType: EchoType.ByteArray, ByteArrayValue: { } value }
            ? value : throw new InvalidDataException("Expected a TextAsset");
}

static async Task Verify(Batch raw, Batch batch, int bootBytes)
{
    if (batch.Archive is not { External: true } archive || !batch.HasHierarchy
        || raw.Meshes.Length != batch.Meshes.Length || raw.SourceTriangleCount != batch.SourceTriangleCount
        || !raw.Payload.Span.SequenceEqual(batch.Payload.Span))
        throw new InvalidDataException("Hierarchy, source count or application payload differs");

    // Slot zero owns the always-resident roots, the remaining slots map to streaming groups.
    var levels = new List<(Batch.Level Raw, Batch.Level Packed)>[batch.Groups.Length + 1];
    for (int i = 0; i < levels.Length; i++) levels[i] = [];
    long sourceIndices = 0, allIndices = 0;
    for (int m = 0; m < raw.Meshes.Length; m++)
    {
        var a = raw.Meshes[m];
        var b = batch.Meshes[m];
        if (a.Name != b.Name || !a.Low.Equals(b.Low) || !a.Extent.Equals(b.Extent) || a.Parts.Length != b.Parts.Length)
            throw new InvalidDataException($"Mesh {m} differs");
        for (int p = 0; p < a.Parts.Length; p++)
        {
            var x = a.Parts[p];
            var y = b.Parts[p];
            if (x.Slot != y.Slot || x.Levels.Length != y.Levels.Length || x.SourceIndexCount != y.SourceIndexCount)
                throw new InvalidDataException($"Part {m}/{p} differs");
            for (int n = 0; n < x.Levels.Length; n++)
            {
                var u = x.Levels[n];
                var v = y.Levels[n];
                if (u.Count != v.Count || u.Error != v.Error || u.Depth != v.Depth || !u.Center.Equals(v.Center)
                    || u.Radius != v.Radius || !u.Refines.AsSpan().SequenceEqual(v.Refines)
                    || !MemoryMarshal.AsBytes(u.Clusters.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(v.Clusters.AsSpan())))
                    throw new InvalidDataException($"Group {m}/{p}/{n} differs");
                levels[v.Group + 1].Add((u, v));
                allIndices += u.Count;
                for (int k = 0; k < u.Clusters.Length; k++)
                    if (u.Refines[k] < 0) sourceIndices += (int)u.Clusters[k].Count;
            }
        }
    }
    if (sourceIndices != 3 * raw.SourceTriangleCount) throw new InvalidDataException("Incomplete source coverage");

    long stored = bootBytes, decoded = 0;
    byte[] block = [];
    for (int slot = 0; slot < levels.Length; slot++)
    {
        if (levels[slot].Count == 0) throw new InvalidDataException($"Orphan residency group {slot - 1}");
        if (slot == 0)
        {
            Compare(slot, batch.Vertices, batch.Indices, []);
            continue;
        }
        var group = batch.Groups[slot - 1];
        int vertexBytes = checked(16 * group.Vertices);
        int length = checked(vertexBytes + 2 * group.Indices);
        if (block.Length < length) block = GC.AllocateUninitializedArray<byte>(length);
        int offset = 0;
        for (int p = group.First; p < group.First + group.Count; p++)
        {
            // The actual runtime reader verifies the decoded size and checksum.
            byte[] page = await archive.ReadAsync(p);
            page.CopyTo(block, offset);
            offset += page.Length;
            stored += archive[p].StoredBytes;
        }
        if (offset != length) throw new InvalidDataException($"Group {slot - 1} size mismatch");
        decoded += length;
        Compare(slot, MemoryMarshal.Cast<byte, Batch.Vertex>(block.AsSpan(0, vertexBytes)), [],
            MemoryMarshal.Cast<byte, ushort>(block.AsSpan(vertexBytes, length - vertexBytes)));
    }
    Console.WriteLine($"PASS meshes={batch.Meshes.Length} clusters={batch.ClusterCount} source={sourceIndices / 3} "
        + $"trianglesWithAncestors={allIndices / 3} groups={batch.Groups.Length} pages={archive.Count} "
        + $"bootBytes={bootBytes} storedBytes={stored} decodedPageBytes={decoded}");

    void Compare(int slot, ReadOnlySpan<Batch.Vertex> vertices, ReadOnlySpan<uint> root, ReadOnlySpan<ushort> ids)
    {
        foreach (var (a, b) in levels[slot])
        {
            for (int i = 0; i < a.Count; i++)
            {
                ref readonly var u = ref raw.Vertices[a.VertexOffset + (int)raw.Indices[a.IndexOffset + i]];
                int j = b.IndexOffset + i;
                int index = slot == 0 ? (int)root[j] : ids[j];
                ref readonly var v = ref vertices[b.VertexOffset + index];
                if (u.XY != v.XY || u.Z != v.Z || u.UV != v.UV || u.Normal != v.Normal)
                    throw new InvalidDataException($"Vertex or winding mismatch in group {slot - 1} at index {j}");
            }
        }
    }
}
