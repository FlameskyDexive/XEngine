#!/usr/bin/env dotnet
#:project ../../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/PlatformPackaging/generate_reference_profiles.cs -- <project-root> [--check]
//
// Rewrites the .buildprofile assets of the packaging reference project from the engine's own
// defaults (BuildProfileRegistry.Create), so the committed fixtures never drift from the
// serialised shape the editor writes. Everything not set here stays at its default value.
// Existing .meta files are kept, so the profiles keep their GUIDs across regenerations.
//
// --check resolves every committed profile the way a headless build does and prints what the
// engine understood; a non-zero exit means a profile no longer parses.
using XEngine.Async;
using XEngine.Editor;
using XEngine.Editor.Build;
using XEngine.Editor.Build.Android;
using XEngine.Editor.Build.Profiles;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Build;
using XEngine.Editor.Projects.Settings;

bool check = args.Length == 2 && args[1] == "--check";
if ((args.Length != 1 && !check) || !Directory.Exists(Path.Combine(args[0], "Assets")))
{
    Console.Error.WriteLine("usage: dotnet run --file Tools/PlatformPackaging/generate_reference_profiles.cs -- <project-root> [--check]");
    return 2;
}

string root = Path.GetFullPath(args[0]);
string folder = Path.Combine(root, "Assets", "Settings", "BuildProfiles");
Directory.CreateDirectory(folder);

XTaskLoopHelper.Initialize(Environment.CurrentManagedThreadId);
var project = Project.Open(root);
project.SetActive(addToRecent: false);
var database = new EditorAssetBackend(project);
database.Initialize();
EditorRegistries.OnProjectOpened();

string Describe(PlatformBuildProfile profile) => profile switch
{
    DesktopBuildProfile desktop => $"platform={desktop.Platform}",
    WebBuildProfile web => $"subTarget={web.SubTarget} outputMode={web.OutputMode}",
    AndroidBuildProfile android => $"outputMode={android.OutputMode} backend={android.RuntimeBackend}",
    HarmonyOSBuildProfile harmony => $"outputMode={harmony.OutputMode}",
    IosBuildProfile ios => $"simulator={ios.UseSimulator}",
    _ => "",
};

if (check)
{
    int failures = 0;
    var files = Directory.GetFiles(folder, "*.buildprofile");
    Array.Sort(files, StringComparer.Ordinal);
    foreach (string path in files)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        var resolved = BuildProfileRegistry.Resolve(name);
        if (resolved is not { IsValid: true } handle)
        {
            Console.WriteLine($"{name,-16} FAILED: not resolved by BuildProfileRegistry");
            failures++;
            continue;
        }
        var settings = handle.Profile.PlatformSettings;
        Console.WriteLine($"{name,-16} {(settings?.GetType().Name ?? "-"),-22} {handle.Profile.PipelineId,-17} {(settings is null ? "" : Describe(settings))}");
    }
    Console.WriteLine(failures == 0 ? "All build profiles resolve." : $"{failures} build profile(s) failed to resolve.");
    return failures == 0 ? 0 : 1;
}

foreach (string stale in Directory.GetFiles(folder, "*.buildprofile"))
    File.Delete(stale);

int written = 0;
void Emit(string name, string pipelineId, Action<PlatformBuildProfile>? configure = null)
{
    var handle = BuildProfileRegistry.Create(name, pipelineId)
        ?? throw new InvalidOperationException($"No pipeline or platform settings for '{pipelineId}'.");
    if (configure is not null)
    {
        configure(handle.Profile.PlatformSettings
            ?? throw new InvalidOperationException($"'{pipelineId}' produced no platform settings."));
        handle = BuildProfileRegistry.Save(handle) ?? handle;
    }
    Console.WriteLine($"{handle.RelativePath}  ({handle.Profile.PipelineId})");
    written++;
}

Emit("Windows", "xengine.desktop", p => ((DesktopBuildProfile)p).Platform = BuildTarget.Windows);
Emit("Linux", "xengine.desktop", p => ((DesktopBuildProfile)p).Platform = BuildTarget.Linux);
Emit("macOS", "xengine.desktop", p => ((DesktopBuildProfile)p).Platform = BuildTarget.MacOS);
Emit("Web", "xengine.web", p => ((WebBuildProfile)p).SubTarget = WebSubTarget.Browser);
Emit("WeChat", "xengine.web", p => ((WebBuildProfile)p).SubTarget = WebSubTarget.WeChat);
Emit("Douyin", "xengine.web", p => ((WebBuildProfile)p).SubTarget = WebSubTarget.Douyin);
Emit("Android", "xengine.android", p => ((AndroidBuildProfile)p).OutputMode = AndroidOutputMode.Apk);
Emit("Android-Aab", "xengine.android", p => ((AndroidBuildProfile)p).OutputMode = AndroidOutputMode.Aab);
Emit("HarmonyOS", "xengine.harmonyos", p => ((HarmonyOSBuildProfile)p).OutputMode = HarmonyOSOutputMode.ExportProject);
Emit("iOSSimulator", "xengine.ios", p => ((IosBuildProfile)p).UseSimulator = true);

Console.WriteLine($"Wrote {written} build profiles to {folder}.");
return 0;
