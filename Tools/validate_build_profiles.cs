#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_build_profiles.cs
// Append -- --publish to package all three desktop players and check their scene payloads.
using System.Diagnostics;
using XEngine.Async;
using XEngine.Editor;
using XEngine.Editor.AssetBundles.Builder;
using XEngine.Editor.AssetBundles.Collector;
using XEngine.Editor.Build;
using XEngine.Editor.Build.Android;
using XEngine.Editor.Build.Profiles;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Build;
using XEngine.Editor.Projects.Settings;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Quill;
using XEngine.Runtime;
using XEngine.Runtime.GUI;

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
    CheckScenePicker(project);
    var first = db!.GetEntry(StandardProjectTemplate.SampleScenePath)!;
    var extra = db.GetEntry("Scenes/Extra.scene")!;
    var mac = BuildProfileRegistry.Create("Mac", "xengine.desktop")!.Value;
    var win = BuildProfileRegistry.Create("Windows", "xengine.desktop")!.Value;
    var linux = BuildProfileRegistry.Create("Linux", "xengine.desktop")!.Value;
    var android = BuildProfileRegistry.Create("Android", "xengine.android")!.Value;
    var apk = (AndroidBuildProfile)android.Profile.PlatformSettings!;
    apk.OutputMode = AndroidOutputMode.Apk;
    apk.OutputName = " 手机 Game.v1.2.APK.apk ";
    BuildProfileRegistry.Save(android);
    var linuxProfile = (DesktopBuildProfile)linux.Profile.PlatformSettings!;
    linuxProfile.Platform = BuildTarget.Linux;
    Check(DesktopBuildOutput.ForProfile("", project.Name, linuxProfile).Executable == "Demo", "Default Linux name");
    linuxProfile.OutputName = "Linux Game.v1.2";
    BuildProfileRegistry.Save(linux);
    var desktop = (DesktopBuildProfile)mac.Profile.PlatformSettings!;
    desktop.Platform = BuildTarget.MacOS;
    Check(DesktopBuildOutput.ForProfile("", project.Name, desktop).Bundle == "Demo.app", "Default name");
    desktop.OutputName = "演示 Game.APP";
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
    foreach (string name in new[] { "../bad", @"..\bad", "bad:name", "NUL", "COM1.txt", ".exe" })
    {
        desktop.OutputName = name;
        try { DesktopBuildOutput.ForProfile("", project.Name, desktop); throw new Exception($"Accepted {name}"); }
        catch (IOException) { }
    }
    desktop.OutputName = "Test Game.exe.EXE";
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
    Check(DesktopBuildOutput.Resolve(winBuild).Executable == "Test Game.exe", "Windows output");
    BuildProfileRegistry.SetActive(settings, android.Guid, requestRecompile: false);
    var androidPipeline = new AndroidBuildPipeline();
    string AndroidFile() => androidPipeline.GetExecutablePath("AndroidBuild", settings);
    string AndroidPath(string file) => Path.Combine("AndroidBuild", "artifacts", file);
    apk = settings.GetProfile<AndroidBuildProfile>(typeof(AndroidBuildPipeline));
    Check(apk.OutputMode == AndroidOutputMode.Apk && AndroidFile() == AndroidPath("手机 Game.v1.2.apk"), "Saved APK");
    apk.OutputMode = AndroidOutputMode.Aab;
    Check(AndroidFile() == AndroidPath("手机 Game.v1.2.aab"), "APK to AAB switch");
    apk.OutputName = "Store.aAb";
    Check(AndroidFile() == AndroidPath("Store.aab"), "AAB suffix");
    apk.OutputName = "";
    Check(AndroidFile() == AndroidPath("Demo.aab"), "Default AAB name");
    apk.OutputMode = AndroidOutputMode.Apk;
    Check(AndroidFile() == AndroidPath("Demo.apk"), "Default APK name");
    apk.OutputName = "测试包";
    Check(AndroidFile() == AndroidPath("测试包.apk"), "Bare APK name");
    apk.OutputName = "../escape.apk";
    try { AndroidFile(); throw new Exception("Accepted Android path traversal"); }
    catch (IOException) { }
    apk.ToDefault();
    Check(apk.OutputName.Length == 0 && !AndroidFile().EndsWith(".apk"), "Export only");
    BuildProfileRegistry.SetActive(settings, linux.Guid, requestRecompile: false);
    var linuxBuild = BuildInvocationContext.FromActive(project, settings, "LinuxBuild");
    Check(DesktopBuildOutput.Resolve(linuxBuild).RelativeExecutablePath == "Linux Game.v1.2", "Linux output");
    Check(new DesktopBuildPipeline().GetExecutablePath("LinuxBuild", settings) ==
        Path.Combine("LinuxBuild", "Linux Game.v1.2"), "Linux launch path");
    BuildProfileRegistry.SetActive(settings, mac.Guid, requestRecompile: false);
    var macBuild = BuildInvocationContext.FromActive(project, settings, "MacBuild");
    Check(BuildSceneList.CountEnabled(macBuild.Options.Scenes) == 1 &&
        macBuild.Options.Scenes is [{ Enabled: true } m, { Enabled: false } n] &&
        m.SceneGuid == extra.Guid && n.SceneGuid == first.Guid, "Mac scene order / toggles");
    Check(DesktopBuildOutput.Resolve(macBuild).RelativeExecutablePath ==
        Path.Combine("演示 Game.app", "Contents", "MacOS", "演示 Game"), "Mac launcher");
    Check(new DesktopBuildPipeline().GetExecutablePath("MacBuild", settings) ==
        Path.Combine("MacBuild", "演示 Game.app", "Contents", "MacOS", "演示 Game"), "Build and Run path");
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

    if (args.Contains("--publish"))
    {
        Publish(linuxBuild, first.Guid, extra.Guid);
        Publish(macBuild, extra.Guid, first.Guid);
        Publish(direct, first.Guid, extra.Guid);
    }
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

static void CheckScenePicker(Project project)
{
    using var scope = Origami.PushOffscreenSurface();
    var main = new Paper(new PaperRenderer(), 1024, 768, new FontAtlasSettings());
    var build = new Paper(new PaperRenderer(), 800, 600, new FontAtlasSettings());
    // A global picker would cover both markers even if only one modal was pushed.
    var mainMarker = new DialogModal();
    var buildMarker = new DialogModal();
    Modal.Push(mainMarker, main);
    Modal.Push(buildMarker, build);
    try
    {
        Origami.BeginFrame(main, 0);
        Origami.BeginFrame(build, 0);
        var selected = new List<string>();
        SceneFileCommands.ChooseScenePath(selected.Add);
        Origami.BeginFrame(main, 0);
        Check(FileDialog.IsOpen && !Modal.IsTopmost(buildMarker, build), "Picker missing from build window");
        Check(Modal.IsTopmost(mainMarker, main), "Scene picker also appeared in the main window");
        FileDialog.Close();
        Check(selected.Count == 0 && Modal.IsTopmost(buildMarker, build), "Cancel scene picker");
        SceneFileCommands.ChooseScenePath(selected.Add);
        Check(!Modal.IsTopmost(mainMarker, main) && Modal.IsTopmost(buildMarker, build), "Picker did not follow the initiating window");
        FileDialog.Close(Path.Combine(project.AssetsPath, "Scenes/Extra.scene"));
        Check(selected is ["Scenes/Extra.scene"] && !FileDialog.IsOpen, "Scene picker selection");
        Console.WriteLine("Scene picker window checks passed.");
    }
    finally
    {
        if (FileDialog.IsOpen) FileDialog.Close();
        Modal.Remove(mainMarker);
        Modal.Remove(buildMarker);
        build.Canvas.Dispose();
        main.Canvas.Dispose();
    }
}

static void Publish(BuildInvocationContext context, Guid included, Guid excluded)
{
    var output = DesktopBuildOutput.Resolve(context);
    var progress = new BuildProgress { OnLog = (message, _) => Console.WriteLine(message) };
    var result = new DesktopBuildPipeline().BuildAsync(context, progress).GetAwaiter().GetResult();
    Check(result.Success, result.Errors + Environment.NewLine + progress);
    Check(output.HasPlayer(result.OutputPath) && result.RelativeExecutablePath == output.RelativeExecutablePath, "Launcher");
    string launcher = Path.Combine(result.OutputPath, output.RelativeExecutablePath);
    if (context.TargetPlatform == BuildTarget.Linux)
    {
        using var file = File.OpenRead(launcher);
        Span<byte> header = stackalloc byte[4];
        file.ReadExactly(header);
        Check(header.SequenceEqual("\u007fELF"u8), "Linux executable format");
        if (!OperatingSystem.IsWindows())
            Check(File.GetUnixFileMode(launcher).HasFlag(UnixFileMode.UserExecute), "Linux executable permissions");
    }
    var assets = Path.Combine(Path.GetDirectoryName(launcher)!, "Content");
    Check(File.Exists(Path.Combine(assets, $"{included}.asset")) && !File.Exists(Path.Combine(assets, $"{excluded}.asset")), "Packaged scenes");
    Console.WriteLine($"Verified {output.RelativeExecutablePath} and its scene payload.");
    if ((OperatingSystem.IsMacOS() && context.TargetPlatform == BuildTarget.MacOS) ||
        (OperatingSystem.IsLinux() && context.TargetPlatform == BuildTarget.Linux) ||
        (OperatingSystem.IsWindows() && context.TargetPlatform == BuildTarget.Windows))
    {
        using var process = Process.Start(new ProcessStartInfo(launcher)
        {
            WorkingDirectory = result.OutputPath,
            ArgumentList = { "--headless", "--frames", "2", "--stop-on-error" },
        })!;
        if (!process.WaitForExit(30_000)) { process.Kill(); throw new TimeoutException(launcher); }
        Check(process.ExitCode == 0, $"Failed to run {launcher}");
        Console.WriteLine("Headless launch passed.");
    }
}
