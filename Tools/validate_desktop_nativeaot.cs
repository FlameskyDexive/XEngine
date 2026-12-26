#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_desktop_nativeaot.cs [-- --publish]
// --publish also links the generated player on the current host using its native toolchain.
using System.Diagnostics;
using System.Xml.Linq;
using XEngine.Editor.Build;
using XEngine.Editor.Build.Profiles;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Settings;
using XEngine.Runtime;
using XEngine.Runtime.RHI;

var root = Directory.CreateTempSubdirectory("xengine-desktop-");
try
{
    var game = root.CreateSubdirectory("DesktopSmoke");
    game.CreateSubdirectory("Assets");
    var project = Project.Open(game.FullName);
    var pipeline = new DesktopBuildPipeline();
    var settings = new BuildSettings();
    var desktop = new DesktopBuildProfile();
    var profile = new BuildProfile { PipelineId = pipeline.Id, PlatformSettings = desktop };
    var handle = new BuildProfileHandle(Guid.NewGuid(), "Desktop.buildprofile", profile);
    foreach (var target in new[] { BuildTarget.Windows, BuildTarget.Linux, BuildTarget.MacOS })
    {
        desktop.Platform = target;
        var context = BuildInvocationContext.FromProfile(project, settings, handle);
        var folder = root.CreateSubdirectory(desktop.RuntimeIdentifier).FullName;
        foreach (var (backend, bundled, single) in new[]
        {
            (DesktopRuntimeBackend.CoreCLR, false, true),
            (DesktopRuntimeBackend.CoreCLR, true, false),
            (DesktopRuntimeBackend.CoreCLR, true, true),
            (DesktopRuntimeBackend.NativeAOT, false, true),
            (DesktopRuntimeBackend.NativeAOT, true, true),
        })
        {
            desktop.RuntimeBackend = backend;
            desktop.SelfContained = bundled;
            desktop.PublishSingleFile = single;
            bool aot = backend == DesktopRuntimeBackend.NativeAOT;
            pipeline.GeneratePlayerCsproj(project, settings, desktop, folder, context: context);
            var xml = XElement.Load(Path.Combine(folder, project.Name + ".Player.csproj")).Element("PropertyGroup")!;
            bool Enabled(string key) => xml.Element(key)?.Value == "true";
            Check(Enabled("PublishAot") == aot && Enabled("SelfContained") == (aot || bundled)
                && Enabled("PublishSingleFile") == (!aot && bundled && single)
                && xml.Element("DefineConstants")!.Value.Contains("XENGINE_DESKTOP_NATIVEAOT") == aot,
                $"Wrong publish mode for {desktop.RuntimeIdentifier} {backend} {bundled} {single}");
        }

        if (!DesktopBuildPipeline.IsNativeAotHost(target))
        {
            var result = await pipeline.BuildAsync(context);
            Check(!result.Success && result.Errors.Contains("build host"), "Cross-OS NativeAOT must fail before building.");
        }
        else if (args.Contains("--publish"))
        {
            pipeline.GeneratePlayerSource(project, settings, desktop, Guid.NewGuid(), folder, [],
                AssetPackagingMode.LooseFiles, [target == BuildTarget.MacOS ? GraphicsBackend.Metal : GraphicsBackend.Vulkan]);
            var output = Path.Combine(folder, "out");
            using var process = Process.Start(new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = folder,
                ArgumentList = { "publish", project.Name + ".Player.csproj", "-c", "Release", "-r",
                    desktop.RuntimeIdentifier, "-p:PublishAot=true", "-o", output }
            })!;
            await process.WaitForExitAsync();
            Check(process.ExitCode == 0, "NativeAOT publish failed.");
            DesktopBuildPipeline.ValidateNativeAotOutput(output, project.Name, target);
            Console.WriteLine($"NativeAOT publish passed: {desktop.RuntimeIdentifier}");
        }
    }
    foreach (var platform in new[] { BuildTarget.Windows, BuildTarget.Linux })
        TestOverwrite(root.CreateSubdirectory(platform.ToString()).FullName, platform);
    Console.WriteLine("Desktop publish mode and overwrite checks passed.");
}
finally { root.Delete(recursive: true); }

static void TestOverwrite(string folder, BuildTarget platform)
{
    string exe = platform == BuildTarget.Windows ? "Game.exe" : "Game";
    string runtime = platform == BuildTarget.Windows ? "coreclr.dll" : "libcoreclr.so";
    var output = new DesktopBuildOutput(folder, exe, null);
    string Old(string path) => Path.Combine(folder, path);
    Directory.CreateDirectory(Old("runtimes"));
    File.WriteAllText(output.PlayerPath, "old");
    foreach (var path in new[] { runtime, "Original.dll", "Original.runtimeconfig.json", "Original.deps.json", "runtimes/System.Xml.dll", "Modified.dll" })
        File.WriteAllText(Old(path), "old");
    DesktopPackageSizeReport.MeasureAndWrite(
        new DesktopBuildProfile { Platform = platform, SelfContained = true, PublishSingleFile = false },
        folder, Old(DesktopPackageSizeReport.FileName), exe);
    File.WriteAllText(Old("Modified.dll"), "edited");
    File.WriteAllText(Old("Unrelated.dll"), "other");
    File.WriteAllText(Old("notes.txt"), "notes");
    try
    {
        DesktopBuildPipeline.ValidateNativeAotOutput(folder, "Game", platform);
        throw new Exception("Accepted CoreCLR output as NativeAOT.");
    }
    catch (InvalidDataException) { }

    using (var failed = new DesktopBuildOutput.Staging(output, overwrite: true))
    {
        File.WriteAllText(Path.Combine(failed.Folder, exe), "new");
        File.WriteAllText(Path.Combine(failed.Folder, DesktopPackageSizeReport.FileName), "{}");
        Directory.CreateDirectory(Path.Combine(failed.Folder, "notes.txt"));
        try { failed.Publish(); throw new Exception("Expected conflicting path to abort overwrite."); }
        catch (IOException) { }
    }
    Check(File.ReadAllText(output.PlayerPath) == "old" && File.Exists(Old(runtime)), "Rollback lost the old player.");
    using (var staging = new DesktopBuildOutput.Staging(output, overwrite: true))
    {
        File.WriteAllText(Path.Combine(staging.Folder, exe), "new");
        DesktopPackageSizeReport.MeasureAndWrite(
            new DesktopBuildProfile { Platform = platform, RuntimeBackend = DesktopRuntimeBackend.NativeAOT },
            staging.Folder, Path.Combine(staging.Folder, DesktopPackageSizeReport.FileName), exe);
        staging.Publish();
    }
    DesktopBuildPipeline.ValidateNativeAotOutput(folder, "Game", platform);
    Check(File.ReadAllText(output.PlayerPath) == "new" && !File.Exists(Old("runtimes/System.Xml.dll"))
        && !File.Exists(Old("Original.dll")) && !File.Exists(Old("Original.deps.json")) && !File.Exists(Old("Original.runtimeconfig.json"))
        && File.ReadAllText(Old("Unrelated.dll")) == "other" && File.ReadAllText(Old("Modified.dll")) == "edited"
        && File.ReadAllText(Old("notes.txt")) == "notes", "Unexpected files after overwrite.");

    // Older reports have no inventory. They cannot establish ownership of a runtime DLL.
    File.WriteAllText(Old(DesktopPackageSizeReport.FileName), "{}");
    File.WriteAllText(Old(runtime), "untracked");
    using var legacy = new DesktopBuildOutput.Staging(output, overwrite: true);
    File.WriteAllText(Path.Combine(legacy.Folder, exe), "latest");
    File.WriteAllText(Path.Combine(legacy.Folder, DesktopPackageSizeReport.FileName), "{}");
    legacy.Publish();
    Check(File.ReadAllText(Old(runtime)) == "untracked", "Removed an untracked legacy file.");
}

static void Check(bool ok, string message)
{
    if (!ok) throw new InvalidOperationException(message);
}
