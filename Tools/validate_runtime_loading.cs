#!/usr/bin/env dotnet
#:project ../XEngine.Runtime/XEngine.Runtime.csproj
#:property AssemblyName=XEngine.Runtime.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_runtime_loading.cs
using System.Buffers.Binary;
using System.IO.Compression;
using XEngine.Async;
using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Runtime.AssetBundles;
using XEngine.Runtime.AssetStreaming;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Runtime.UI;
using XEngine.Vector;

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static void CheckAwaitedAssets()
{
    int main = Environment.CurrentManagedThreadId;
    XTaskLoopHelper.Initialize(main);
    void Pump(Func<bool> done)
    {
        Check(SpinWait.SpinUntil(() =>
        {
            XTaskLoopHelper.Tick(FrameTiming.Update);
            return done();
        }, 5000), "asset continuation timed out");
    }

    Guid held = Guid.NewGuid(), speculative = Guid.NewGuid(), requested = Guid.NewGuid();
    using var loading = new ManualResetEventSlim();
    using var release = new ManualResetEventSlim();
    var order = new System.Collections.Concurrent.ConcurrentQueue<Guid>();
    var backend = new ConcurrentBackend(id =>
    {
        Check(Environment.CurrentManagedThreadId != main, "asset I/O on main thread");
        order.Enqueue(id);
        if (id != held) return;
        loading.Set();
        if (!release.Wait(5000)) throw new TimeoutException();
    });
    AssetDatabase.Current = backend;
    try
    {
        AssetLoader.Request(held);
        Check(loading.Wait(3000), "asset worker did not start");
        AssetLoader.Request(speculative);
        AssetLoader.Request(requested);
        using var cancel = new CancellationTokenSource();
        var canceled = AssetDatabase.LoadAsync<EngineObject>(requested, cancel.Token);
        var pending = AssetDatabase.LoadAsync(new AssetRef<EngineObject>(requested));
        Check(!pending.IsCompleted, "load must yield while worker is busy");
        cancel.Cancel();
        Pump(() => canceled.IsCompleted);
        try { canceled.GetAwaiter().GetResult(); throw new Exception("ignored cancellation"); }
        catch (OperationCanceledException) { }
        Guid independent = Guid.NewGuid();
        var fast = AssetDatabase.LoadAsync<EngineObject>(independent);
        Pump(() => fast.IsCompleted);
        Check(fast.GetAwaiter().GetResult().AssetID == independent && !pending.IsCompleted,
            "new demand bypasses active background work");
        release.Set();
        Pump(() => pending.IsCompleted && !AssetLoader.IsPending(speculative));
        var item = pending.GetAwaiter().GetResult();
        Check(order.SequenceEqual(new[] { held, independent, requested, speculative }), "promote once before prefetch");
        var hit = AssetDatabase.LoadAsync<EngineObject>(requested);
        Check(hit.IsCompleted && ReferenceEquals(hit.GetAwaiter().GetResult(), item), "same cached asset");
        try { AssetDatabase.LoadAsync<PrefabAsset>(requested).GetAwaiter().GetResult(); throw new Exception("wrong asset type"); }
        catch (InvalidDataException) { }

        async XTask<int> Decode(bool fail)
        {
            try
            {
                return await AssetDatabase.DecodeAsync(fail, static error =>
                    error ? throw new FormatException() : Environment.CurrentManagedThreadId);
            }
            finally { Check(Environment.CurrentManagedThreadId == main, "resume on main thread"); }
        }
        var success = Decode(false);
        Pump(() => success.IsCompleted);
        Check(success.GetAwaiter().GetResult() != main, "decode must run off main thread");
        var failure = Decode(true);
        Pump(() => failure.IsCompleted);
        try { failure.GetAwaiter().GetResult(); throw new Exception("decoder failure lost"); }
        catch (FormatException) { }
        Console.WriteLine("Awaited asset priority, sharing, cancellation, decoding and main-thread completion passed.");
    }
    finally
    {
        release.Set();
        AssetLoader.Stop();
        AssetDatabase.Current = null;
    }
}

static void CheckLoadingThreads()
{
    var original = Application.RuntimePlatform;
    int main = Environment.CurrentManagedThreadId;
    void Apply(ApplicationRuntimePlatform target, bool? workers)
    {
        Application.ConfigureRuntimePlatform(target);
        var settings = EchoObject.NewCompound();
        settings["AsyncAssetLoading"] = new EchoObject(true);
        if (workers.HasValue) settings["MobileBackgroundLoading"] = new EchoObject(workers.Value);
        byte[] yaml = System.Text.Encoding.UTF8.GetBytes(settings.WriteToYaml());
        using var provider = new CallbackAssetStreamProvider("settings",
            path => path == "Settings/Assets.yaml" ? new MemoryStream(yaml) : null, (_, _) => []);
        PlayerSettingsLoader.ApplyAssetConfig(provider);
    }

    try
    {
        Apply(ApplicationRuntimePlatform.Browser, true);
        Check(!AssetLoader.UsesBackgroundThread, "Web must ignore the mobile worker flag");
        Apply(ApplicationRuntimePlatform.MacOS, false);
        Check(AssetLoader.UsesBackgroundThread, "mobile switch must not affect desktop");
        foreach (var platform in new[] { ApplicationRuntimePlatform.iOS, ApplicationRuntimePlatform.HarmonyOS,
            ApplicationRuntimePlatform.Android })
        {
            Apply(platform, false);
            Check(!AssetLoader.UsesBackgroundThread && AssetLoadingConfig.AsyncEnabled, "async without workers");
            Apply(platform, null);
            Check(AssetLoader.UsesBackgroundThread, "legacy mobile settings must retain workers");
        }

        Apply(ApplicationRuntimePlatform.Android, false);
        var reads = new List<Guid>();
        AssetDatabase.Current = new ConcurrentBackend(id =>
        {
            Check(Environment.CurrentManagedThreadId == main, "asset left the game thread");
            reads.Add(id);
        });
        Guid first = Guid.NewGuid(), demand = Guid.NewGuid(), blocking = Guid.NewGuid();
        AssetLoader.Request(first);
        var pending = AssetDatabase.LoadAsync<EngineObject>(demand);
        Check(!pending.IsCompleted && reads.Count == 0, "single-thread request must yield");
        AssetLoader.Tick(0);
        XTaskLoopHelper.Tick(FrameTiming.Update);
        Check(pending.IsCompleted && pending.GetAwaiter().GetResult().AssetID == demand &&
            reads.Count == 1 && AssetLoader.IsPending(first), "one prioritized request in the frame budget");
        AssetLoader.Request(blocking);
        Check(AssetLoader.LoadBlocking(blocking)?.AssetID == blocking, "blocking join on game thread");
        AssetLoader.Tick();
        Check(reads.Count == 3 && reads[2] == first && !AssetLoader.IsPending(blocking), "no duplicate load");
        var decode = AssetDatabase.DecodeAsync(0, static _ => Environment.CurrentManagedThreadId);
        Check(decode.IsCompleted && decode.GetAwaiter().GetResult() == main, "inline decode");
        int reader = 0;
        var scene = AssetBackendBase.RunSceneReader(() => { reader = Environment.CurrentManagedThreadId; return null; });
        Check(scene.IsCompletedSuccessfully && reader == main, "inline scene read");
        Console.WriteLine("Web and mobile loading policy, frame budget, blocking joins and inline decoding passed.");
    }
    finally
    {
        AssetLoader.Stop();
        AssetDatabase.Current = null;
        Apply(original, true);
    }
}

static void CheckAsyncInstantiation(TestBackend backend)
{
    static async Task<GameObject[]> AwaitCopies(AsyncInstantiateOperation<GameObject> operation) => await operation;

    var target = new Scene();
    var parent = new GameObject("mount");
    parent.Transform.LocalPosition = new Float3(20, 0, 0);
    target.Add(parent);
    var template = new GameObject("source");
    var child = new GameObject("nested");
    child.SetParent(template, false);
    var component = template.AddComponent<SceneLink>();
    component.Target = child;
    component.External = parent;
    var parameters = new InstantiateParameters { parent = parent.Transform, scene = new Scene() };
    Float3[] positions = [new(1, 2, 3), new(4, 5, 6)];
    Quaternion[] rotations = [Quaternion.Identity];
    AsyncInstantiateOperation<GameObject> batch = GameObject.InstantiateAsync(template, 3, positions, rotations, parameters);
    batch.allowSceneActivation = false;
    positions[0] = default;
    template.Name = "changed";
    int callbacks = 0;
    batch.completed += _ => callbacks++;
    var awaited = AwaitCopies(batch);
    Check(!awaited.IsCompleted, "await yields before construction");
    int ticks = 0;
    while (!batch.IsWaitingForSceneActivation() && ++ticks < 80)
    {
        AsyncInstantiateOperation.Tick();
        if (batch.Error != null) throw batch.Error;
        Check(!batch.isDone && batch.Result == null && parent.Children.Count == 0, "inactive instance leaked");
    }
    Check(ticks is > 5 and < 80 && batch.progress == .9f, "hierarchy yields and holds");
    batch.allowSceneActivation = true;
    while (!batch.isDone && ++ticks < 90) AsyncInstantiateOperation.Tick();
    Check(batch.isDone && callbacks == 1 && batch.progress == 1, "batch completes once");
    Check(awaited.IsCompletedSuccessfully, "await completed on integration frame");
    GameObject[] instances = awaited.Result;
    Check(instances.Length == 3 && ReferenceEquals(instances, batch.Result), "typed result array");
    for (int i = 0; i < instances.Length; i++)
    {
        var go = instances[i];
        Check(ReferenceEquals(go.Parent, parent) && ReferenceEquals(go.Scene, target) && go.Name == "source", "captured hierarchy");
        Check(ReferenceEquals(go.GetComponent<SceneLink>()!.External, parent), "external scene references are not cloned");
        Check(go.Transform.Position.X == (i == 1 ? 24 : 21), "independent cyclic poses");
        Check(go.Identifier != template.Identifier && ReferenceEquals(go.GetComponent<SceneLink>()!.Target, go.Children.Single()),
            "unique clone with internal references");
    }
    var typed = EngineObject.InstantiateAsync(component, parent.Transform, new Float3(7, 0, 0), Quaternion.Identity);
    typed.WaitForCompletion();
    SceneLink copy = typed.GetAwaiter().GetResult()[0];
    Check(copy.GameObject.Transform.Position.X == 7 && ReferenceEquals(copy.Target, copy.GameObject.Children[0]), "component result and world pose");

    using var cts = new CancellationTokenSource();
    var canceled = GameObject.InstantiateAsync(template, 2, parameters, cts.Token);
    while (parent.Children.Count == 4 && !canceled.isDone && ++ticks < 140) AsyncInstantiateOperation.Tick();
    Check(parent.Children.Count == 5 && !canceled.isDone, "one integration per step");
    cts.Cancel();
    AsyncInstantiateOperation.Tick();
    Check(canceled.IsCanceled && parent.Children.Count == 4 && canceled.Result == null, "rollback partial integration");
    try { canceled.GetAwaiter().GetResult(); throw new Exception("Expected cancellation"); }
    catch (OperationCanceledException) { }

    parameters.scene.Dispose();
    component.External = null;
    var prefabId = Guid.NewGuid();
    var prefab = new PrefabAsset { AssetID = prefabId, GameObjectData = Serializer.Serialize(typeof(GameObject), template) };
    var op = prefab.InstantiateAsync(2, parameters);
    op.WaitForCompletion();
    var clones = op.GetAwaiter().GetResult();
    Check(clones[0].SourceIdentifier == template.Identifier && clones[0].Identifier != clones[1].Identifier
        && clones[0].Children[0].SourceIdentifier == child.Identifier && clones[0].PrefabAssetId == prefabId,
        "prefab provenance and unique identity");
    backend.Prefab = prefab;
    var streamed = EngineObject.InstantiateAsync(new AssetRef<PrefabAsset>(prefabId), parameters: parameters);
    Check(backend.Loading.Wait(3000) && backend.ReaderThread != Environment.CurrentManagedThreadId, "prefab read uses worker");
    AsyncInstantiateOperation.Tick();
    Check(!streamed.isDone, "waiting for prefab IO must yield");
    backend.Release.Set();
    Check(SpinWait.SpinUntil(() => !AssetLoader.IsPending(prefabId), 3000), "prefab IO finishes");
    for (int i = 0; i < 30 && !streamed.isDone; i++) AsyncInstantiateOperation.Tick();
    Check(streamed.isDone && ReferenceEquals(streamed.GetAwaiter().GetResult()[0].Parent, parent), "streamed prefab activation");
    var first = EngineObject.InstantiateAsync(template, parameters);
    var second = EngineObject.InstantiateAsync(template, new InstantiateParameters
        { parent = parent.Transform, originalImmutable = true });
    second.priority = 10;
    first.allowSceneActivation = false;
    int canceledCallbacks = 0;
    first.completed += _ => canceledCallbacks++;
    for (int i = 0; i < 40 && !second.isDone; i++) AsyncInstantiateOperation.Tick();
    Check(second.isDone && !first.isDone && second.Error == null, "held batch does not block another operation");
    first.Cancel();
    first.Cancel();
    Check(canceledCallbacks == 1 && first.IsCanceled, "cancel completes exactly once");
    var abandoned = EngineObject.InstantiateAsync(template, parameters);
    AsyncInstantiateOperation.Tick();
    target.Dispose();
    AsyncInstantiateOperation.Tick();
    Check(abandoned.IsCanceled, "disposed target cancels staged objects");
    template.Dispose();
    Console.WriteLine("Async instance hierarchy, activation, poses, references, component results, cancellation and prefab streaming passed.");
}

static void CheckScheduler()
{
    var original = AsyncOperationSystem.MaxTimeSlice;
    try
    {
        AsyncOperationSystem.MaxTimeSlice = TimeSpan.Zero;
        var first = new TestOperation(2) { Priority = 1 };
        var second = new TestOperation(1);
        AsyncOperationSystem.StartOperation(second);
        AsyncOperationSystem.StartOperation(first);
        AsyncOperationSystem.StartOperation(first);
        XAssets.Tick();
        Check(AsyncOperationSystem.IsBusy && first.Steps == 1 && second.Steps == 0 &&
            AsyncOperationSystem.ActiveCount == 2, "slice, priority and duplicate scheduling");
        XAssets.Tick();
        Check(!first.IsDone && second.IsDone, "resume with unvisited operations");
        first.WaitForCompletion();
        Check(first.Steps == 2 && first.Status == EOperationStatus.Succeeded, "sync completion under a tight budget");
        XAssets.Tick();
        Check(AsyncOperationSystem.ActiveCount == 0 && !AsyncOperationSystem.IsBusy, "idle scheduler");
    }
    finally { AsyncOperationSystem.MaxTimeSlice = original; AsyncOperationSystem.Clear(); }

    Check(SceneLoadOperation.ConstructionBudget(0, 60) == 8 &&
        SceneLoadOperation.ConstructionBudget(0, 120) < 6 &&
        SceneLoadOperation.ConstructionBudget(8, 60) < 4 &&
        SceneLoadOperation.ConstructionBudget(20, 0) == 0, "scene budget adapts to frame pressure");
    Console.WriteLine("Scheduler, priority, sync wait and adaptive construction budget passed.");
}

static void CheckBinaryReader()
{
    var root = EchoObject.NewList();
    // Same length and first/middle/last bytes, different field names.
    foreach (string key in new[] { "abcde", "axcye", "abcde", "场景", new string('x', 150) })
    {
        var obj = EchoObject.NewCompound();
        obj.Add(key, new EchoObject(new string('界', 40)));
        obj.Add("long", new EchoObject(new string('界', 300)));
        root.ListAdd(obj);
    }
    using var bytes = new MemoryStream();
    root.WriteToBinary(new BinaryWriter(bytes));
    byte[] data = bytes.ToArray();
    using var reader = new BinaryReader(new ShortReadStream(data));
    var parsed = EchoObject.ReadFromBinary(reader);
    Check(root.Equals(parsed) && ReferenceEquals(parsed.List[1].Get("axcye")?.Parent, parsed.List[1]) &&
        parsed.List[1].ListIndex == 1, "fragmented UTF-8, key collisions, parent and list links");
    using var truncated = new BinaryReader(new MemoryStream(data[..^1]));
    try { EchoObject.ReadFromBinary(truncated); throw new Exception("Truncated string was accepted."); }
    catch (EndOfStreamException) { }
    Console.WriteLine("Binary graph, repeated fields, collisions, UTF-8 and short reads passed.");
}

static void CheckSceneDependencies(string path, Guid sceneId)
{
    var main = new BundleInfo { BundleGuid = new(1, 1), BundleName = "level", FileName = path };
    var small = new BundleInfo { BundleGuid = new(2, 2), BundleName = "small", FileSize = 10, FileName = path };
    var large = new BundleInfo { BundleGuid = new(3, 3), BundleName = "large", FileSize = 100, FileName = path };
    var manifest = new PackageManifest
    {
        BundleList = [main, small, large],
        AssetList = [new ManifestAsset { AssetGuid = sceneId, AssetPath = "Level.scene", BundleId = 0, DependentBundleIds = [1, 2] }]
    };
    manifest.BuildIndexes();
    var order = new List<BundleInfo>();
    bool release = false;
    var stream = new PayloadStream(File.ReadAllBytes(path));
    var manager = new AssetManager(manifest, info =>
    {
        order.Add(info);
        if (info == main) return new OpenBundle(info, stream);
        if (info == small) return new DelayedFailure(() => release);
        return new OpenBundle(info);
    }) { AutoUnloadBundleWhenUnused = true, BundleLoadingMaxConcurrency = 1 };
    var read = manager.ReadSceneAsync(sceneId);
    Check(SpinWait.SpinUntil(() => { XAssets.Tick(); return stream.PayloadThread != 0 && order.Count == 3; }, 5000),
        "main payload must start before last dependency completes");
    Check(!read.IsCompleted && stream.PayloadThread != Environment.CurrentManagedThreadId &&
        order.SequenceEqual([main, large, small]), "read priority and background parsing");
    release = true;
    Check(SpinWait.SpinUntil(() => { XAssets.Tick(); return read.IsCompleted; }, 5000), "dependency error timeout");
    Check(read.IsFaulted && read.Exception!.GetBaseException().Message.Contains("broken dependency"),
        "a pre-read graph cannot bypass a failed dependency");
    manager.UnloadAllAssets();

    var success = new AssetManager(manifest, static info => new OpenBundle(info)) { AutoUnloadBundleWhenUnused = true };
    using (var first = success.LoadAssetSync<Scene>(sceneId))
    using (var second = success.LoadAssetSync<Scene>(sceneId))
        Check(first.AssetObject is Scene && ReferenceEquals(first.AssetObject, second.AssetObject), "shared synchronous scene");
    success.UnloadAllAssets();
    Console.WriteLine("Scene dependency scheduling, worker read, failure barrier and sync reuse passed.");
}

static void CheckBundleReads(byte[] file)
{
    Check(Crc32Algorithm.Compute("123456789"u8) == 0xcbf43926u, "IEEE CRC-32");
    byte[] payload = new byte[32779];
    new Random(7).NextBytes(payload);
    using var fragmented = new ShortReadStream(payload);
    var fingerprint = BundleHash.Compute(fragmented, true, out uint crc);
    uint reference = Crc32Algorithm.InitialValue;
    foreach (byte b in payload) reference = Crc32Algorithm.Update(reference, b);
    Check(crc == ~reference && fingerprint == BundleHash.Compute(payload) &&
        fragmented.Position == payload.Length, "combined checksum, tails and short reads");

    int caller = Environment.CurrentManagedThreadId;
    int opened = 0;
    using var started = new ManualResetEventSlim();
    using var resume = new ManualResetEventSlim(true);
    using var released = new ManualResetEventSlim();
    byte[] bytes = file;
    bool seekable = true;
    using var provider = new CallbackAssetStreamProvider("verified stream", _ =>
    {
        opened = Environment.CurrentManagedThreadId;
        started.Set();
        if (!resume.Wait(5000)) throw new TimeoutException();
        return new TestStream(bytes, released, seekable);
    }, (_, _) => []);
    var store = new AssetStreamBundleStore(provider, "test", AssetBundlePlatform.Any);
    using var bundle = AssetBundle.LoadFromMemory(file);
    var info = new BundleInfo { BundleGuid = bundle.BundleHash, BundleName = "level",
        FileSize = file.Length, FileCrc = Crc32Algorithm.Compute(file), FileHash = BundleHash.Compute(file) };
    Check(store.RegisterCachedBundle(info, "test/level.bundle"), "register bundle");
    resume.Reset();
    var pending = store.LoadBundleAsync(info, null);
    XAssets.Tick();
    Check(started.Wait(5000) && opened != caller && !pending.IsDone, "I/O leaves the scheduler free");
    AsyncOperationSystem.Clear();
    resume.Set();
    Check(released.Wait(5000) && pending.Result == null &&
        pending.Status == EOperationStatus.Failed, "aborted worker closes its stream");
    var valid = store.LoadBundleAsync(info, null);
    valid.WaitForCompletion();
    Check(valid.Result?.IsLoaded == true, "valid stream");
    valid.Result!.UnloadBundle(true);
    seekable = false;
    var forward = store.LoadBundleAsync(info, null);
    forward.WaitForCompletion();
    Check(forward.Result?.IsLoaded == true, "forward-only provider");
    forward.Result!.UnloadBundle(true);
    info.FileSize--;
    var extra = store.LoadBundleAsync(info, null);
    extra.WaitForCompletion();
    Check(extra.Error?.Contains("byte count mismatch") == true, "reject trailing data");
    info.FileSize++;
    seekable = true;
    info.FileCrc ^= 1;
    var badCrc = store.LoadBundleAsync(info, null);
    badCrc.WaitForCompletion();
    Check(badCrc.Error?.Contains("CRC mismatch") == true, "reject CRC mismatch");
    info.FileCrc ^= 1;
    info.FileHash = default;
    var badHash = store.LoadBundleAsync(info, null);
    badHash.WaitForCompletion();
    Check(badHash.Error?.Contains("hash mismatch") == true, "reject file hash mismatch");

    bytes = [0, 0, 0, .. file];
    info.FileSize = bytes.Length;
    info.FileCrc = Crc32Algorithm.Compute(bytes);
    info.FileHash = BundleHash.Compute(bytes);
    var offset = store.LoadBundleAsync(info, new OffsetDecryptor { JunkHeaderSize = 3 });
    offset.WaitForCompletion();
    Check(offset.Result?.IsLoaded == true, "verify complete file before custom offset");
    offset.Result!.UnloadBundle(true);
    bytes = file.Select(b => (byte)(b ^ 0x5a)).ToArray();
    info.FileSize = bytes.Length;
    info.FileCrc = Crc32Algorithm.Compute(bytes);
    info.FileHash = BundleHash.Compute(bytes);
    var memory = store.LoadBundleAsync(info, new XorMemoryDecryptor { Key = [0x5a] });
    memory.WaitForCompletion();
    Check(memory.Result?.IsLoaded == true, "verify stored bytes before memory decryption");
    memory.Result!.UnloadBundle(true);
    Console.WriteLine("Background I/O, integrity checks, abort cleanup, memory and offset bundles passed.");
}

static void CheckConcurrentLoads()
{
    static Task<EngineObject?> Start(Func<EngineObject?> load) =>
        Task.Factory.StartNew(load, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    var slow = Guid.NewGuid();
    var fast = Guid.NewGuid();
    using var started = new ManualResetEventSlim();
    using var release = new ManualResetEventSlim();
    using var duplicateStarted = new ManualResetEventSlim();
    int slowCalls = 0;
    var backend = new ConcurrentBackend(id =>
    {
        if (id != slow) return;
        Interlocked.Increment(ref slowCalls);
        started.Set();
        Check(release.Wait(5000), "release blocked load");
    });
    var first = Start(() => backend.Get(slow));
    Check(started.Wait(5000), "worker entered slow load");
    var duplicate = Start(() => { duplicateStarted.Set(); return backend.Get(slow); });
    var independent = Start(() => backend.Get(fast));
    try
    {
        Check(duplicateStarted.Wait(5000) && independent.Wait(3000) && independent.Result is not null,
            "independent load must finish while another GUID is blocked");
        Check(!duplicate.IsCompleted && backend.GetCached(slow) is null, "pending load is not published");
        AssetDatabase.ForceIdle(fast);
        backend.ForceIdleSweep();
        Check(ReferenceEquals(backend.GetCached(fast), independent.Result), "eviction skips active deserialization");
    }
    finally { release.Set(); }
    Check(Task.WaitAll([first, duplicate], 5000) && first.Result is not null &&
        ReferenceEquals(first.Result, duplicate.Result) && slowCalls == 1, "same GUID shares one load");

    using var both = new Barrier(2);
    int broken = 0;
    ConcurrentBackend cyclic = null!;
    cyclic = new ConcurrentBackend(id =>
    {
        Check(AssetBackendBase.IsResolvingAsset && cyclic.Get(id) is null, "recursive request");
        Check(both.SignalAndWait(5000), "two dependency roots");
        if (cyclic.Get(id == slow ? fast : slow) is null) Interlocked.Increment(ref broken);
    });
    var left = Start(() => cyclic.Get(slow));
    var right = Start(() => cyclic.Get(fast));
    Check(Task.WaitAll([left, right], 5000) && left.Result is not null && right.Result is not null && broken == 1,
        "cyclic cross-thread dependencies must not deadlock");

    int attempts = 0;
    var retry = new ConcurrentBackend(_ => { if (++attempts == 1) throw new IOException("test failure"); });
    try { retry.Get(slow); throw new InvalidOperationException("load should fail"); }
    catch (IOException) { }
    Check(!AssetBackendBase.IsResolvingAsset && retry.Get(slow) is not null && attempts == 2, "release failed load");
    Console.WriteLine("Concurrent loading, shared results, cycle handling, cache safety and retry passed.");
}

static void CheckSharedBundle(string path)
{
    const int workers = 6;
    using var item = new BundleItem();
    using var bytes = new MemoryStream();
    using var writer = new BinaryWriter(bytes);
    Serializer.Serialize(typeof(object), item).WriteToBinary(writer);
    var manifest = new PackageManifest
    {
        BundleList = [new BundleInfo { BundleName = "shared", FileName = path }]
    };
    List<KeyValuePair<AssetBundleEntry, byte[]>> entries = [];
    for (int i = 0; i < workers; i++)
    {
        var id = Guid.NewGuid();
        string name = $"Item{i}";
        manifest.AssetList.Add(new ManifestAsset { AssetGuid = id, AssetPath = name, BundleId = 0 });
        entries.Add(new(new AssetBundleEntry(id, name, typeof(BundleItem).FullName!, 0, bytes.Length), bytes.ToArray()));
    }
    manifest.BuildIndexes();
    AssetBundleWriter.Write(path, entries, new AssetBundleBuildOptions());
    int opens = 0;
    var manager = new AssetManager(manifest, info =>
    {
        Interlocked.Increment(ref opens);
        return new OpenBundle(info);
    }) { AutoUnloadBundleWhenUnused = true };
    using var barrier = new Barrier(workers);
    var tasks = Enumerable.Range(0, workers).Select(index => Task.Factory.StartNew(() =>
    {
        Check(barrier.SignalAndWait(5000), "concurrent bundle start");
        var id = manifest.AssetList[index].AssetGuid;
        using var handle = manager.LoadAssetSync<BundleItem>(id);
        Check(handle.IsValid && handle.AssetObject is BundleItem payload &&
            payload.CreatedOn == Environment.CurrentManagedThreadId, $"deserializer thread: {handle.Error}");
        Check(barrier.SignalAndWait(5000), "shared bundle loaded");
        using var alias = manager.LoadAssetSync<BundleItem>($"Item{index}");
        Check(ReferenceEquals(alias.AssetObject, handle.AssetObject), "address and GUID share a provider");
    }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
    Check(Task.WaitAll(tasks, 10000) && opens == 1, "concurrent providers share the same bundle");
    using (var reloaded = manager.LoadAssetSync<BundleItem>("Item0"))
        Check(reloaded.IsValid && opens == 2, "last release unloads the bundle exactly once");
    manager.UnloadAllAssets();
    XAssets.Tick();
    Console.WriteLine("Concurrent package loads, owner thread, handle sharing and unload passed.");
}

static void CheckPngUploadBuffers()
{
    const int w = 259, h = 257, size = w * h * 4;
    // Feed the two decoders identical residual bytes, including all five
    // filters, wrapping arithmetic, odd strides and a split zlib stream.
    foreach (int channels in new[] { 3, 4 })
    {
        var rows = new byte[(w * channels + 1) * h];
        new Random(67).NextBytes(rows);
        for (int i = 0; i < h; i++) rows[i * (w * channels + 1)] = (byte)((i + 4) % 5);
        using var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Fastest, true)) z.Write(rows);
        using var png = new MemoryStream();
        void Chunk(ReadOnlySpan<byte> tag, ReadOnlySpan<byte> payload)
        {
            Span<byte> word = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(word, payload.Length);
            png.Write(word);
            int start = (int)png.Length;
            png.Write(tag);
            png.Write(payload);
            uint crc = uint.MaxValue;
            foreach (byte b in png.GetBuffer().AsSpan(start, payload.Length + 4))
            {
                crc ^= b;
                for (int bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0u);
            }
            BinaryPrimitives.WriteUInt32BigEndian(word, ~crc);
            png.Write(word);
        }
        png.WriteByte(137);
        png.Write("PNG\r\n\u001a\n"u8);
        byte[] header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, w);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), h);
        header[8] = 8;
        header[9] = channels == 4 ? (byte)6 : (byte)2;
        Chunk("IHDR"u8, header);
        byte[] deflated = compressed.ToArray();
        Chunk("IDAT"u8, deflated.AsSpan(0, 13));
        Chunk("IDAT"u8, deflated.AsSpan(13));
        Chunk("IEND"u8, default);
        byte[] source = png.ToArray();
        var expected = StbImageSharp.ImageResult.FromMemory(source, StbImageSharp.ColorComponents.RedGreenBlueAlpha);
        byte[] buffer = PngTextureDecoder.TryDecode(source, w, h, size)!;
        Check(buffer.AsSpan(0, size).SequenceEqual(expected.Data), "PNG filter or RGB expansion mismatch");
        var texture = new Texture2D();
        var upload = new TextureUpload(texture, buffer.AsMemory(0, size), 0, false, default, default, buffer);
        texture.PendingUpload = upload;
        var mask = upload.BorrowPixels();
        upload.ReleasePixels();
        var next = PngTextureDecoder.TryDecode(source, w, h, size)!;
        Check(next != buffer && mask.Span.SequenceEqual(expected.Data), "borrowed CPU mask was recycled");
        PngTextureDecoder.Return(next);
        texture.Dispose();
        try
        {
            PngTextureDecoder.TryDecode(source[..^15], w, h, size);
            throw new InvalidOperationException("Truncated PNG accepted");
        }
        catch (InvalidDataException) { }
        source[28] = 1;
        Check(PngTextureDecoder.TryDecode(source, w, h, size) == null, "interlaced PNG needs general decoder");
    }
    Console.WriteLine("PNG pixels, filters, fallback, truncation and CPU mask ownership passed.");
}

static void CheckPartialCanvasLayout()
{
    var root = new GameObject("canvas");
    var old = GameCanvas.ScreenSizeOverride;
    try
    {
        GameCanvas.ScreenSizeOverride = new Float2(1920, 1080);
        var template = root.AddComponent<RectTransform>();
        var canvas = root.AddComponent<GameCanvas>();
        var window = new GameObject("window");
        window.SetParent(root, false);
        var frame = window.AddComponent<RectTransform>();
        frame.AnchorMin = frame.AnchorMax = frame.Pivot = new Float2(0, 1);
        frame.SizeDelta = new Float2(800, 600);
        var button = new GameObject("button");
        button.SetParent(window, false);
        var handle = button.AddComponent<RectTransform>();
        handle.AnchorMin = handle.AnchorMax = handle.Pivot = new Float2(1, 1);
        handle.SizeDelta = new Float2(32, 32);
        var driver = new LayoutRootProbe(window);
        using var registration = CanvasUpdateDispatcher.Register(driver);
        canvas.RebuildIfDirty();
        Check(frame.ComputedRect.Max.Y == 1080, "initial full canvas layout");

        frame.AnchoredPosition = new Float2(390, -100);
        canvas.MarkDirty(UIDirtyFlags.Layout);
        canvas.RebuildIfDirty();
        Check(driver.Collections == 1, "window did not take the partial layout path");
        Check(frame.ComputedRect.Equals(new Rect(390, 380, 1190, 980)),
            $"drag used the canvas object's empty rect: {frame.ComputedRect}");

        template.ComputedRect = new Rect(0, 0, 640, 480);
        frame.SizeDelta = new Float2(900, 700);
        canvas.MarkDirty(UIDirtyFlags.Layout);
        canvas.RebuildIfDirty();
        var resized = frame.ComputedRect;
        driver.Root = button;
        handle.AnchoredPosition = new Float2(-10, -12);
        canvas.MarkDirty(UIDirtyFlags.Layout);
        canvas.RebuildIfDirty();
        var nested = handle.ComputedRect;
        Check(driver.Collections == 3 && nested.Equals(new Rect(1248, 936, 1280, 968)),
            $"nested layout lost its window bounds: {nested}");
        canvas.MarkDirty(UIDirtyFlags.Hierarchy);
        canvas.RebuildIfDirty();
        Check(driver.Collections == 3 && resized.Equals(frame.ComputedRect) && nested.Equals(handle.ComputedRect),
            "partial window resize and full canvas layout disagree");
        Console.WriteLine("Partial canvas drag, resize and nested layout passed.");
    }
    finally { root.Dispose(); GameCanvas.ScreenSizeOverride = old; }
}

static void CheckEmptyCanvasBake()
{
    var root = new GameObject("test canvas");
    var old = GameCanvas.ScreenSizeOverride;
    try
    {
        GameCanvas.ScreenSizeOverride = new Float2(640, 480);
        var canvas = root.AddComponent<GameCanvas>();
        var child = new GameObject("empty");
        child.SetParent(root, false);
        var probe = child.AddComponent<EmptyGraphicProbe>();
        canvas.RebuildIfDirty();
        Check(probe.Calls == 1, "initial empty mesh");
        canvas.MarkDirty(UIDirtyFlags.Material);
        canvas.RebuildIfDirty();
        Check(probe.Calls == 1, "unchanged empty mesh rebuilt");
        probe.MarkDirty(UIDirtyFlags.Vertices);
        canvas.RebuildIfDirty();
        Check(probe.Calls == 2, "vertex change did not invalidate empty mesh");
        probe.RectTransform.SizeDelta += new Float2(12, 8);
        canvas.MarkDirty(UIDirtyFlags.Layout);
        canvas.RebuildIfDirty();
        Check(probe.Calls == 3, "resize did not invalidate empty mesh");
        probe.Streaming = true;
        canvas.MarkDirty(UIDirtyFlags.Material);
        canvas.RebuildIfDirty();
        Check(probe.Calls == 4, "streaming graphic not retried");
        var renderer = child.AddComponent<CanvasRenderer>();
        renderer.SetOwner(probe);
        canvas.RegisterRenderer(renderer);
        var group = root.AddComponent<CanvasGroup>();
        using var mesh = new Mesh();
        probe.CachedMesh = mesh;
        canvas.RebuildIfDirty();
        int maskChecks = probe.MaskChecks;
        probe.MarkDirty(UIDirtyFlags.Material);
        canvas.RebuildIfDirty();
        Check(probe.MaskChecks == maskChecks, "hosted tint update retraversed clipping");
        group.Alpha = 0.25f;
        probe.MarkDirty(UIDirtyFlags.Material);
        canvas.RebuildIfDirty();
        Check(probe.MaskChecks > maskChecks && probe.RenderContext.Alpha == 0.25f,
            "tint update swallowed inherited group opacity");
        probe.CachedMesh = null;
        Console.WriteLine("Empty UI bake reuse, vertex, size and streaming invalidation passed.");
    }
    finally { root.Dispose(); GameCanvas.ScreenSizeOverride = old; }
}

static void CheckLoadingAllocations()
{
    var obj = new GameObject("empty renderer");
    var canvas = obj.AddComponent<GameCanvas>();
    var renderer = obj.AddComponent<CanvasRenderer>();
    renderer.PrepareForCanvas(canvas, 0);
    long start = GC.GetAllocatedBytesForCurrentThread();
    for (int i = 0; i < 1024; i++)
    {
        renderer.PrepareForCanvas(canvas, 0);
        renderer.PrepareStencilUnwind(canvas, 0, default);
    }
    long canvasBytes = GC.GetAllocatedBytesForCurrentThread() - start;
    obj.Dispose();

    // Two partial blocks and multiple full ones, with unrelated bytes at both ends.
    const int block = 64 * 1024;
    var bytes = new byte[3 * block + 31];
    new Random(37).NextBytes(bytes);
    var id = Guid.NewGuid();
    var pad = new byte[73];
    string path = Path.GetTempFileName();
    try
    {
        AssetBundleWriter.Write(path, [
            new(new AssetBundleEntry(Guid.NewGuid(), "before", "bytes", 0, pad.Length), pad),
            new(new AssetBundleEntry(id, "data", "bytes", 0, bytes.Length), bytes),
            new(new AssetBundleEntry(Guid.NewGuid(), "after", "bytes", 0, pad.Length), pad)],
            new AssetBundleBuildOptions { Lz4BlockSize = block });
        using var bundle = AssetBundle.LoadFromMemory(File.ReadAllBytes(path));
        Check(bundle.TryReadAssetPayload(id, out var first), "warm bundle read");
        first[0] ^= 255;
        start = GC.GetAllocatedBytesForCurrentThread();
        bool ok = bundle.TryReadAssetPayload(id, out var second);
        long readBytes = GC.GetAllocatedBytesForCurrentThread() - start;
        bundle.Unload(false);
        Check(ok && second.AsSpan().SequenceEqual(bytes), "independent cross-block payload after unload");
        Console.WriteLine($"Canvas lookup allocated {canvasBytes} bytes, bundle read {readBytes} for {bytes.Length} bytes.");
        Check(canvasBytes < 1024, "empty canvas renderer allocated per lookup");
        Check(readBytes < bytes.Length + 4096, "bundle read allocated intermediate blocks");

        using var encoded = new MemoryStream();
        new EchoObject(bytes).WriteToBinary(new BinaryWriter(encoded));
        byte[] raw = encoded.ToArray();
        encoded.SetLength(0);
        new EchoObject(new string('x', bytes.Length)).WriteToBinary(new BinaryWriter(encoded));
        byte[] truncated = encoded.ToArray()[..^7];
        var other = Guid.NewGuid();
        foreach (var mode in new[] { BundleCompressionMode.None, BundleCompressionMode.Lz4Block })
        {
            AssetBundleWriter.Write(path, [
                new(new AssetBundleEntry(id, "original", "bytes", 0, raw.Length), raw),
                new(new AssetBundleEntry(other, "short", "text", 0, truncated.Length), truncated)],
                new AssetBundleBuildOptions { Compression = mode, Lz4BlockSize = block });
            using var fragmented = new ShortReadStream(File.ReadAllBytes(path));
            using var reader = AssetBundle.LoadFromStream(fragmented);
            var decoded = reader.ReadAssetData(id)!.ByteArrayValue;
            try { reader.ReadAssetData(other); throw new Exception("Parser saw unused bytes from a previous rental."); }
            catch (EndOfStreamException) { }
            Check(decoded.AsSpan().SequenceEqual(bytes), "decoded bytes aliased pooled storage");
            Check(reader.ReadAssetData(id)!.ByteArrayValue.AsSpan().SequenceEqual(bytes), "read after a failed parse");
        }
    }
    finally { File.Delete(path); }
}

static void CheckAssetPathCasing()
{
    var root = Directory.CreateTempSubdirectory();
    using var provider = new DirectoryAssetStreamProvider(root.FullName);
    const string asset = ".Assets/Menu/青羽.bin";
    try
    {
        using (var file = provider.OpenWrite(asset)) file.WriteByte(42);
        using var correct = provider.OpenRead(asset);
        using var wrongFolder = provider.OpenRead(".Assets/menu/青羽.bin");
        using var wrongFile = provider.OpenRead(".Assets/Menu/青羽.BIN");
        Check(correct?.ReadByte() == 42 && wrongFolder == null && wrongFile == null, "asset case and hidden directories");
    }
    finally { root.Delete(recursive: true); }
}

CheckScheduler();
CheckBinaryReader();
CheckConcurrentLoads();
CheckAwaitedAssets();
CheckLoadingThreads();
CheckLoadingAllocations();
CheckAssetPathCasing();
CheckPngUploadBuffers();
CheckPartialCanvasLayout();
CheckEmptyCanvasBake();
var backend = new TestBackend();
AssetDatabase.Current = backend;
AssetLoadingConfig.SceneLoadStepsPerFrame = 1;
AssetLoadingConfig.TextureUploadBudgetMilliseconds = 1000;
AssetLoadingConfig.TextureUploadBytesPerFrame = 16;
AssetLoadingConfig.AsyncEnabled = true;
try
{
    var source = new Scene();
    var parent = new GameObject("root");
    var child = new GameObject("child");
    child.SetParent(parent, false);
    var link = parent.AddComponent<SceneLink>();
    link.Target = child;
    var linkId = link.Identifier;
    source.Add(parent);
    source.Add(new GameObject("sibling"));
    backend.Data = Serializer.Serialize(typeof(object), source);
    // Editor snapshots may have no file on disk and no asset GUID.
    var snapshot = SceneLoadOperation.Start(Guid.Empty, Serializer.Serialize(source)!);
    snapshot.allowSceneActivation = false;
    SceneLoadOperation.Tick();
    Check(!snapshot.isDone && snapshot.progress < .9f, "play snapshot yields between objects");
    for (int i = 0; i < 100 && snapshot.progress < .9f; ++i) SceneLoadOperation.Tick();
    if (snapshot.Error != null) throw snapshot.Error;
    Check(snapshot.progress == .9f && !snapshot.isDone, "unsaved play snapshot constructed");
    Scene.Unload();
    Check(snapshot.IsCanceled && Scene.Current is null, "stop before play activation");
    List<Guid> ids = [];
    foreach (var obj in source.AllObjects) ids.Add(obj.Identifier);
    source.Dispose();

    CheckAsyncInstantiation(backend);
    var old = new Scene();
    var persistent = new GameObject("persistent");
    old.Add(persistent);
    Scene.Load(old);
    Scene.DontDestroyOnLoad(persistent);
    int activations = 0;
    Scene.OnSceneLoaded += () => activations++;
    backend.Pending = new TaskCompletionSource<EchoObject?>();
    var interrupted = Scene.LoadSceneAsync(backend.SceneId);
    SceneLoadOperation.Tick();
    Check(!interrupted.IsDone && interrupted.Progress == 0, "pending IO does not block the game thread");
    interrupted.Cancel();
    backend.Pending.SetResult(backend.Data);
    backend.Pending = null;
    SceneLoadOperation.Tick();
    Check(ReferenceEquals(Scene.Current, old) && activations == 0, "late IO cannot activate after cancellation");
    var canceled = Scene.LoadSceneAsync(backend.SceneId);
    SceneLoadOperation.Tick();
    SceneLoadOperation.Tick();
    canceled.Cancel();
    Check(canceled.IsDone && canceled.IsCanceled && ReferenceEquals(Scene.Current, old) && !old.IsDisposed, "cancel staged scene");
    var missing = Scene.LoadSceneAsync(Guid.NewGuid());
    SceneLoadOperation.Tick();
    Check(missing.IsDone && missing.Error != null && ReferenceEquals(Scene.Current, old), "failed read preserves scene");
    try { missing.GetAwaiter().GetResult(); throw new Exception("Expected read failure"); }
    catch (FileNotFoundException) { }

    var rejected = Scene.LoadSceneAsync(backend.SceneId);
    rejected.BeforeActivation += _ => throw new InvalidDataException("bad destination");
    for (int i = 0; i < 50 && !rejected.isDone; i++) SceneLoadOperation.Tick();
    Check(rejected.Error is InvalidDataException && ReferenceEquals(old, Scene.Current), "reject destination before unloading");
    var replaced = Scene.LoadSceneAsync(backend.SceneId);
    var op = Scene.LoadSceneAsync(new AssetRef<Scene>(backend.SceneId));
    int continuationThread = -1;
    op.GetAwaiter().OnCompleted(() => continuationThread = Environment.CurrentManagedThreadId);
    Check(replaced.IsCanceled, "replacement cancels earlier request");
    int prepared = 0;
    op.BeforeActivation += scene =>
    {
        Check(!scene.IsActive && scene.AllObjects.Count() == 3 && ReferenceEquals(Scene.Current, old), "configure staged scene");
        prepared++;
    };
    op.allowSceneActivation = false;
    int frames = 0;
    while (op.Progress < 0.9f && ++frames < 100)
    {
        float before = op.Progress;
        SceneLoadOperation.Tick();
        if (op.Error != null) throw op.Error;
        Check(op.Progress >= before && ReferenceEquals(Scene.Current, old) && activations == 0, "incremental build");
    }
    Check(frames is > 3 and < 100 && !op.IsDone, "activation barrier");
    SceneLoadOperation.Tick();
    Check(ReferenceEquals(Scene.Current, old) && !op.IsDone, "held one extra frame");
    op.AllowSceneActivation = true;
    SceneLoadOperation.Tick();
    Check(op.IsDone && op.Progress == 1 && prepared == 1 && activations == 1 && old.IsDisposed, "single activation");
    Check(continuationThread == Environment.CurrentManagedThreadId, "await resumes on game thread");
    var scene = op.GetAwaiter().GetResult();
    GameObject[] objects = [.. scene.AllObjects];
    Check(ReferenceEquals(scene, Scene.Current) && scene.AssetID == backend.SceneId && scene.IsActive, "awaited scene");
    Check(objects.Length == 4 && objects[3] == persistent, "DontDestroyOnLoad");
    for (int i = 0; i < ids.Count; i++) Check(objects[i].Identifier == ids[i], "restored identifiers");
    Check(objects[0].Children.Count == 1 && objects[0].Children[0] == objects[1] && ReferenceEquals(objects[1].Parent, objects[0]), "shared hierarchy references");
    var restored = objects[0].GetComponent<SceneLink>();
    Check(restored is not null && restored.Identifier == linkId && ReferenceEquals(restored.Target, objects[1]), "component identity and cross-reference");
    Console.WriteLine($"Scene construction, activation and cancellation passed ({frames} steps).");

    // Use a real compressed bundle and scheduler, including reuse after the first lease ends.
    string path = Path.Combine(Path.GetTempPath(), $"scene-{Guid.NewGuid():N}.bundle");
    try
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        backend.Data.WriteToBinary(writer);
        int readerThread = -1;
        using var provider = new CallbackAssetStreamProvider("in-memory player", name =>
        {
            if (name == "asset_manifest.bin") return new MemoryStream(stream.ToArray());
            if (name != $"{backend.SceneId}.asset") return null;
            readerThread = Environment.CurrentManagedThreadId;
            return new MemoryStream(stream.ToArray());
        }, (_, _) => []);
        using var player = new PlayerAssetBackend(AssetPackagingMode.LooseFiles, provider);
        AssetDatabase.Current = player;
        var playerLoad = Scene.LoadSceneAsync(backend.SceneId);
        playerLoad.AllowSceneActivation = false;
        Check(SpinWait.SpinUntil(() =>
        {
            SceneLoadOperation.Tick();
            return playerLoad.IsDone || playerLoad.Progress == 0.9f;
        }, 5000), "player load timeout");
        Check(playerLoad.Error == null && readerThread > 0 && readerThread != Environment.CurrentManagedThreadId, "background player read");
        playerLoad.Cancel();
        Check(ReferenceEquals(scene, Scene.Current) && !scene.IsDisposed, "cancel fully staged scene");
        AssetDatabase.Current = backend;
        Console.WriteLine("Player background read and delayed activation passed.");

        var entry = new AssetBundleEntry(backend.SceneId, "Level", typeof(Scene).FullName!, 0, stream.Length);
        AssetBundleWriter.Write(path, [new(entry, stream.ToArray())], new AssetBundleBuildOptions());
        CheckBundleReads(File.ReadAllBytes(path));
        var manifest = new PackageManifest
        {
            BundleList = [new BundleInfo { BundleName = "levels", FileName = path }],
            AssetList = [new ManifestAsset { AssetGuid = backend.SceneId, Address = "Level", BundleId = 0 }]
        };
        manifest.BuildIndexes();
        var manager = new AssetManager(manifest, static info => new OpenBundle(info)) { AutoUnloadBundleWhenUnused = true };
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var read = manager.ReadSceneAsync(backend.SceneId);
            Check(SpinWait.SpinUntil(() => { XAssets.Tick(); return read.IsCompleted; }, 5000), "bundle load timeout");
            var parsed = Serializer.Deserialize<Scene>(read.GetAwaiter().GetResult());
            Check(parsed is not null && !parsed.IsDisposed && !ReferenceEquals(scene, parsed), "independent bundle graph");
            parsed!.Dispose();
        }
        manager.UnloadAllAssets();
        Console.WriteLine("Compressed bundle load and revisit passed.");
        CheckSceneDependencies(path, backend.SceneId);
        CheckSharedBundle(path);
    }
    finally { File.Delete(path); }

    var first = backend.RequestImage();
    var second = backend.RequestImage();
    var readPixels = AssetDatabase.LoadTextureWithPixelsAsync(first.AssetID);
    Check(!readPixels.IsCompleted, "await pending texture upload");
    var properties = new PropertyState();
    properties.SetTexture("_MainTex", first);
    var material = new Material(new Shader());
    material.SetTexture("_Mask", first);
    var mesh = new Mesh { Vertices = [default, default, default], Indices = [0, 1, 2] };
    var composer = new UIBatchComposer();
    var node = new CanvasRenderNode();
    node.ConfigureStandalone(mesh, material, default, 0, default, default, properties);
    composer.Compose([node], default);
    Check(composer.Draws.Count == 0, "UI skips pending material textures");
    Check(!first.IsReadyForRendering && first.GetLiveHandle() == null, "pending handle hidden");
    Check(!properties.PrepareTextures() && !material.PrepareRenderAssets(), "suppress partial draws");
    for (int i = 0; i < 3; i++)
    {
        TextureUpload.Tick();
        Check(!first.IsReadyForRendering && !second.IsReadyForRendering, "shared per-frame row budget");
    }
    TextureUpload.Tick();
    Check(first.IsReadyForRendering && !second.IsReadyForRendering && first.IsMipmapped, "final mip generation");
    XTaskLoopHelper.Tick(FrameTiming.Update);
    Check(readPixels.IsCompleted, "texture completes on game thread after last row");
    var atlas = readPixels.GetAwaiter().GetResult();
    Check(ReferenceEquals(atlas.Texture, first) && atlas.Pixels.Length == 64, "reuse decoded texture bytes");
    Check(AssetDatabase.LoadTextureWithPixelsAsync(first.AssetID).GetAwaiter().GetResult().Pixels.IsEmpty,
        "uploaded texture does not retain CPU copy");
    Check(first.MinFilter == TextureMin.Linear && first.WrapMode == TextureWrap.ClampToEdge, "authored sampler");
    Check(properties.PrepareTextures() && material.PrepareRenderAssets(), "resume drawing");
    composer.Compose([node], default);
    Check(composer.Draws.Count == 1, "UI resumes with completed material");
    properties.SetTexture("_MainTex", second);
    node.SetProperties(properties);
    composer.Compose([node], default);
    Check(composer.Draws.Count == 0, "UI skips pending property block textures");
    var reference = new AssetRef<Texture2D>(second.AssetID);
    Check(reference.Res is null, "pending asset reference");
    reference.EnsureLoaded();
    Check(ReferenceEquals(reference.Res, second) && second.IsReadyForRendering, "synchronous join");
    composer.Compose([node], default);
    Check(composer.Draws.Count == 1, "UI resumes when property block is ready");
    properties.SetTexture("_MainTex", default(AssetRef<Texture2D>));
    Check(properties.PrepareTextures(), "unassigned texture allows default");
    var abandoned = backend.RequestImage();
    abandoned.Dispose();
    Check(abandoned.PendingUpload == null && !abandoned.IsReadyForRendering, "disposal releases staging pixels");
    var compressed = backend.RequestImage(compressed: true);
    TextureUpload.Tick();
    Check(!compressed.IsReadyForRendering, "compressed mip budget");
    TextureUpload.Tick();
    Check(compressed.IsReadyForRendering, "compressed chain complete");
    var sync = AssetDatabase.Get(Guid.NewGuid()) as Texture2D;
    Check(sync?.IsReadyForRendering == true, "synchronous load");
    var oversized = backend.RequestImage();
    AssetLoadingConfig.TextureUploadBytesPerFrame = 1;
    for (int i = 0; i < 4; i++) TextureUpload.Tick();
    Check(oversized.IsReadyForRendering, "indivisible row makes progress even under a tiny budget");
    var timed = backend.RequestImage();
    var later = backend.RequestImage();
    AssetLoadingConfig.TextureUploadBytesPerFrame = 1024;
    AssetLoadingConfig.TextureUploadBudgetMilliseconds = 0;
    TextureUpload.Tick();
    Check(timed.IsReadyForRendering && !later.IsReadyForRendering, "time budget stops after first submission");
    TextureUpload.Tick();
    Check(later.IsReadyForRendering, "deferred texture resumes");
    var contended = backend.RequestImage();
    using (var locked = new ManualResetEventSlim())
    using (var release = new ManualResetEventSlim())
    {
        var worker = Task.Run(() =>
        {
            lock (contended.PendingUpload!)
            {
                locked.Set();
                Check(release.Wait(5000), "frame pump blocked on an upload lock");
            }
        });
        try
        {
            Check(locked.Wait(5000), "upload worker started");
            TextureUpload.Tick();
            Check(!contended.IsReadyForRendering, "skip busy upload");
        }
        finally { release.Set(); worker.GetAwaiter().GetResult(); }
    }
    TextureUpload.Tick();
    Check(contended.IsReadyForRendering, "resume after releasing upload lock");
    var pending = backend.RequestImage();
    AssetDatabase.ForceIdle(pending.AssetID);
    AssetLoadingConfig.CacheBudgetBytes = 1;
    backend.TrimCache();
    Check(!pending.IsDisposed && pending.PendingUpload != null, "pressure preserves pending uploads");
    TextureUpload.Tick();
    Check(pending.IsReadyForRendering, "pending upload finishes after pressure scan");
    Console.WriteLine("Texture budgets, blocking joins and UI draw readiness passed.");
}
finally
{
    Scene.Unload();
    AssetLoader.Stop();
    AssetDatabase.Current = null;
}

public sealed class SceneLink : MonoBehaviour
{
    public GameObject? Target;
    public GameObject? External;
}

public sealed class BundleItem : EngineObject
{
    [SerializeIgnore] public int CreatedOn = Environment.CurrentManagedThreadId;
}

sealed class TestOperation(int steps) : AsyncOperationBase
{
    public int Steps { get; private set; }
    protected override void InternalStart() { }
    protected override void InternalUpdate() { if (++Steps == steps) SetResult(); }
}

sealed class LayoutRootProbe(GameObject root) : ICanvasUpdateDriver, ICanvasLayoutRootProvider
{
    public GameObject Root = root;
    public int Collections;
    public void Execute(GameCanvas canvas, CanvasUpdatePhase phase) { }
    public void CollectLayoutRoots(GameCanvas canvas, List<GameObject> destination)
    {
        Collections++;
        destination.Add(Root);
    }
}

sealed class EmptyGraphicProbe : UIBehaviour
{
    public bool Streaming;
    public override bool IsGraphic => Streaming;
    public int MaskChecks;
    public override bool IsMaskable { get { MaskChecks++; return true; } }
    public int Calls;
    public override void GenerateMesh(UIMeshBuilder builder, in UIContext context) => Calls++;
}

sealed class ShortReadStream(byte[] data) : MemoryStream(data)
{
    public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(55, buffer.Length)]);
}

sealed class TestStream(byte[] data, ManualResetEventSlim closed, bool seekable) : MemoryStream(data)
{
    public override bool CanSeek => seekable && base.CanSeek;
    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) closed.Set();
    }
}

sealed class PayloadStream(byte[] file) : MemoryStream(file)
{
    public bool Opened;
    public volatile int PayloadThread;
    public override int Read(byte[] buffer, int offset, int count)
    {
        if (Opened) PayloadThread = Environment.CurrentManagedThreadId;
        return base.Read(buffer, offset, count);
    }
}

sealed class DelayedFailure(Func<bool> ready) : AsyncOperationBase<IBundleHandle>
{
    protected override void InternalStart() { }
    protected override void InternalUpdate() { if (ready()) SetError("broken dependency"); }
}

sealed class OpenBundle(BundleInfo info, PayloadStream? stream = null) : AsyncOperationBase<IBundleHandle>
{
    protected override void InternalStart() { }
    protected override void InternalUpdate()
    {
        var bundle = stream == null ? AssetBundle.LoadFromFile(info.FileName) : AssetBundle.LoadFromStream(stream, ownsStream: true);
        if (stream != null) stream.Opened = true;
        Result = new XEngineBundleHandle(bundle, info);
        SetResult();
    }
}

sealed class ConcurrentBackend(Action<Guid> load) : AssetBackendBase
{
    private sealed class Item : EngineObject { }
    protected override bool SupportsConcurrentLoads => true;
    protected override EngineObject LoadFresh(Guid id)
    {
        load(id);
        var result = new Item { AssetID = id };
        SetLoaded(id, result);
        return result;
    }
}

sealed class TestBackend : AssetBackendBase
{
    public PrefabAsset? Prefab;
    public ManualResetEventSlim Loading = new(), Release = new();
    public int ReaderThread;
    public Guid SceneId { get; } = Guid.NewGuid();
    public EchoObject? Data;
    public TaskCompletionSource<EchoObject?>? Pending;
    protected internal override Task<EchoObject?> ReadSceneAsync(Guid guid) =>
        Pending?.Task ?? Task.FromResult(guid == SceneId ? Data : null);

    private Guid _compressed;
    public Texture2D RequestImage(bool compressed = false)
    {
        var id = Guid.NewGuid();
        if (compressed) _compressed = id;
        AssetLoader.Request(id);
        if (!SpinWait.SpinUntil(() => GetCached(id) is not null, 5000))
            throw new TimeoutException($"Image request {id} timed out.");
        return (Texture2D)GetCached(id)!;
    }

    protected override EngineObject LoadFresh(Guid id)
    {
        if (Prefab?.AssetID == id)
        {
            ReaderThread = Environment.CurrentManagedThreadId;
            Loading.Set();
            if (!Release.Wait(5000)) throw new TimeoutException();
            SetLoaded(id, Prefab);
            return Prefab;
        }
        var data = EchoObject.NewCompound();
        data["Width"] = new EchoObject(4u);
        data["Height"] = new EchoObject(4u);
        data["IsMipMapped"] = new EchoObject(true);
        data["ImageFormat"] = new EchoObject((int)(id == _compressed ? TextureImageFormat.Astc4x4 : TextureImageFormat.Color4b));
        data["MinFilter"] = new EchoObject((int)TextureMin.Linear);
        data["MagFilter"] = new EchoObject((int)TextureMag.Linear);
        data["Wrap"] = new EchoObject((int)TextureWrap.ClampToEdge);
        data["MipCount"] = new EchoObject(2);
        data["Data"] = new EchoObject(new byte[id == _compressed ? 32 : 64]);
        var texture = new Texture2D();
        texture.Deserialize(data, new SerializationContext());
        texture.AssetID = id;
        SetLoaded(id, texture);
        return texture;
    }
}
