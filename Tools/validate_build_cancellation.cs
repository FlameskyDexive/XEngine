#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_build_cancellation.cs
// Append -- --publish to also verify a complete desktop build after cancellation.
using System.Diagnostics;
using XEngine.Async;
using XEngine.Editor;
using XEngine.Editor.AssetBundles.Builder;
using XEngine.Editor.AssetBundles.Collector;
using XEngine.Editor.Build;
using XEngine.Editor.Build.Profiles;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Settings;

XTaskLoopHelper.Initialize(Environment.CurrentManagedThreadId);
var root = Directory.CreateTempSubdirectory("xengine-cancel-");
EditorAssetBackend? db = null;
try
{
    var project = Project.Create(root.FullName, "Demo");
    File.WriteAllText(Path.Combine(project.AssetsPath, "Game.cs"), "public class Game {}");
    project.SetActive(addToRecent: false);
    db = new EditorAssetBackend(project);
    db.Initialize();
    EditorRegistries.OnProjectOpened();
    var settings = EditorRegistries.GetSettings<BuildSettings>();
    var scene = db.GetEntry(StandardProjectTemplate.SampleScenePath)!;
    settings.Scenes = [new SceneBuildEntry { Path = scene.Path, SceneGuid = scene.Guid, Enabled = true }];
    var desktop = BuildProfileRegistry.Create("Desktop-Test", "xengine.desktop")!.Value;
    var context = BuildInvocationContext.FromProfile(project, settings, desktop, "Output");
    var output = DesktopBuildOutput.Resolve(context);
    var oldPlayer = Path.Combine(output.Folder, output.RelativeExecutablePath);
    Directory.CreateDirectory(Path.GetDirectoryName(oldPlayer)!);
    File.WriteAllText(oldPlayer, "previous player");

    // Hold a real compiler subprocess open so this also catches orphaned child processes.
    string command = OperatingSystem.IsWindows()
        ? "powershell -NoProfile -Command &quot;Set-Content compiler.pid $PID; Start-Sleep 45&quot;"
        : "echo $$ > compiler.pid; exec sleep 45";
    File.WriteAllText(Path.Combine(project.RootPath, "Directory.Build.targets"), $"""
        <Project>
          <Target Name="HoldBuild" BeforeTargets="CoreCompile">
            <Exec Command="{command}" />
          </Target>
        </Project>
        """);
    EditorRegistries.GetSettings<AssetSettings>().AsyncAssetLoading = false;
    var build = ProjectBuilder.StartBuildAsync(context, andRun: true, overwrite: output);
    string pidFile = Path.Combine(project.RootPath, "compiler.pid");
    int pid = 0;
    bool started = SpinWait.SpinUntil(() => build.IsComplete ||
        File.Exists(pidFile) && int.TryParse(File.ReadAllText(pidFile), out pid), TimeSpan.FromSeconds(35));
    build.Cancel();
    build.Cancel();
    Check(!build.CanCancel, "Repeated cancel");
    Check(SpinWait.SpinUntil(() => build.IsComplete && !PlayerBuildLifecycle.IsPlayerBuildInProgress,
        TimeSpan.FromSeconds(10)), "Build did not stop");
    Check(started && pid > 0, "Compiler did not start: " + build);
    Check(build.Result is { Canceled: true, Success: false, Errors.Length: 0 }, build.ToString());
    string log = File.ReadAllText(build.Result!.LogPath!);
    Check(log.Contains("[Build] CANCELED") && !log.Contains("[Build] FAILED") &&
        !log.Contains("[Build & Run]"), "Cancellation transcript");
    Check(SpinWait.SpinUntil(() => HasExited(pid), TimeSpan.FromSeconds(3)), "Compiler child still running");
    Check(File.ReadAllText(oldPlayer) == "previous player" &&
        !Directory.EnumerateDirectories(output.Folder, ".xengine-build-*").Any(), "Overwrite staging");
    Console.WriteLine("Compiler cancellation checks passed.");

    var first = BuildInvocationContext.FromProfile(project, settings, desktop, "NewOutput");
    var freshOutput = DesktopBuildOutput.Resolve(first);
    using (var staging = freshOutput.BeginStaging(first, overwrite: false))
        File.WriteAllText(Path.Combine(staging.Folder, "partial"), "interrupted publish");
    Check(!Directory.EnumerateFileSystemEntries(freshOutput.Folder).Any(), "First build blocked retry");

    var package = new AssetBundleCollectorPackage
    {
        Groups = [new() { Collectors = [new() { CollectPath = scene.Path }, new() { CollectPath = "Settings" }] }]
    };
    var packing = new BuildProgress();
    int transformed = 0;
    try
    {
        AssetBundleBuilder.Build(package, new AssetBundleBuildOptions
        {
            OutputRoot = Path.Combine(project.RootPath, "Bundles"),
            CancellationToken = packing.CancellationToken,
            PayloadTransform = (_, payload) => { transformed++; packing.Cancel(); return payload; }
        });
        throw new Exception("Canceled bundle was published");
    }
    catch (OperationCanceledException ex) when (ex.CancellationToken == packing.CancellationToken)
    {
        Check(transformed == 1, "Unexpected bundle payload count");
    }
    Console.WriteLine("Bundle cancellation checks passed.");

    // A pipeline can return normally even after cancellation. Never launch that output.
    var pipeline = new ProbePipeline(cancelFirst: true);
    var canceled = new BuildProgress();
    ProjectBuilder.ProcessBuild(project.RootPath, pipeline, settings, output.Folder, canceled, andRun: true);
    Check(canceled.Result?.Canceled == true && !pipeline.Launched, "Canceled output was launched");
    var next = new BuildProgress();
    ProjectBuilder.ProcessBuild(project.RootPath, pipeline, settings, output.Folder, next, andRun: false);
    next.Cancel();
    Check(next.Result?.Success == true && !next.CancellationToken.IsCancellationRequested &&
        !PlayerBuildLifecycle.IsPlayerBuildInProgress, "Rebuild or late cancellation");
    Console.WriteLine("Build cancellation checks passed.");

    if (args.Contains("--publish"))
    {
        File.WriteAllText(Path.Combine(project.RootPath, "Directory.Build.targets"), "<Project />");
        EditorRegistries.GetSettings<AssetBundleCollectorSetting>().Packages = [package];
        var retry = ProjectBuilder.StartBuildAsync(first, andRun: false);
        Check(SpinWait.SpinUntil(() => retry.IsComplete, TimeSpan.FromMinutes(5)), "Retry timed out");
        Check(retry.Result?.Success == true && retry.Result.OutputPath == freshOutput.Folder &&
            freshOutput.HasPlayer(freshOutput.Folder) &&
            !Directory.EnumerateDirectories(freshOutput.Folder, ".xengine-build-*").Any(),
            retry.Result?.Errors ?? "Player not published");
        Console.WriteLine("Desktop publish after cancellation checks passed.");
    }
}
finally
{
    db?.Dispose();
    Project.CloseCurrent();
    root.Delete(recursive: true);
}

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static bool HasExited(int pid)
{
    try { using var process = Process.GetProcessById(pid); return process.HasExited; }
    catch (ArgumentException) { return true; }
}

// No parameterless constructor: this test double must not be picked by editor discovery.
sealed class ProbePipeline(bool cancelFirst) : DesktopBuildPipeline
{
    private bool _first = cancelFirst;
    internal bool Launched;

    public override Task<BuildResult> BuildAsync(BuildInvocationContext context,
        BuildProgress? progress = null, CancellationToken cancellation = default)
    {
        if (progress == null || !cancellation.CanBeCanceled || cancellation != progress.CancellationToken)
            throw new Exception("Pipeline did not receive the active build token.");
        if (_first) progress.Cancel();
        _first = false;
        return Task.FromResult(new BuildResult { Success = true, OutputPath = context.Options.OutputDirectory });
    }

    public override Task<BuildLaunchResult> LaunchAsync(BuildLaunchRequest request, CancellationToken cancellation = default)
    {
        Launched = true;
        throw new Exception("Unexpected launch.");
    }
}
