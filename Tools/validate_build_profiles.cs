#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_build_profiles.cs
using XEngine.Async;
using XEngine.Editor;
using XEngine.Editor.AssetBundles.Builder;
using XEngine.Editor.AssetBundles.Collector;
using XEngine.Editor.Build;
using XEngine.Editor.Build.Profiles;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Settings;
using XEngine.Runtime;

XTaskLoopHelper.Initialize(Environment.CurrentManagedThreadId);
var root = Directory.CreateTempSubdirectory("xengine-profiles-");
EditorAssetBackend? db = null;
try
{
    var project = Project.Create(root.FullName, "Demo");
    File.Copy(Path.Combine(project.AssetsPath, StandardProjectTemplate.SampleScenePath),
        Path.Combine(project.AssetsPath, "Scenes/Extra.scene"));
    BuildSettings Open()
    {
        project.SetActive(addToRecent: false);
        db = new EditorAssetBackend(project);
        db.Initialize();
        EditorRegistries.OnProjectOpened();
        return EditorRegistries.GetSettings<BuildSettings>();
    }

    var settings = Open();
    var first = db!.GetEntry(StandardProjectTemplate.SampleScenePath)!;
    var extra = db.GetEntry("Scenes/Extra.scene")!;
    var mac = BuildProfileRegistry.Create("Mac", "xengine.desktop")!.Value;
    var win = BuildProfileRegistry.Create("Windows", "xengine.desktop")!.Value;
    var desktop = (DesktopBuildProfile)mac.Profile.PlatformSettings!;
    desktop.Platform = BuildTarget.MacOS;
    var a = new BuildSceneList(settings, mac);
    Check(a.TryAdd(extra) && !a.TryAdd(extra) && !a.TryAdd(db.GetEntry(mac.Guid)!), "Scene selection");
    a.Move(1, 0);
    a.SetEnabled(1, false);
    a.Save();

    // Simulate a legacy profile with no local list. The first edit must detach its entries.
    win.Profile.OverrideScenes = false;
    win.Profile.Scenes.Clear();
    desktop = (DesktopBuildProfile)win.Profile.PlatformSettings!;
    desktop.Platform = BuildTarget.Windows;
    var b = new BuildSceneList(settings, win);
    b.SetEnabled(0, false);
    Check(settings.Scenes[0].Enabled && !b.Entries[0].Enabled, "Inherited entry leaked");
    b.RemoveAt(0);
    Check(b.Entries.Count == 0 && b.TryAdd(first), "Empty list inherited shared scenes");
    b.Save();
    BuildProfileRegistry.SetActive(settings, win.Guid, requestRecompile: false);
    db.Dispose();
    Project.CloseCurrent();
    project = Project.Open(project.RootPath);
    settings = Open();
    settings.PackagingMode = AssetPackagingMode.LooseFiles;
    var winBuild = BuildInvocationContext.FromActive(project, settings, "WinBuild");
    Check(winBuild.Options.Scenes is [{ Enabled: true } w] && w.SceneGuid == first.Guid, "Windows scenes");
    BuildProfileRegistry.SetActive(settings, mac.Guid, requestRecompile: false);
    var macBuild = BuildInvocationContext.FromActive(project, settings, "MacBuild");
    Check(BuildSceneList.CountEnabled(macBuild.Options.Scenes) == 1 &&
        macBuild.Options.Scenes is [{ Enabled: true } m, { Enabled: false } n] &&
        m.SceneGuid == extra.Guid && n.SceneGuid == first.Guid, "Mac scene order / toggles");
    var direct = BuildInvocationContext.FromProfile(project, settings, BuildProfileRegistry.Load(win.Guid)!.Value, "WinBuild");
    Check(direct.Options.Scenes is [var directScene] && directScene.SceneGuid == first.Guid &&
        settings.ActiveProfileGuid == mac.Guid, "Direct build");
    var live = new BuildSceneList(settings, BuildProfileRegistry.GetActive(settings));
    live.SetEnabled(0, false);
    Check(macBuild.Options.Scenes[0].Enabled, "Running build changed with the UI");
    live.SetEnabled(0, true);

    var all = AssetCollector.Collect([extra.Guid], dependenciesOnly: false).AllAssets;
    Check(all.Contains(extra.Guid) && !all.Contains(first.Guid), "All Assets included a disabled scene");
    var package = new AssetBundleCollectorPackage
    {
        Groups = [new() { Collectors = [new() { CollectPath = "Scenes" }] }]
    };
    var player = AssetBundleBuilder.CollectBuildCollection(package, [extra.Guid], playerBuild: true);
    Check(player.AssetToBundle.ContainsKey(extra.Guid) && !player.AssetToBundle.ContainsKey(first.Guid), "Scene folder filter");
    Check(AssetBundleBuilder.CollectBuildCollection(package).AssetToBundle.ContainsKey(first.Guid), "Standalone bundle filter");
    Console.WriteLine("Build profile checks passed.");
}
finally
{
    db?.Dispose();
    Project.CloseCurrent();
    root.Delete(recursive: true);
}

static void Check(bool condition, string label)
{
    if (!condition) throw new InvalidOperationException(label);
}
