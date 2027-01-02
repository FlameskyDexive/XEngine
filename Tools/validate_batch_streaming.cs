#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_batch_streaming.cs [-- WebGPU|Vulkan]
using System.Runtime.InteropServices;
using XEngine.Editor.Build.Profiles;
using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Runtime.AssetStreaming;
using XEngine.Runtime.Backends.Vulkan;
using XEngine.Runtime.Backends.WebGPU;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Rendering.VirtualGeometry;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using System.IO.Compression;
using Batch = XEngine.Runtime.Rendering.VirtualGeometry.VirtualGeometryBatchData;
using XEngine.Vector;

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static byte[] Read(GraphicsBuffer buffer, int bytes) => Graphics.BackendDevice switch
{
    VulkanGraphicsDevice vk => vk.ReadBuffer(vk.Buffers[buffer.Handle], 0, bytes),
    WebGPUGraphicsDevice web => web.ReadBuffer(web.Buffers[buffer.Handle], 0, bytes),
    _ => throw new NotSupportedException()
};

// Four disjoint stands of 48k vertices each. Interleaved UV and normal seams
// distinguish models even when their packed positions are identical.
static byte[] Grove()
{
    const int trees = 4, count = 48000;
    using var output = new MemoryStream();
    using var w = new BinaryWriter(output);
    w.Write(Batch.Signature);
    w.Write(trees * count);
    w.Write(trees * (count + 3));
    w.Write(trees);
    for (int i = 0; i < trees; i++)
    {
        w.Write(4);
        w.Write("Tree"u8);
        for (int k = 0; k < 6; k++) w.Write(k < 3 ? 0f : 1f);
        w.Write(1);
        using var body = new MemoryStream();
        using var b = new BinaryWriter(body);
        b.Write(i);
        b.Write(count);
        b.Write(2);
        for (int n = 0; n < count; n++)
        {
            b.Write(n / 2);
            b.Write(n & 1023);
            b.Write((n & 1) * 0x3800);
            b.Write(0x15555555 + i);
        }
        foreach (int length in new[] { count, 3 })
        {
            b.Write(length);
            b.Write((length + 383) / 384);
            b.Write(length == 3 ? 1f : 0f);
            for (int n = 0; n < length; n += 384)
            {
                b.Write(0f); b.Write(0f); b.Write(0f); b.Write(1f);
                b.Write((float)Math.Min(length - n, 384));
            }
            for (int n = 0; n < length; n++) b.Write((ushort)(count - 1 - n));
        }
        using var stored = new MemoryStream();
        using (var zip = new ZLibStream(stored, CompressionLevel.Fastest, leaveOpen: true))
            zip.Write(body.ToArray());
        w.Write((int)body.Length);
        w.Write((int)stored.Length);
        w.Write(stored.ToArray());
    }
    w.Write("scene information"u8);
    return output.ToArray();
}

byte[] source = Grove();
var raw = new Batch(source);
var temp = Directory.CreateTempSubdirectory("xe-batch-");
bool gpu = args.Length > 0;
if (gpu)
{
    GraphicsBackendSelection.Preferred = Enum.Parse<GraphicsBackend>(args[0], true);
    Graphics.Initialize(debug: true);
}
try
{
    int desktop = 0;
    foreach (bool handheld in new[] { false, true })
    {
        var header = EchoObject.NewCompound();
        header["Bytes"] = new EchoObject(source);
        byte[] payload = BuildWorldPages.Transform(BuildWorldPages.Write(header), temp.FullName, handheld);
        using var input = new BinaryReader(new MemoryStream(payload));
        byte[] cooked = EchoObject.ReadFromBinary(input)["Bytes"].ByteArrayValue;
        Check(cooked.Length < source.Length / 4, "Root cut not reduced");
        using var provider = new DirectoryAssetStreamProvider(temp.FullName);
        var data = new Batch(cooked, provider);
        Check(data.PageCount > 4 && data.Payload.Span.SequenceEqual(raw.Payload.Span), "Missing pages or payload");
        Check(data.Meshes.Length == 4 && data.ClusterCount == raw.ClusterCount, "Changed mesh table");
        if (!handheld) desktop = data.PageCount;
        else Check(data.PageCount > desktop, "Mobile page sizes");
        for (int i = 0; i < data.Meshes.Length; i++)
        {
            data.BuildRayMesh(data.Meshes[i], out var p, out var ids);
            raw.BuildRayMesh(raw.Meshes[i], out var q, out var tris);
            Check(p.AsSpan().SequenceEqual(q) && ids.AsSpan().SequenceEqual(tris), "Ray proxy");
        }
        Console.WriteLine($"PASS handheld={handheld} startup {source.Length} -> {cooked.Length}, {data.PageCount} pages");
        if (!gpu) continue;
        var limits = WorldRenderBudget.Resolve(WorldDeviceProfile.Detect(handheld)) with
        {
            GeometryBytes = 1100000, UploadBytesPerFrame = 1 << 20, ConcurrentReads = 3
        };
        using var stream = new VirtualGeometryBatchStream(data, in limits) { IdleFrames = 300 };
        using var cache = new WorldPageCache(limits);
        using var extra = Graphics.CreateBuffer(BufferType.StructuredBuffer, new Float4[1]);
        var view = stream.Bind(extra, extra);

        void Verify(int tree, int lod)
        {
            using (var wait = Graphics.GetCommandBuffer()) Graphics.SubmitAndWait(wait);
            var v = MemoryMarshal.Cast<byte, Batch.Vertex>(Read(view.Vertices, (int)view.Vertices.SizeInBytes).AsSpan());
            var ids = MemoryMarshal.Cast<byte, uint>(Read(view.Indices, (int)view.Indices.SizeInBytes).AsSpan());
            var level = data.Meshes[tree].Parts[0].Levels[lod];
            var original = raw.Meshes[tree].Parts[0].Levels[lod];
            Check(level.Ready && level.Count == original.Count && level.ClusterBase == original.ClusterBase, "Cut metadata");
            for (int i = 0; i < level.Count; i++)
            {
                var a = v[level.Vertex + (int)ids[level.First + i]];
                var b = raw.Vertices[original.Vertex + (int)raw.Indices[i + original.First]];
                if (a.XY != b.XY || a.Z != b.Z || a.Normal != b.Normal || a.UV != b.UV)
                    throw new InvalidOperationException($"Damaged vertex in {tree}, level {lod}, corner {i}");
            }
        }
        int Select(int tree, int wanted = 0, bool prefetch = false)
        {
            stream.BeginSelection();
            int lod = stream.ResolveLevel(data.Meshes[tree].Parts[0], wanted, 100);
            stream.PublishSelection(prefetch);
            return lod;
        }
        void Step()
        {
            cache.BeginFrame(limits);
            stream.Advance(cache);
            Check(stream.MappedBytes <= limits.GeometryBytes && stream.MappedBytes <= stream.CapacityBytes,
                "Pool exceeded");
            Check(cache.Stats.UploadedThisFrame <= limits.UploadBytesPerFrame, "Upload budget");
        }
        Check(Select(0, 1) == 1, "Missing root");
        Step(); Step();
        Check(cache.Stats.CompletedReads == 0, "Distant view caused IO");
        foreach (int tree in new[] { 0, 1, 2, 3, 0 })
        {
            Check(Select(tree) == 1 && stream.MissingGroups == 1, "Incomplete level visible");
            Verify(tree, 1);
            int steps = 0;
            while (Select(tree) != 0 && ++steps < 500)
            {
                Step();
                Thread.Sleep(2);
            }
            Check(steps < 500 && cache.Stats.Failures == 0, "Did not reach detail " + cache.LastError);
            Verify(tree, 0);
            if (tree == 0)
            {
                stream.BeginSelection();
                stream.ResolveLevel(data.Meshes[1].Parts[0], 0, 100);
                stream.Prefetch(stream.RecordView());
                Check(stream.MissingGroups == 0 && stream.PendingGroups == 0 && stream.BudgetLimitedGroups == 0,
                    "Unplaceable prefetch blocked an active view");
                long priorReads = cache.Stats.CompletedReads;
                for (int i = 0; i < 12; i++) { Step(); Thread.Sleep(1); }
                Check(cache.Stats.CompletedReads == priorReads, "Read an inadmissible prediction");
                Verify(tree, 0);
                stream.ClearPrefetch();
            }
        }
        Check(stream.Evictions >= 4, "Expected slot reuse");
        (int, int) Both(int a, int b)
        {
            stream.BeginSelection();
            int one = stream.ResolveLevel(data.Meshes[0].Parts[0], 0, a);
            int two = stream.ResolveLevel(data.Meshes[1].Parts[0], 0, b);
            stream.PublishSelection();
            Check(stream.BudgetLimitedGroups == 1, "Did not account for constrained visibility");
            return (one, two);
        }
        // The pool fits one tree. Keep it stable across near-tied priorities.
        Check(Both(100, 102) == (0, 1) && stream.MissingGroups == 0, "Near tie caused thrashing");
        Check(Both(100, 400) == (0, 1), "In-flight addresses changed");
        cache.BeginFrame(limits);
        Check(stream.Advance(cache), "Must request a cut without the displaced tree");
        Verify(0, 0);
        Check(Both(100, 400) == (1, 1), "Old address still pinned");
        for (int i = 0; stream.PendingGroups > 0 && i < 500; i++) { Step(); Thread.Sleep(2); }
        Check(Both(100, 400) == (1, 0) && stream.MissingGroups == 0 && stream.PendingGroups == 0,
            "Higher priority detail did not converge");
        Verify(1, 0);
        Select(0, 1);
        for (int i = 0; i < 384; i++) Step();
        Check(stream.MappedBytes == 0 && cache.Stats.ResidentPages == 0, "Unused detail pinned");
        Console.WriteLine($"PASS {args[0]} verified every GPU triangle, protected visible pages during prefetch, " +
            $"{stream.Evictions} GPU evictions, {cache.Stats.TransferredBytes} downloaded");
    }
}
finally
{
    if (gpu) Graphics.Dispose();
    if (temp.Parent?.FullName != new DirectoryInfo(Path.GetTempPath()).FullName.TrimEnd(Path.DirectorySeparatorChar)
        || !temp.Name.StartsWith("xe-batch-", StringComparison.Ordinal)) throw new InvalidOperationException("Unexpected test directory");
    temp.Delete(recursive: true);
}
