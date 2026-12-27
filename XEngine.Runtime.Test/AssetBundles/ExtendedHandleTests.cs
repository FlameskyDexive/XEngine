// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

using XEngine.Echo;
using XEngine.Runtime.AssetBundles;
using XEngine.Runtime.Resources;

using Xunit;

namespace XEngine.Runtime.Test.AssetBundles;

/// <summary>
/// End-to-end tests for <see cref="AllAssetsHandle"/>, <see cref="RawFileHandle"/>, and
/// <see cref="SceneHandle"/> on <see cref="AssetPackage"/>.
/// </summary>
public class ExtendedHandleTests : IDisposable
{
    private readonly string _tempDir;

    public ExtendedHandleTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "xengine-ab-ext-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        XAssets.Initialize();
    }

    public void Dispose()
    {
        if (Scene.Current is not null)
            Scene.Unload();
        XAssets.Shutdown();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
        GC.SuppressFinalize(this);
    }

    private static byte[] SerializeToBytes(EngineObject obj)
    {
        EchoObject tag = Serializer.Serialize(obj);
        using var ms = new MemoryStream();
        tag.WriteToBinary(new BinaryWriter(ms));
        return ms.ToArray();
    }

    private static BundleHash ReadBundleHashFromHeader(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var br = new BinaryReader(fs);
        br.ReadUInt32(); br.ReadUInt16(); br.ReadByte(); br.ReadByte();
        br.ReadInt32(); br.ReadUInt32(); br.ReadUInt32();
        br.ReadInt64(); br.ReadInt64(); br.ReadInt64(); br.ReadInt64(); br.ReadInt64(); br.ReadInt64();
        return BundleHash.ReadBigEndian(br.ReadBytes(16));
    }

    private AssetPackage BuildAndInitializePackage(string packageName, params (string bundleName, (Guid guid, string address, EngineObject obj)[] entries)[] bundles)
    {
        var bundleList = new List<BundleInfo>();
        var assetList = new List<ManifestAsset>();

        for (int b = 0; b < bundles.Length; b++)
        {
            var (bundleName, entries) = bundles[b];
            var kvps = new List<KeyValuePair<AssetBundleEntry, byte[]>>();
            for (int e = 0; e < entries.Length; e++)
            {
                var (guid, address, obj) = entries[e];
                byte[] payload = SerializeToBytes(obj);
                var entry = new AssetBundleEntry(guid, address, obj.GetType().FullName ?? obj.GetType().Name, 0, payload.Length);
                kvps.Add(new KeyValuePair<AssetBundleEntry, byte[]>(entry, payload));
                assetList.Add(new ManifestAsset
                {
                    Address = address,
                    AssetPath = "Assets/" + address,
                    AssetGuid = guid,
                    BundleId = b,
                });
            }

            string path = Path.Combine(_tempDir, bundleName + ".bundle");
            AssetBundleWriter.Write(path, kvps, new AssetBundleBuildOptions { Compression = BundleCompressionMode.Lz4Block, Lz4BlockSize = 4096 });
            var hash = ReadBundleHashFromHeader(path);
            bundleList.Add(new BundleInfo
            {
                BundleName = bundleName,
                FileName = bundleName + ".bundle",
                BundleGuid = hash,
                FileHash = hash,
                FileCrc = Crc32Algorithm.ComputeFile(path),
                FileSize = new FileInfo(path).Length,
                DependentBundleIds = Array.Empty<int>(),
            });
        }

        var manifest = new PackageManifest
        {
            PackageName = packageName,
            PackageVersion = "1.0.0",
            BuildTarget = AssetBundlePlatform.Any,
            EnableAddressable = true,
            Compression = BundleCompressionMode.Lz4Block,
        };
        manifest.BundleList.AddRange(bundleList);
        manifest.AssetList.AddRange(assetList);
        manifest.BuildIndexes();

        PackageManifestSerializer.SerializeToFile(manifest, Path.Combine(_tempDir, PackageFileNames.ManifestFile(packageName, "1.0.0")));
        File.WriteAllText(Path.Combine(_tempDir, PackageFileNames.VersionFile(packageName)), "1.0.0");

        var pkg = XAssets.CreatePackage(packageName);
        var storage = new BuiltinStorage();
        storage.OnCreateAsync(packageName, _tempDir).Wait();
        storage.InitializeStores(AssetBundlePlatform.Any).Wait();
        pkg.Initialize(AssetPlayMode.Offline, new IAssetStorage[] { storage }, autoUnloadBundleWhenUnused: true);

        var manOp = pkg.LoadPackageManifestAsync("1.0.0");
        PumpUntil(() => manOp.IsDone);
        Assert.Equal(EOperationStatus.Succeeded, manOp.Status);
        return pkg;
    }

    private static void PumpUntil(Func<bool> predicate)
    {
        // Give background scene reads time to finish even on fast test runners.
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (!predicate() && timer.Elapsed < TimeSpan.FromSeconds(5))
        {
            XAssets.Tick();
            if (!predicate()) System.Threading.Thread.Sleep(1);
        }
        Assert.True(predicate(), "Timed out pumping XAssets operations.");
    }

    [Fact]
    public async System.Threading.Tasks.Task RawFile_ConcurrentHandlesShareProviderAndCompleteOnce()
    {
        var guid = Guid.NewGuid();
        var pkg = BuildAndInitializePackage("shared",
            ("texts", new (Guid, string, EngineObject)[] { (guid, "cfg", new TextAsset("value", "cfg")) }));
        var handles = new RawFileHandle[16];
        System.Threading.Tasks.Parallel.For(0, handles.Length, i =>
            handles[i] = i % 2 == 0 ? pkg.LoadRawFileAsync(guid) : pkg.LoadRawFileAsync("cfg"));
        var first = handles[0];
        for (int i = 1; i < handles.Length; i++)
        {
            Assert.Same(first.Provider, handles[i].Provider);
            handles[i].Release();
        }
        int completed = 0;
        first.Completed += _ => completed++;
        static async System.Threading.Tasks.Task<bool> AwaitLoad(RawFileHandle handle) => await handle;
        var pending = AwaitLoad(first);
        PumpUntil(() => first.IsDone);
        Assert.True(await pending.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, completed);
        Assert.Equal("value", first.GetRawFileText());
        first.Release();
    }

    [Fact]
    public void UnloadWhileReading_DoesNotActivateTheSceneLater()
    {
        var guid = Guid.NewGuid();
        var pkg = BuildAndInitializePackage("cancel",
            ("map", new (Guid, string, EngineObject)[] { (guid, "map", new Scene()) }));
        var handle = pkg.LoadSceneAsync(guid);
        var unload = handle.UnloadAsync();
        PumpUntil(() => unload.IsDone && handle.IsDone);
        Assert.Equal(EOperationStatus.Succeeded, unload.Status);
        Assert.False(handle.IsValid);
        Assert.Null(handle.SceneObject);
        Assert.Null(Scene.Current);
    }

    [Fact]
    public void SceneHandles_BuildAcrossTicksAndRespectIndependentActivation()
    {
        var guid = Guid.NewGuid();
        var source = new Scene { Name = "Overlay" };
        source.Add(new GameObject("root"));
        source.Add(new GameObject("sibling"));
        var pkg = BuildAndInitializePackage("overlay",
            ("overlay", new (Guid, string, EngineObject)[] { (guid, "Overlay", source) }));
        var current = new Scene();
        Scene.Load(current);
        int previous = AssetLoadingConfig.SceneLoadStepsPerFrame;
        try
        {
            AssetLoadingConfig.SceneLoadStepsPerFrame = 1;
            var deferred = pkg.LoadSceneAsync("Overlay", LoadSceneMode.Additive, activateOnLoad: false);
            var automatic = pkg.LoadSceneAsync(guid, LoadSceneMode.Additive);
            PumpUntil(() => deferred.Progress > 0 || deferred.IsDone);
            Assert.False(deferred.IsDone, deferred.Error);
            PumpUntil(() => deferred.IsDone && automatic.IsDone);
            Assert.True(deferred.IsValid, deferred.Error);
            Assert.True(automatic.IsValid, automatic.Error);
            Assert.NotSame(deferred.SceneObject, automatic.SceneObject);
            Assert.False(deferred.SceneObject!.IsActive);
            Assert.True(automatic.SceneObject!.IsActive);
            Assert.True(deferred.ActivateScene());
            Assert.True(deferred.SceneObject.IsActive);
            var first = deferred.UnloadAsync();
            var second = automatic.UnloadAsync();
            PumpUntil(() => first.IsDone && second.IsDone);
            Assert.Same(current, Scene.Current);
        }
        finally { AssetLoadingConfig.SceneLoadStepsPerFrame = previous; }
    }

    [Fact]
    public void LoadAllAssetsAsync_LoadsAllMatchingAssetsInBundle()
    {
        var g1 = Guid.NewGuid();
        var g2 = Guid.NewGuid();
        var pkg = BuildAndInitializePackage("allpkg",
            ("configs", new (Guid, string, EngineObject)[]
            {
                (g1, "cfg_a", new TextAsset("alpha", "cfg_a")),
                (g2, "cfg_b", new TextAsset("beta", "cfg_b")),
            }));

        var handle = pkg.LoadAllAssetsAsync<TextAsset>("cfg_a");
        PumpUntil(() => handle.IsDone);

        Assert.True(handle.IsValid, handle.Error);
        var loaded = handle.GetAssetObjects<TextAsset>();
        Assert.Equal(2, loaded.Length);
        var names = new HashSet<string> { loaded[0].Name, loaded[1].Name };
        Assert.Contains("cfg_a", names);
        Assert.Contains("cfg_b", names);
        handle.Release();
    }

    [Fact]
    public void LoadRawFileAsync_AndSync_ReturnsExactBytesAndDecodedText()
    {
        byte[] raw = Encoding.UTF8.GetBytes("{\"version\":11}");
        var guid = Guid.NewGuid();
        var pkg = BuildAndInitializePackage("rawpkg",
            ("rawdata", new (Guid, string, EngineObject)[]
            {
                (guid, "start_config", new TextAsset(raw, "start_config")),
            }));

        var handle = pkg.LoadRawFileAsync("start_config");
        PumpUntil(() => handle.IsDone);

        Assert.True(handle.IsValid, handle.Error);
        Assert.Equal(raw, handle.GetRawFileData());
        Assert.Equal("{\"version\":11}", handle.GetRawFileText());
        handle.Release();

        var syncHandle = pkg.LoadRawFileSync(guid);
        Assert.True(syncHandle.IsValid, syncHandle.Error);
        Assert.Equal(raw, syncHandle.GetRawFileData());
        syncHandle.Release();
    }

    [Fact]
    public void LoadSceneAsync_SingleModeActivatesAndUnloadsCleanly()
    {
        var sceneGuid = Guid.NewGuid();
        var scene = new Scene { Name = "Map1" };
        var pkg = BuildAndInitializePackage("scenepkg",
            ("map1", new (Guid, string, EngineObject)[]
            {
                (sceneGuid, "Map1", scene),
            }));

        var handle = pkg.LoadSceneAsync("Map1", LoadSceneMode.Single, activateOnLoad: false);
        PumpUntil(() => handle.IsDone);

        Assert.True(handle.IsValid, handle.Error);
        Assert.NotNull(handle.SceneObject);
        Assert.Equal("Map1", handle.SceneObject!.Name);
        Assert.Null(Scene.Current);

        Assert.True(handle.ActivateScene());
        Assert.Same(handle.SceneObject, Scene.Current);
        Assert.True(Scene.Current!.IsActive);

        var unloadOp = handle.UnloadAsync();
        PumpUntil(() => unloadOp.IsDone);
        Assert.Equal(EOperationStatus.Succeeded, unloadOp.Status);
        Assert.Null(Scene.Current);
    }
}
