#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_addressable_updates.cs
// Issue #70. Exercise the real build pipeline and runtime with a local download backend.
using XEngine.Async;
using XEngine.Editor;
using XEngine.Editor.AssetBundles.Builder;
using XEngine.Editor.AssetBundles.Collector;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Packages;
using XEngine.Runtime.AssetBundles;
using XEngine.Runtime.Resources;
using Catalog = XEngine.Runtime.AssetBundles.PackageManifest;

const string Address = "ui/welcome";
const string Package = "live";
const string Endpoint = "https://content.example.invalid/";
XTaskLoopHelper.Initialize(Environment.CurrentManagedThreadId);
EditorAssetBackend? db = null;
var root = Directory.CreateTempSubdirectory("xengine-addressable-");
try
{
    string builtin = Path.Combine(root.FullName, "v1", Package);
    string cache = Path.Combine(root.FullName, "cache");
    string packageCache = Path.Combine(cache, Package);
    string marker = Path.Combine(packageCache, "active");
    Guid id = BuildReleases();
    XAssets.Initialize();
    var remote = new DefaultRemoteService(Endpoint);
    string VersionFile() => Path.Combine(root.FullName, PackageFileNames.VersionFile(Package));
    string ManifestFile(string version) => Path.Combine(root.FullName, version, Package,
        PackageFileNames.ManifestFile(Package, version));
    // Pin known catalogs independently of the transport. Malformed fixtures below are
    // deliberately trusted so they also exercise the runtime's structural checks.
    var trusted = new Dictionary<string, byte[]>();
    foreach (string version in new[] { "v2", "v3" })
        trusted.Add(version, File.ReadAllBytes(ManifestFile(version)));
    AddressablePackage Create(TimeSpan? timeout = null) => new(Package, builtin, cache, AssetBundlePlatform.Any,
        (version, bytes) => trusted.TryGetValue(version, out var known) && bytes.Span.SequenceEqual(known))
        { ProbeAddress = Address, UpdateTimeout = timeout ?? TimeSpan.FromSeconds(30) };

    using (var live = Create())
    {
        live.RestoreLastGoodAsync().GetAwaiter().GetResult();
        var baseline = live.Active;
        Check(baseline.PackageVersion == "v1" && baseline.GetAssetInfo("UI/Welcome")?.AssetGuid == id, "Wrong address or GUID");
        Check(!baseline.IsLocationValid("welcome") && baseline.GetAssetInfo("ui/removed") == null,
            "A missing key resolved implicitly");
        Check(baseline.GetAssetInfos("startup").Count == 2 && baseline.GetAssetInfos("copy").Count == 2,
            "Group or collector tags missing");

        AddressableCatalog Fetch(IDownloadBackend cdn) =>
            live.FetchCatalogAsync(remote, cdn).GetAwaiter().GetResult() ?? throw new Exception("Expected a catalog");
        void Prepare(AddressableCatalog catalog) => live.PrepareUpdateAsync(catalog).GetAwaiter().GetResult();
        var source = new LocalCdn(root.FullName, Fault.None);
        Expect<InvalidDataException>(() => Fetch(new LocalCdn(root.FullName, Fault.Manifest)));
        File.WriteAllText(VersionFile(), "../outside");
        Expect<InvalidDataException>(() => Fetch(source));
        File.WriteAllText(VersionFile(), "v2");
        byte[] valid = trusted["v2"];
        var malformed = (byte[])valid.Clone();
        // The first string length after magic and version cannot exceed the entire manifest.
        malformed[5] = malformed[6] = 0xff;
        malformed[7] = 0x7f;
        File.WriteAllBytes(ManifestFile("v2"), trusted["v2"] = malformed);
        Expect<InvalidDataException>(() => Fetch(source));
        foreach (var mutate in new Action<Catalog>[]
        {
            m => m.AssetList[1].Address = m.AssetList[0].Address.ToUpperInvariant(),
            m => m.AssetList[1].AssetGuid = m.AssetList[0].AssetGuid,
            m => m.BundleList[0].FileName = "../outside.bundle",
            m => m.BundleList[0].DependentBundleIds = [m.BundleList.Count],
            m => m.BuildTarget = AssetBundlePlatform.Windows,
            m => m.PackageVersion = "v1",
            m => m.PackageName = "other",
            m => m.AssetList.Clear()
        })
        {
            var manifest = PackageManifestSerializer.Deserialize(valid)!;
            mutate(manifest);
            trusted["v2"] = PackageManifestSerializer.Serialize(manifest);
            File.WriteAllBytes(ManifestFile("v2"), trusted["v2"]);
            Expect<InvalidDataException>(() => Fetch(source));
        }
        File.WriteAllBytes(ManifestFile("v2"), trusted["v2"] = valid);
        Check(source.BundleRequests == 0, "Invalid catalog reached the downloader");

        // The regular frame-driven downloader must also drain failures with no successful response.
        var item = new DownloadItem { Bundle = PackageManifestSerializer.Deserialize(valid)!.BundleList[0], FileName = "unused.bundle" };
        foreach (IRemoteService service in new IRemoteService[] { remote, new UnavailableChannel() })
        {
            var downloader = new ResourceDownloader(new LocalCdn(root.FullName, Fault.Timeout), service,
                new SandboxBundleStore(root.FullName, AssetBundlePlatform.Any), [item]);
            AsyncOperationSystem.StartOperation(downloader);
            Pump(() => downloader.IsDone);
            Check(downloader.Status == EOperationStatus.Failed && downloader.FailedCount == 1,
                "A failed transfer retained its scheduler slot");
        }

        using (var old = baseline.LoadAssetAsync<TextAsset>(Address))
        {
            Pump(() => old.IsDone);
            Check(Text(old) == "v1", "Offline load failed");
            Expect<IOException>(() => Prepare(Fetch(new LocalCdn(root.FullName, Fault.Interrupted))));
            Expect<InvalidDataException>(() => Prepare(Fetch(new LocalCdn(root.FullName, Fault.Corrupt))));
            Expect<OperationCanceledException>(() => Prepare(Fetch(new LocalCdn(root.FullName, Fault.Timeout))));
            using var cancel = new CancellationTokenSource();
            var waiting = new LocalCdn(root.FullName, Fault.Wait);
            var pending = live.PrepareUpdateAsync(Fetch(waiting), cancellation: cancel.Token);
            Check(waiting.Started.Task.Wait(5000), "Transfer did not start");
            Expect<InvalidOperationException>(live.CommitUpdate);
            cancel.Cancel();
            Expect<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult());
            Check(waiting.Stopped && Directory.GetDirectories(packageCache).Length == 0, "Writer or staging directory leaked");
            Check(live.Active == baseline && Text(old) == "v1", "Failure invalidated v1");
            using (var fresh = live.Active.LoadAssetSync<TextAsset>(id))
                Check(Text(fresh) == "v1", "Failed update leaked into new requests");

            var v2 = Fetch(source);
            Check(v2.Version == "v2" && v2.BundleCount == 2, "Unexpected candidate");
            Prepare(v2);
            Check(source.BundleRequests == 1 && live.Active == baseline, "Delta or staging failure");
            Expect<InvalidOperationException>(() => Task.Run(live.CommitUpdate).GetAwaiter().GetResult());
            live.DiscardUpdate();
            Expect<InvalidOperationException>(live.CommitUpdate);
            Check(Directory.GetDirectories(packageCache).Length == 0, "Discard leaked staging data");
            Prepare(v2);
            Directory.CreateDirectory(marker + ".tmp");
            try { live.CommitUpdate(); throw new Exception("Commit succeeded with an unwritable pointer"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            Directory.Delete(marker + ".tmp");
            Check(live.Active == baseline, "Failed commit changed the route");

            using var inFlight = baseline.LoadAssetAsync<TextAsset>("common/welcome");
            live.CommitUpdate();
            Expect<ObjectDisposedException>(() => baseline.LoadAssetAsync<TextAsset>(id));
            Pump(() => inFlight.IsDone);
            Check(Text(inFlight) == "unchanged" && Text(old) == "v1", "Old handles lost during commit");
            Expect<InvalidOperationException>(() => Prepare(v2));
            Check(live.FetchCatalogAsync(remote, source).GetAwaiter().GetResult() == null &&
                source.BundleRequests == 2, "Repeated update downloaded content again");
            using var current = live.Active.LoadAssetSync<TextAsset>(id);
            Check(Text(current) == "v2", "GUID did not resolve to new content");
        }
        Check(!baseline.IsInitialized, "Old package was not released after its last handle");

        // Change only Common. The v2 UI bundle must survive in v3 without another request.
        File.WriteAllText(VersionFile(), "v3");
        var second = live.Active;
        second.LoadAssetAsync<TextAsset>(Address).Release();
        Prepare(Fetch(source));
        live.CommitUpdate();
        Pump(() => !second.IsInitialized);
        Check(source.BundleRequests == 3, "Did not reuse the previous sandbox");
    }

    XAssets.Shutdown();
    XAssets.Initialize();
    string[] slots = File.ReadAllLines(marker);
    void Restart(string version, string message, string common)
    {
        using var live = Create();
        live.RestoreLastGoodAsync().GetAwaiter().GetResult();
        Check(live.Active.PackageVersion == version, "Wrong offline release");
        using var ui = live.Active.LoadAssetSync<TextAsset>(Address);
        using var shared = live.Active.LoadAssetSync<TextAsset>("common/welcome");
        Check(Text(ui) == message && Text(shared) == common, "Offline content is inconsistent");
    }
    Restart("v3", "v2", "v3");
    File.WriteAllLines(marker, ["../invalid", slots[1]]);
    Restart("v2", "v2", "unchanged");
    Check(File.ReadAllLines(marker)[0] == slots[1], "Invalid active path suppressed a valid predecessor");
    File.WriteAllLines(marker, slots);
    LocalCdn.Corrupt(Directory.GetFiles(Path.Combine(packageCache, slots[0]), "*.bundle")[0]);
    Restart("v2", "v2", "unchanged");
    Check(File.ReadAllLines(marker)[0] == slots[1], "Failed to repair previous pointer");
    LocalCdn.Corrupt(Path.Combine(packageCache, slots[1], PackageFileNames.ManifestFile(Package, "v2")));
    Restart("v1", "v1", "unchanged");
    Check(File.ReadAllLines(marker)[0] == "builtin", "Failed to repair baseline pointer");
    using (var live = Create(TimeSpan.FromSeconds(1)))
    {
        live.RestoreLastGoodAsync().GetAwaiter().GetResult();
        live.CollectUnused();
        var waiting = new LocalCdn(root.FullName, Fault.Wait);
        var next = live.FetchCatalogAsync(remote, waiting).GetAwaiter().GetResult()!;
        Expect<OperationCanceledException>(() => live.PrepareUpdateAsync(next).GetAwaiter().GetResult());
        Check(waiting.Stopped && Directory.GetDirectories(packageCache).Length == 0, "Timeout leaked staging data");
    }

    using (var live = Create())
    {
        live.RestoreLastGoodAsync().GetAwaiter().GetResult();
        var source = new LocalCdn(root.FullName, Fault.None);
        void Publish(string version)
        {
            File.WriteAllText(VersionFile(), version);
            var next = live.FetchCatalogAsync(remote, source).GetAwaiter().GetResult()!;
            live.PrepareUpdateAsync(next).GetAwaiter().GetResult();
            live.CollectUnused();
            live.CommitUpdate();
        }
        Publish("v2");
        string pinned = Path.Combine(packageCache, File.ReadAllLines(marker)[0]);
        using (var first = live.Active.LoadAssetSync<TextAsset>(id))
        {
            Publish("v3");
            Publish("v2");
            live.CollectUnused();
            Check(Directory.Exists(pinned) && Text(first) == "v2", "Collected a version with a live handle");
        }
        live.CollectUnused();
        Check(!Directory.Exists(pinned) && Directory.GetDirectories(packageCache).Length == 2, "Wrong retention set");
        using var last = live.Active.LoadAssetAsync<TextAsset>(id);
        live.Dispose();
        Expect<IOException>(() => Create().Dispose());
        Pump(() => last.IsDone);
        Check(Text(last) == "v2", "Dispose interrupted an outstanding load");
    }
    Restart("v2", "v2", "unchanged");
    Console.WriteLine("PASS address, GUID, tags, catalog rejection, delta, cancellation, commit, handles, retention, v3 -> v2 -> v1 recovery");

    Guid BuildReleases()
    {
        var project = Project.Create(root.FullName, "Demo");
        string Source(string folder) => Path.Combine(Directory.CreateDirectory(
            Path.Combine(project.RootPath, "Assets", "Live", folder)).FullName, "Welcome.bytes");
        File.WriteAllText(Source("UI"), "v1");
        File.WriteAllText(Source("Common"), "unchanged");
        PackageManager.RefreshMounts(project);
        project.SetActive(addToRecent: false);
        db = new EditorAssetBackend(project);
        db.Initialize();
        Guid guid = db.GetEntry("Live/UI/Welcome.bytes")!.Guid;
        var collector = new AssetBundleCollector
        {
            CollectPath = "Assets/Live", AddressRule = CollectorAddressRule.ByFileName,
            PackRule = CollectorPackRule.PackSeparately, Tags = ["copy"]
        };
        var config = new AssetBundleCollectorPackage
        {
            PackageName = Package, EnableAddressable = true, LocationToLower = true,
            Groups = [new() { GroupName = "Boot", Tags = ["startup"], Collectors = [collector] }]
        };
        Check(AssetBundleBuilder.CollectBuildCollection(config).AddressErrors.Count == 1, "Missed duplicate Welcome");
        collector.AddressRule = CollectorAddressRule.ByPath;
        void Build(string version) => AssetBundleBuilder.Build(config, new()
        {
            OutputRoot = Path.Combine(root.FullName, version), Version = version
        });
        Build("v1");
        File.WriteAllText(Source("UI"), "v2");
        db.Reimport(guid);
        Build("v2");
        File.WriteAllText(Source("Common"), "v3");
        db.Reimport(db.GetEntry("Live/Common/Welcome.bytes")!.Guid);
        Build("v3");
        string pointer = PackageFileNames.VersionFile(Package);
        File.Copy(Path.Combine(root.FullName, "v2", Package, pointer), Path.Combine(root.FullName, pointer));
        return guid;
    }
}
finally
{
    XAssets.Shutdown();
    db?.Dispose();
    Project.CloseCurrent();
    root.Delete(recursive: true);
}

static void Check(bool ok, string message)
{
    if (!ok) throw new InvalidOperationException(message);
}

static void Expect<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new Exception($"Expected {typeof(T).Name}");
}

static string Text(AssetHandle handle) =>
    handle.GetAssetObject<TextAsset>() is { IsDisposed: false } text ? text.Text
        : throw new Exception(handle.Error ?? "Missing or disposed TextAsset");

static void Pump(Func<bool> done) =>
    Check(SpinWait.SpinUntil(() => { XAssets.Tick(); return done(); }, 10000), "XAssets timed out");

sealed class UnavailableChannel : IRemoteService
{
    public IReadOnlyList<string> GetRemoteUrls(string fileName) => throw new IOException("Unavailable channel");
}

enum Fault { None, Manifest, Interrupted, Corrupt, Timeout, Wait }

sealed class LocalCdn(string root, Fault fault) : IDownloadBackend
{
    private int _requests;
    public int BundleRequests => _requests;
    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool Stopped { get; private set; }

    public async Task DownloadAsync(string url, string localFilePath, IProgress<DownloadProgress>? progress,
        CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        string file = Uri.UnescapeDataString(new Uri(url).AbsolutePath.TrimStart('/'));
        if (file.EndsWith(".bundle"))
        {
            Interlocked.Increment(ref _requests);
            if (fault == Fault.Timeout) throw new OperationCanceledException();
            if (fault == Fault.Wait)
            {
                Started.TrySetResult();
                try { await Task.Delay(10000, cancellation); }
                finally { Stopped = true; }
            }
        }
        if (fault == Fault.Manifest && file.EndsWith(".bytes"))
            File.WriteAllText(localFilePath, "bad");
        else if (fault == Fault.Interrupted && file.EndsWith(".bundle"))
        {
            File.WriteAllText(localFilePath + ".part", "partial");
            throw new IOException("interrupted");
        }
        else
        {
            File.Copy(Path.Combine(root, file), localFilePath);
            if (fault == Fault.Corrupt && file.EndsWith(".bundle")) Corrupt(localFilePath);
        }
    }

    public static void Corrupt(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        bytes[^1] ^= 1;
        File.WriteAllBytes(path, bytes);
    }
}
