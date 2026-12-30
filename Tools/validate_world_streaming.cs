#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_world_streaming.cs
// No game data, editor or GPU required. Exercise the real exporter, player mounts and demand queue.
using System.IO.Compression;
using System.Net;
using System.Text;
using XEngine.Async;
using XEngine.Editor.Build.Android;
using XEngine.Editor.Build.HarmonyOS;
using XEngine.Editor.Build.Profiles;
using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Runtime.AssetStreaming;
using XEngine.Runtime.AssetBundles;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

Check(Crc32Algorithm.Compute("123456789"u8) == 0xcbf43926, "Standard CRC-32 check vector");
var fixture = new byte[131089];
new Random(3371).NextBytes(fixture);
foreach (int count in new[] { 0, 1, 7, 8, 9, 16, 4095, 65537, 131070 })
{
    uint reference = Crc32Algorithm.InitialValue;
    for (int i = 0; i < count; i++) reference = Crc32Algorithm.Update(reference, fixture[i + 3]);
    Check(Crc32Algorithm.Compute(fixture, 3, count) == ~reference, "Unaligned CRC-32 " + count);
    using var stream = new MemoryStream(fixture, 3, count, writable: false);
    Check(Crc32Algorithm.Compute(stream) == ~reference, "Incremental CRC-32 " + count);
}

static async Task StepUntil(WorldPageCache cache, WorldRenderBudget budget, Func<bool> done)
{
    for (int i = 0; i < 1000; i++)
    {
        if (done()) return;
        await Task.Delay(2);
        cache.BeginFrame(budget);
    }
    throw new TimeoutException($"Page never completed. {cache.Stats} {cache.LastError}");
}

static byte[] ToBinary(EchoObject echo)
{
    using var ms = new MemoryStream();
    using var writer = new BinaryWriter(ms);
    echo.WriteToBinary(writer);
    writer.Flush();
    return ms.ToArray();
}

var temp = Directory.CreateTempSubdirectory("xe-world-");
try
{
    const int size = 128 * 1024;
    var raw = new[] { new byte[size], new byte[size], new byte[size] };
    new Random(2).NextBytes(raw[0]);
    Array.Fill(raw[1], (byte)55);
    new Random(3).NextBytes(raw[2]);
    var inline = WorldPageArchive.Create("hill"u8, raw);
    var source = new WorldPageArchive(inline);
    Check(!source.External && source[1].Compressed && !source[0].Compressed, "Page codec selection");
    Check((await source.ReadAsync(1)).AsSpan().SequenceEqual(raw[1]), "Inline decode");
    bool rejected = false;
    try { _ = new WorldPageArchive(inline[..^1]); }
    catch (InvalidDataException) { rejected = true; }
    Check(rejected, "Truncated directory accepted");

    var id = Guid.NewGuid();
    using var text = new TextAsset(inline, "Heightfield");
    var original = ToBinary(Serializer.Serialize(text));
    var cooked = BuildWorldPages.Transform(original, temp.FullName);
    Check(cooked.Length < 1024 && original.Length > size * 2, "Startup asset still contains detail");
    File.WriteAllBytes(Path.Join(temp.FullName, "asset_manifest.bin"), ToBinary(EchoObject.NewCompound()));
    File.WriteAllBytes(Path.Join(temp.FullName, id + ".asset"), cooked);
    using (var pak = ZipFile.Open(Path.Join(temp.FullName, "world.xenginepak"), ZipArchiveMode.Create))
    using (var stream = pak.CreateEntry(id + ".asset").Open())
        stream.Write(cooked);

    using var disk = new DirectoryAssetStreamProvider(temp.FullName);
    foreach (var mode in new[] { AssetPackagingMode.LooseFiles, AssetPackagingMode.XEnginePak })
    {
        using var player = new PlayerAssetBackend(mode, disk);
        AssetDatabase.Current = player;
        using var loaded = (TextAsset)player.Get(id)!;
        var archive = new WorldPageArchive(loaded.Bytes);
        Check(archive.External && archive.Metadata.Span.SequenceEqual("hill"u8), "Lost page directory");
        Check((await archive.ReadAsync(0)).AsSpan().SequenceEqual(raw[0]), "Bad payload from " + mode);
        Check((await archive.ReadAsync(1)).AsSpan().SequenceEqual(raw[1]), "Bad compressed payload from " + mode);
        AssetDatabase.Current = null;
    }

    // A real handheld build must account for the sidecar pages in addition to the asset GUIDs.
    var mobileRoot = temp.CreateSubdirectory("handheld");
    var content = mobileRoot.CreateSubdirectory("Content");
    var pages = new WorldPageClosure();
    var mobile = BuildWorldPages.Transform(original, content.FullName, handheld: true, pageWritten: pages.Record);
    _ = BuildWorldPages.Transform(original, content.FullName, handheld: true, pageWritten: pages.Record);
    Check(pages.Count == raw.Length, "Shared pages must have a single physical entry");
    string loosePath = Path.Combine(content.FullName, id + ".asset");
    File.WriteAllBytes(loosePath, mobile);
    Check(AndroidAssetPayloadInspector.Inspect(mobileRoot.FullName, AssetPackagingMode.LooseFiles, [id], pages)
        .IsExactClosure, "Android loose pages");
    var harmony = await HarmonyOSAssetPayloadFinalizer.FinalizeAsync(
        mobileRoot.FullName, AssetPackagingMode.LooseFiles, [id], pages: pages);
    Check(File.Exists(harmony.ManifestPath), "HarmonyOS pages absent from payload");
    File.Delete(loosePath);
    string pakPath = Path.Combine(content.FullName, "world.xenginepak");
    using (var packed = ZipFile.Open(pakPath, ZipArchiveMode.Create))
    using (var data = packed.CreateEntry(id + ".asset").Open())
        data.Write(mobile);
    Check(AndroidAssetPayloadInspector.Inspect(mobileRoot.FullName, AssetPackagingMode.XEnginePak, [id], pages)
        .IsExactClosure, "Android pak pages");
    void RequireRejection(string reason, WorldPageClosure? expected)
    {
        try { AndroidAssetPayloadInspector.Inspect(mobileRoot.FullName, AssetPackagingMode.XEnginePak, [id], expected); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Unexpected Android payload accepted: " + reason);
    }
    RequireRejection("pages without writer", null);
    string pagePath = Path.Combine(content.FullName, source[0].Path);
    string strayPath = Path.Combine(content.FullName, $"WorldPages/{Guid.NewGuid():N}.bin");
    File.Copy(pagePath, strayPath);
    RequireRejection("unreferenced page", pages);
    File.Delete(strayPath);
    byte[] saved = File.ReadAllBytes(pagePath);
    File.Delete(pagePath);
    RequireRejection("missing page", pages);
    File.WriteAllBytes(pagePath, saved[..^1]);
    RequireRejection("truncated page", pages);
    saved[0] ^= 0xff;
    File.WriteAllBytes(pagePath, saved);
    RequireRejection("same-size corruption", pages);
    saved[0] ^= 0xff;
    File.WriteAllBytes(pagePath, saved);
    File.Delete(pakPath);
    Check(AndroidAssetPayloadInspector.Inspect(mobileRoot.FullName, AssetPackagingMode.AssetBundle, [], pages)
        .IsExactClosure, "WorldPages mistaken for an AssetBundle package");
    Console.WriteLine("PASS handheld page closure, deduplication, missing, unreferenced, truncated and corrupted files");

    var resources = new Dictionary<string, byte[]>();
    for (int i = 0; i < raw.Length; i++)
        resources["/mobile/Content/" + source[i].Path] = File.ReadAllBytes(Path.Join(temp.FullName, source[i].Path));
    using var delayed = new DelayedHttp(resources);
    using var client = new HttpClient(delayed) { BaseAddress = new Uri("https://test.invalid/mobile/") };
    using var http = new HttpAssetStreamProvider(client, "Content/");
    using var read = new BinaryReader(new MemoryStream(cooked));
    var directory = Serializer.Deserialize<TextAsset>(EchoObject.ReadFromBinary(read))!.Bytes;
    var remote = new WorldPageArchive(directory, http);
    var budget = new WorldRenderBudget(size, size, 2 * size, size, 1, 32, GiQuality.High, 1, 1, 0);
    using var cache = new WorldPageCache(budget);
    Check(delayed.Requests == 0 && cache.Stats.ResidentPages == 0, "Eager fetch");
    for (int i = 0; i < 100; i++)
        Check(!cache.TryGet(remote, 0, WorldPageKind.Geometry, out _, 1), "Synchronous miss");
    Check(!cache.TryGet(remote, 1, WorldPageKind.Texture, out _, 20), "Unexpected texture residency");
    Check(cache.Stats.Queued == 2, "Duplicate reads");
    cache.BeginFrame(budget);
    await delayed.FirstRequest.Task.WaitAsync(TimeSpan.FromSeconds(5));
    Check(delayed.Requests == 1 && delayed.FirstRequest.Task.Result.EndsWith(source[1].Path), "Wrong priority or concurrency");
    for (int i = 0; i < 20; i++)
    {
        cache.BeginFrame(budget);
        Check(!cache.TryGet(remote, 0, WorldPageKind.Geometry, out _), "Blocked IO produced partial geometry");
        Check(!cache.TryGet(remote, 1, WorldPageKind.Texture, out _), "Blocked IO produced partial texture");
    }
    Check(cache.Stats.StagingBytes <= 2 * size && delayed.Requests == 1, "View pumped past the IO budget");
    delayed.Resume.TrySetResult(true);
    await StepUntil(cache, budget, () => cache.Stats.ResidentPages == 2);
    Check(cache.TryGet(remote, 0, WorldPageKind.Geometry, out var first) && first.Span.SequenceEqual(raw[0]), "Missing remote bytes");
    Check(cache.Stats.TransferredBytes == size + source[1].StoredBytes && delayed.Requests == 2, "Fetched an unrequested page");
    Check(cache.TryReserveUpload(size) && !cache.TryReserveUpload(1), "Unbounded uploads");
    for (int i = 0; i < 10; i++)
    {
        cache.TryGet(remote, 2, WorldPageKind.Geometry, out _);
        cache.TryGet(remote, 0, WorldPageKind.Geometry, out _);
        cache.BeginFrame(budget);
        Check(cache.Stats.Reading == 0 && delayed.Requests == 2, "Repeated reads into a full pinned cache");
    }
    Check(cache.TryReserveUpload(size), "Upload quota did not reset");
    cache.TryGet(remote, 2, WorldPageKind.Geometry, out _);
    await StepUntil(cache, budget, () => cache.Stats.Evictions == 1);
    Check(cache.TryGet(remote, 2, WorldPageKind.Geometry, out var second) && second.Span.SequenceEqual(raw[2]), "LRU replacement failed");
    Check(cache.Stats.GeometryBytes == size && cache.Stats.TextureBytes == size, "Residency crossed pool limits");

    resources["/mobile/Content/" + source[0].Path][0] ^= 1;
    cache.TryGet(remote, 0, WorldPageKind.Geometry, out _);
    await StepUntil(cache, budget, () => cache.Stats.Failures == 1);
    Check(cache.LastError?.Contains("Corrupt world page") == true, "Missing integrity diagnostic");
    int count = delayed.Requests;
    for (int i = 0; i < 5; i++)
    {
        cache.TryGet(remote, 0, WorldPageKind.Geometry, out _);
        cache.BeginFrame(budget);
    }
    Check(count == delayed.Requests && cache.Stats.GeometryBytes == size, "Failure storm or lost fallback");
    resources["/mobile/Content/" + source[0].Path][0] ^= 1;
    for (int i = 0; i < 120; i++) cache.BeginFrame(budget);
    cache.TryGet(remote, 0, WorldPageKind.Geometry, out _);
    await StepUntil(cache, budget, () => cache.Stats.CompletedReads == 4);

    var route = Encoding.UTF8.GetBytes("{\"files\":{\"" + source[1].Path + "\":{\"subpackage\":\"south\",\"path\":\"south/detail.bin\"}}}");
    int mounted = 0, opens = 0;
    byte[]? FileReader(string name)
    {
        if (name.EndsWith("subpackage-map.json")) return route;
        if (name != "south/detail.bin" || mounted == 0) return null;
        opens++;
        return resources["/mobile/Content/" + source[1].Path];
    }
    using IAssetStreamProvider mini = new MiniGamePackageFileProvider(FileReader, subpackageLoader: (name, _) =>
    {
        mounted++;
        return XTask.FromResult(name == "south");
    });
    var miniArchive = new WorldPageArchive(directory, mini);
    for (int i = 0; i < 2; i++)
        Check((await miniArchive.ReadAsync(1)).AsSpan().SequenceEqual(raw[1]), "Mini-game interface routing");
    Check(mounted == 1 && opens == 2, "Mini-game held an unbounded second page cache");

    Console.WriteLine($"PASS startup {original.Length} -> {cooked.Length} bytes. Loose, pak, inline, delayed HTTP and mini-game VFS");
    Console.WriteLine($"PASS eviction, duplicate suppression, priority, upload quota, corruption and recovery. {cache.Stats}");
}
finally
{
    AssetDatabase.Current = null;
    if (temp.Parent?.FullName != new DirectoryInfo(Path.GetTempPath()).FullName.TrimEnd(Path.DirectorySeparatorChar)
        || !temp.Name.StartsWith("xe-world-", StringComparison.Ordinal))
        throw new InvalidOperationException("Unexpected temporary directory");
    temp.Delete(recursive: true);
}

sealed class DelayedHttp(Dictionary<string, byte[]> files) : HttpMessageHandler
{
    public int Requests;
    public readonly TaskCompletionSource<string> FirstRequest = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public readonly TaskCompletionSource<bool> Resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        Interlocked.Increment(ref Requests);
        string path = request.RequestUri!.AbsolutePath;
        FirstRequest.TrySetResult(path);
        await Resume.Task.WaitAsync(token);
        if (!files.TryGetValue(path, out byte[]? data)) return new HttpResponseMessage(HttpStatusCode.NotFound);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
    }
}