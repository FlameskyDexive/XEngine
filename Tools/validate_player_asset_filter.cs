#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_player_asset_filter.cs
using XEngine.Async;
using XEngine.Editor;
using XEngine.Editor.AssetBundles.Builder;
using XEngine.Editor.AssetBundles.Collector;
using XEngine.Editor.Build;
using XEngine.Editor.Build.Profiles;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Settings;

XTaskLoopHelper.Initialize(Environment.CurrentManagedThreadId);
var root = Directory.CreateTempSubdirectory("xengine-player-assets-");
EditorAssetBackend? db = null;
try
{
    var project = Project.Create(root.FullName, "Demo");
    project.SetActive(addToRecent: false);
    db = new EditorAssetBackend(project);
    db.Initialize();
    EditorRegistries.OnProjectOpened();
    var settings = EditorRegistries.GetSettings<BuildSettings>();
    var scene = db.GetEntry(StandardProjectTemplate.SampleScenePath)!;
    settings.Scenes = [new SceneBuildEntry { Path = scene.Path, SceneGuid = scene.Guid, Enabled = true }];
    var desktop = BuildProfileRegistry.Create("Desktop-Test", "xengine.desktop")!.Value;
    var resource = BuildProfileRegistry.Create("Other", "xengine.desktop", "Resources")!.Value;
    var package = new AssetBundleCollectorPackage
    {
        Groups = [new() { Collectors = [new() { CollectPath = scene.Path }, new() { CollectPath = "Settings" }] }]
    };
    EditorRegistries.GetSettings<AssetBundleCollectorSetting>().Packages = [package];
    var pipeline = db.GetEntry(StandardProjectTemplate.PipelinePath)!;
    var selection = AssetBundleBuilder.CollectAssetSelection(package);
    var all = AssetCollector.Collect([scene.Guid], dependenciesOnly: false);
    var assets = new PlayerProbe().Collect(settings);
    var engine = Path.GetDirectoryName(typeof(DesktopBuildPipeline).Assembly.Location)!;
    ManagedTrimRootPolicy.CollectDesktopTypeRoots(assets, engine, []);
    if (assets.AllAssets.Contains(desktop.Guid) || selection.RootAssetGuids.Contains(desktop.Guid) ||
        selection.AssetGuids.Contains(desktop.Guid) || all.AllAssets.Contains(desktop.Guid) ||
        !assets.AllAssets.Contains(scene.Guid) || !assets.AllAssets.Contains(pipeline.Guid) ||
        !selection.RootAssetGuids.Contains(pipeline.Guid) || !all.AllAssets.Contains(pipeline.Guid))
        throw new Exception("Expected runtime assets and no editor build profiles in the Player.");

    // A profile referenced by a scene must not make its own references reachable.
    var scenePackage = new AssetBundleCollectorPackage
    {
        Groups = [new() { Collectors = [new() { CollectPath = scene.Path }] }]
    };
    db.Dependencies.SetDependencies(scene.Guid, [desktop.Guid]);
    db.Dependencies.SetDependencies(desktop.Guid, [pipeline.Guid]);
    var indirect = AssetBundleBuilder.CollectAssetSelection(scenePackage);
    var dependencies = AssetCollector.Collect([scene.Guid], dependenciesOnly: true);
    if (all.AllAssets.Contains(resource.Guid) || all.ResourcesMap.ContainsValue(resource.Guid) ||
        dependencies.AllAssets.Contains(resource.Guid) || dependencies.ResourcesMap.ContainsValue(resource.Guid))
        throw new Exception("A build profile leaked into Resources.");
    if (indirect.AssetGuids.Contains(desktop.Guid) || dependencies.AllAssets.Contains(desktop.Guid) ||
        indirect.AssetGuids.Contains(pipeline.Guid) || dependencies.AllAssets.Contains(pipeline.Guid))
        throw new Exception("A transitive build profile leaked its dependencies into the Player.");
    if (!db.Dependencies.GetTransitiveDependencies([scene.Guid]).Contains(pipeline.Guid))
        throw new Exception("The editor must still see all profile dependencies.");

    // Bypass selection to check that missing assemblies still fail with a platform-neutral error.
    assets.AllAssets.Add(desktop.Guid);
    try
    {
        ManagedTrimRootPolicy.CollectDesktopTypeRoots(assets, engine, []);
        throw new Exception("A missing editor assembly was silently accepted.");
    }
    catch (InvalidDataException ex) when (ex.Message.Contains(desktop.RelativePath) &&
        ex.Message.Contains("XEngine.Editor") && !ex.Message.Contains("Android"))
    {
        // Expected.
    }
    Console.WriteLine("Player asset filter checks passed.");
}
finally
{
    db?.Dispose();
    Project.CloseCurrent();
    root.Delete(recursive: true);
}

sealed class PlayerProbe : DesktopBuildPipeline
{
    public AssetCollector.CollectionResult Collect(BuildSettings settings)
        => CollectAssets(settings, progress: null, assetBundleOnly: true);
}
