#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_world_preview.cs
using System.IO.Compression;
using XEngine.Editor;
using XEngine.Editor.Build.PlatformCache;
using XEngine.Editor.Build.Profiles;
using XEngine.Editor.Importers;
using XEngine.Editor.Projects;
using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Runtime.AssetStreaming;
using XEngine.Runtime.Capture;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Rendering.VirtualGeometry;
using XEngine.Runtime.Resources;

static void Check(bool ok, string test)
{
    if (!ok) throw new InvalidOperationException(test);
}

static byte[] Tile(int revision)
{
    // A quad and its permanent triangle, with an independently addressable high cut.
    using var body = new MemoryStream();
    using var part = new BinaryWriter(body);
    part.Write(0); part.Write(4); part.Write(2);
    for (int i = 0; i < 4; i++)
    {
        part.Write(i * 100); part.Write(revision); part.Write(0); part.Write(0);
    }
    foreach (int count in new[] { 6, 3 })
    {
        part.Write(count); part.Write(1); part.Write(count == 6 ? 0f : 1f);
        part.Write(0f); part.Write(0f); part.Write(0f); part.Write(1f); part.Write((float)count);
        for (int i = 0; i < count; i++) part.Write((ushort)(i % 4));
    }
    using var packed = new MemoryStream();
    using (var zip = new ZLibStream(packed, CompressionLevel.Fastest, leaveOpen: true)) zip.Write(body.ToArray());
    using var buffer = new MemoryStream();
    using var w = new BinaryWriter(buffer);
    w.Write(VirtualGeometryBatchData.Signature);
    w.Write(4); w.Write(9); w.Write(1); w.Write(4); w.Write("Quad"u8);
    for (int i = 0; i < 6; i++) w.Write(i < 3 ? 0f : 1f);
    w.Write(1); w.Write((int)body.Length); w.Write((int)packed.Length); w.Write(packed.ToArray());
    w.Write(revision);
    return buffer.ToArray();
}

static byte[] Atlas()
{
    using var buffer = new MemoryStream();
    using var w = new BinaryWriter(buffer);
    w.Write(WorldTextureAtlas.Signature);
    w.Write(1); w.Write(1); w.Write(1);
    byte[] pixels = new byte[803 * 702 * 4];
    new Random(5).NextBytes(pixels);
    byte[] file = PngEncoder.Encode(pixels, 803, 702);
    w.Write(file.Length); w.Write(file);
    return buffer.ToArray();
}

var root = Directory.CreateTempSubdirectory("xe-preview-");
EditorAssetBackend? backend = null;
try
{
    var project = Project.Create(root.FullName, "Preview");
    backend = new EditorAssetBackend(project);
    AssetDatabase.Current = backend;
    var importer = new TextAssetImporter();
    var host = (IWorldPagePreview)backend;
    var id = Guid.NewGuid();
    string file = Path.Combine(project.AssetsPath, "Tiles.bytes");
    TextAsset Import(byte[] raw)
    {
        File.WriteAllBytes(file, raw);
        var ctx = new ImportContext(id, file, null);
        if (!importer.Import(ctx) || ctx.MainAsset is not TextAsset text)
            throw new InvalidOperationException("Raw import failed");
        Check(text.AsSpan().SequenceEqual(raw), "Importer modified source data");
        return text;
    }
    using (var plain = Import("user data"u8.ToArray()))
        Check(host.PreviewWorldAsset(plain) == null, "Untagged binary must remain unchanged");

    var store = WorldPageArtifacts.Store(project);
    using var first = Import(Tile(1));
    var data = VirtualGeometryBatchData.FromAsset(first);
    Check(data.PageCount == 1 && data.Meshes[0].Parts[0].Levels[^1].Ready &&
        !data.Meshes[0].Parts[0].Levels[0].Ready, "Preview must boot with the permanent cut only");
    var original = data.Archive!;
    byte[] before = await original.ReadAsync(0);
    Check(store.TryGetEntry(WorldPageArtifacts.Desktop, id, out var entry), "Editor did not prime the artifact");
    string blob = store.GetBlobPath(entry.BlobSha256);
    DateTime stamp = File.GetLastWriteTimeUtc(blob);

    string output = Path.Combine(root.FullName, "player");
    var meta = EchoObject.NewCompound();
    meta["Bytes"] = new EchoObject(first.Bytes);
    byte[] rawEcho = BuildWorldPages.Write(meta);
    byte[] packed = BuildWorldPages.Transform(rawEcho, output, guid: id, artifacts: store);
    Check(File.GetLastWriteTimeUtc(blob) == stamp, "Identical player build rewrote preview");
    using var reader = new BinaryReader(new MemoryStream(packed));
    using var provider = new ReadOnlyDirectoryAssetStreamProvider(output);
    var player = new WorldPageArchive(EchoObject.ReadFromBinary(reader)["Bytes"].ByteArrayValue, provider);
    Check(player.External && (await player.ReadAsync(0)).AsSpan().SequenceEqual(before), "Preview and player diverged");

    // Damage a detail page only after opening it. A file-backed preview must
    // detect the changed bytes rather than returning a retained full copy.
    using (var fs = File.Open(blob, FileMode.Open, FileAccess.ReadWrite))
    {
        fs.Position = fs.Length - 1;
        int b = fs.ReadByte();
        fs.Position--;
        fs.WriteByte((byte)(b ^ 1));
    }
    bool failed = false;
    try { await original.ReadAsync(0); } catch (InvalidDataException) { failed = true; }
    Check(failed, "Expected a physical read and checksum failure");
    Check(BuildWorldPages.Transform(rawEcho, output, guid: id, artifacts: store).AsSpan().SequenceEqual(packed),
        "Corruption changed packaged directory");
    Check((await original.ReadAsync(0)).AsSpan().SequenceEqual(before), "Blob repair failed");

    using var next = Import(Tile(2));
    var revised = VirtualGeometryBatchData.FromAsset(next);
    Check(!(await revised.Archive!.ReadAsync(0)).AsSpan().SequenceEqual(before), "Stale revision reused");
    Check((await original.ReadAsync(0)).AsSpan().SequenceEqual(before), "Revision invalidated a live view");

    using var maps = Import(Atlas());
    var desktop = host.PreviewWorldAsset(maps)!;
    var mobile = WorldPageArtifacts.Resolve(store, id, maps.Bytes, true, preview: true);
    Check(mobile.Count > desktop.Count && mobile.Count > 1, "Unexpected mobile page sizes");
    Check(!mobile.Metadata.Span.SequenceEqual(desktop.Metadata.Span), "Separate image preview profiles required");
    Check(WorldPageArtifacts.Resolve(store, id, maps.Bytes, false).Metadata.Span.SequenceEqual(desktop.Metadata.Span),
        "Opening a handheld build replaced the desktop preview");
    Console.WriteLine("PASS editor preview, deferred file reads, player parity, corruption repair, reimport and variant isolation");
}
finally
{
    AssetDatabase.Current = null;
    backend?.Dispose();
    if (root.Parent?.FullName != new DirectoryInfo(Path.GetTempPath()).FullName.TrimEnd(Path.DirectorySeparatorChar)
        || !root.Name.StartsWith("xe-preview-", StringComparison.Ordinal))
        throw new InvalidOperationException("Unexpected test directory");
    root.Delete(recursive: true);
}
