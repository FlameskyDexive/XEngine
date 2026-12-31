#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_bundle_package_paths.cs
using XEngine.Async;
using XEngine.Editor;
using XEngine.Editor.AssetBundles;
using XEngine.Editor.AssetBundles.Builder;
using XEngine.Editor.AssetBundles.Collector;
using XEngine.Editor.Build;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Packages;
using XEngine.Editor.Projects.Settings;
using XEngine.Runtime;
using XEngine.Runtime.AssetBundles;
using XEngine.Runtime.AssetStreaming;
using XEngine.Runtime.Resources;

XTaskLoopHelper.Initialize(Environment.CurrentManagedThreadId);
var root = Directory.CreateTempSubdirectory("xengine-package-paths-");
EditorAssetBackend? db = null;
try
{
    var project = Project.Create(root.FullName, "Demo");
    const string packageRoot = "Packages/com.test.data";
    const string folder = packageRoot + "/Bundles#Tag=Config";
    const string textPath = folder + "/Levels.bytes";
    const string worldPath = folder + "/Terrain.bytes";
    const string materialPath = folder + "/Floor#A.physicmaterial";
    Directory.CreateDirectory(Path.Combine(project.RootPath, folder));
    File.WriteAllText(Path.Combine(project.RootPath, packageRoot, "package.json"),
        """{"name":"com.test.data","version":"1.0.0"}""");
    File.WriteAllText(Path.Combine(project.RootPath, textPath), "level-01");
    byte[] detail = new byte[131072];
    new Random(847).NextBytes(detail);
    byte[] portable = WorldPageArchive.Create("terrain"u8, [detail]);
    File.WriteAllBytes(Path.Combine(project.RootPath, worldPath), portable);
    PackageManager.RefreshMounts(project);
    project.SetActive(addToRecent: false);
    db = new EditorAssetBackend(project);
    db.Initialize();
    EditorRegistries.OnProjectOpened();
    var scene = db.GetEntry(StandardProjectTemplate.SampleScenePath)!;
    var text = db.GetEntry(textPath) ?? throw new Exception("Embedded package asset was not imported.");
    if (db.Get(text.Guid) is not TextAsset { Text: "level-01" })
        throw new Exception("Could not load the package asset by GUID.");

    var world = db.GetEntry(worldPath) ?? throw new Exception("Missing collected terrain.");
    void CheckPages()
    {
        if (AssetDatabase.Get(world.Guid) is not TextAsset table || table.ByteLength >= portable.Length)
            throw new Exception("Detail bytes were not split out of the startup bundle.");
        var archive = new WorldPageArchive(table.Bytes);
        if (!archive.External || archive.Count != 1 || !archive.Metadata.Span.SequenceEqual("terrain"u8) ||
            !archive.ReadAsync(0).GetAwaiter().GetResult().AsSpan().SequenceEqual(detail))
            throw new Exception("Bundle did not resolve detail through its mounted content provider.");
    }
    var material = new PhysicsMaterial();
    db.CreateAsset(material, materialPath);
    material.Friction = 0.25f;
    db.SaveAsset(material);
    var sub = new PhysicsMaterial { AssetID = Guid.NewGuid(), AssetPath = materialPath + "#Child" };
    db.SaveAsset(sub);
    if (File.Exists(Path.Combine(project.RootPath, sub.AssetPath)))
        throw new Exception("A sub-asset path was written as a separate file.");

    var package = new AssetBundleCollectorPackage
    {
        Groups = [
            new() { GroupName = "Scenes", Tags = ["scene"], Collectors = [new() { CollectPath = scene.Path }] },
            new() { GroupName = "Data", Tags = ["data"], Collectors = [
                new() { CollectPath = folder, Tags = ["config"], AddressRule = CollectorAddressRule.ByGuid },
                new() { CollectPath = textPath, Tags = ["duplicate"], AddressRule = CollectorAddressRule.ByGuid }
            ] }
        ]
    };
    // A dependency of an earlier collector can also be an explicit root with its own tags.
    db.Dependencies.SetDependencies(scene.Guid, [text.Guid]);
    var setting = EditorRegistries.GetSettings<AssetBundleCollectorSetting>();
    int preparations = 0;
    setting.Packages.Clear();
    setting.BeforeCollect += () =>
    {
        preparations++;
        setting.Packages = [package];
    };
    if (!AssetBundleBuilder.CollectAssetSelection(setting).ContainsRoot(text.Guid) || preparations != 1)
        throw new Exception("Project-wide selection did not refresh its collectors.");
    setting.Packages.Clear();
    string output = Path.Combine(root.FullName, "output");
    new PlayerProbe().Pack(scene.Guid, output);
    if (preparations != 2)
        throw new Exception("Player preflight and writer must reuse the same collector selection.");
    string path = Path.Combine(output, package.PackageName,
        PackageFileNames.ManifestFile(package.PackageName, "1.0.0"));
    var manifest = PackageManifestSerializer.DeserializeFromFile(path)!;
    var entry = manifest.AssetList.Find(item => item.AssetGuid == text.Guid)!;
    if (entry.AssetPath != textPath || entry.Address != text.Guid.ToString())
        throw new Exception("Manifest lost the full logical path or GUID address.");
    if (!new HashSet<string>(entry.Tags).SetEquals(["config", "data"]))
        throw new Exception($"Expected tags from the first explicit collector, got {string.Join(',', entry.Tags)}.");
    using (var store = new DirectoryAssetStreamProvider(root.FullName))
    using (var player = BundleAssetBackend.CreateFromProvider(store, ["output/" + package.PackageName],
        scene.Guid, manifest.BuildTarget) ?? throw new Exception("Missing bundle backend."))
    {
        AssetDatabase.Current = player;
        try { CheckPages(); }
        finally { AssetDatabase.Current = db; }
    }

    setting.Packages.Clear();
    using (var simulation = EditorBundleSimulation.Prepare(scene.Guid))
    {
        simulation.Activate();
        CheckPages();
        if (preparations != 3 || AssetDatabase.Get(text.Guid) is not TextAsset { Text: "level-01" })
            throw new Exception("EditorSimulate failed to load the bundled asset by GUID.");
        if (AssetDatabase.Get(material.AssetID) is not PhysicsMaterial { Friction: 0.25f })
            throw new Exception("Main asset with '#' in the file path was not saved.");
    }
    if (AssetDatabase.Get(world.Guid) is not TextAsset source || !source.AsSpan().SequenceEqual(portable))
        throw new Exception("Simulation modified the source asset.");
    setting.BeforeCollect += () => throw new InvalidDataException("Conflicting collectors.");
    try
    {
        new PlayerProbe().Pack(scene.Guid, output);
        throw new Exception("A collection error did not abort player preflight.");
    }
    catch (InvalidDataException ex) when (ex.Message == "Conflicting collectors.") { }
    Console.WriteLine("Package path, save, tags, manifest and external pages in player and simulation passed.");
}
finally
{
    db?.Dispose();
    Project.CloseCurrent();
    root.Delete(recursive: true);
}

sealed class PlayerProbe : DesktopBuildPipeline
{
    public void Pack(Guid scene, string output)
    {
        CollectAssetBundleAssets([scene], progress: null);
        PackAssetBundles(BuildTarget.Windows, output, progress: null);
    }
}
