// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

using XEngine.Echo;
using XEngine.Editor.Core;
using XEngine.Editor.Build.Android;
using XEngine.Editor.Build.Profiles;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Build;
using XEngine.Editor.Projects.Scripting;
using XEngine.Editor.Projects.Settings;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.Runtime;

namespace XEngine.Editor.Build;

/// <summary>
/// Main class that should handle build starting/logging.
/// It also supports starting the build as a separate process and receive logs from that.
/// </summary>
public static class ProjectBuilder
{
    public static void BuildLog(string message, LogSeverity severity = LogSeverity.Normal)
    {
        if (Program.BuildMode)
        {
            var logMessage = new BuildSettingsPanel.BuildStatusReport()
            {
                Severity = severity,
                Type = BuildSettingsPanel.BuildStatusReport.BuildStatusReportType.Info,
                Message = message,
            };
            var serializedOutput = Serializer.Serialize(logMessage).WriteToString();
            string serializedBase64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(serializedOutput));
            Console.WriteLine(serializedBase64);
        }
        else
        {
            switch (severity)
            {
                case LogSeverity.Error:
                    Runtime.Debug.LogError(message);
                    break;
                case LogSeverity.Warning:
                    Runtime.Debug.LogWarning(message);
                    break;
                case LogSeverity.Success:
                    Runtime.Debug.LogSuccess(message);
                    break;
                default:
                    Runtime.Debug.Log(message);
                    break;
            }
        }
    }

    public static void BuildProgressLog(string message, float progress, LogSeverity severity = LogSeverity.Normal)
    {
        if (Program.BuildMode)
        {
            var logMessage = new BuildSettingsPanel.BuildStatusReport()
            {
                Severity = severity,
                Type = BuildSettingsPanel.BuildStatusReport.BuildStatusReportType.Progress,
                Message = message,
                Progress = progress
            };
            var serializedOutput = Serializer.Serialize(logMessage).WriteToString();
            string serializedBase64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(serializedOutput));
            Console.WriteLine(serializedBase64);
        }
        else
        {
            switch (severity)
            {
                case LogSeverity.Error:
                    Runtime.Debug.LogError(message);
                    break;
                case LogSeverity.Warning:
                    Runtime.Debug.LogWarning(message);
                    break;
                case LogSeverity.Success:
                    Runtime.Debug.LogSuccess(message);
                    break;
                default:
                    Runtime.Debug.Log(message);
                    break;
            }
        }
    }

    public static void ProcessBuildLog(object sender, DataReceivedEventArgs args)
    {
        if (!string.IsNullOrEmpty(args.Data))
        {
            try
            {
                var serializedData = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(args.Data));
                var echoData = EchoObject.ReadFromString(serializedData);
                var logData = Serializer.Deserialize<BuildSettingsPanel.BuildStatusReport>(echoData);

                if (logData != null)
                {
                    BuildSettingsPanel.BuildState = logData.Message;
                    if (logData.Type == BuildSettingsPanel.BuildStatusReport.BuildStatusReportType.Progress)
                        BuildSettingsPanel.BuildProgress = logData.Progress;

                    switch (logData.Severity)
                    {
                        case LogSeverity.Error:
                            Runtime.Debug.LogError(logData.Message);
                            break;
                        case LogSeverity.Warning:
                            Runtime.Debug.LogWarning(logData.Message);
                            break;
                        case LogSeverity.Success:
                            Runtime.Debug.LogSuccess(logData.Message);
                            break;
                        default:
                            Runtime.Debug.Log(logData.Message);
                            break;
                    }
                }
            }
            catch (System.Exception ex)
            {
                Console.WriteLine(ex.Message);
            }
        }
    }

    /// <summary>
    /// Runs the build as a separate process that runs separate from the main editor process.
    /// To do, it launches the editor with build arguments to trigger an automatic build of the project.
    /// </summary>
    /// <param name="outputPath">The output path for the build.</param>
    /// <returns></returns>
    public static BuildProgress StartBuildProcess(string? outputPath)
    {
        BuildProgress progress = null;
        // Ask for output folder
        EditorApplication.OpenFileDialog(FileDialogMode.SelectFolder, outputPath => {
            {
                ProcessStartInfo psi = new ProcessStartInfo()
                {
                    FileName = Environment.ProcessPath!,
                    Arguments = $"-build \"{Project.Current.RootPath}\" -o \"{outputPath}\"",

                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                };
                var process = new System.Diagnostics.Process()
                {
                    StartInfo = psi,
                    EnableRaisingEvents = true,
                };
                progress = new BuildProgress();
                IDisposable buildScope = PlayerBuildLifecycle.Begin();
                bool processStarted = false;
                try
                {
                    ConsolePanel.OnPlayerBuildStarted();
                    Runtime.Debug.Log($"{Project.Current.RootPath}");
                    Runtime.Debug.Log($"{outputPath}");
                    process.Exited += (_, _) => buildScope.Dispose();
                    process.OutputDataReceived += ProcessBuildLog;
                    processStarted = process.Start();
                    if (!processStarted)
                        throw new InvalidOperationException("The player build process did not start.");
                    process.BeginOutputReadLine();
                }
                catch
                {
                    if (!processStarted) buildScope.Dispose();
                    throw;
                }
            }
        }, outputPath);

        return progress;
    }

    /// <summary>Most recent completed <see cref="BuildReport"/> in this editor session.</summary>
    public static BuildReport? LastBuildReport { get; private set; }

    /// <summary>Fired whenever a player build finishes and produces a <see cref="BuildReport"/>.</summary>
    public static event Action<BuildReport>? BuildReportCompleted;

    public static BuildProgress StartBuildAsync(bool andRun, string? outputPath)
    {
        BuildSettings? settings;
        try
        {
            settings = EditorRegistries.GetSettings<BuildSettings>();
        }
        catch
        {
            Runtime.Debug.LogError("BuildSettings not found.");

            return null;
        }

        Project? project = Project.Current;
        if (project == null) return null;

        BuildInvocationContext context = BuildInvocationContext.FromActive(project, settings, outputPath);
        return StartBuildAsync(context, andRun);
    }

    /// <summary>
    /// Start a player build targeting <paramref name="targetProfile"/> without switching
    /// <see cref="BuildSettings.ActiveProfileGuid"/> or triggering editor script recompilation.
    /// </summary>
    public static BuildProgress StartBuildAsync(BuildProfileHandle targetProfile, bool andRun, string? outputPath = null)
    {
        BuildSettings? settings;
        try
        {
            settings = EditorRegistries.GetSettings<BuildSettings>();
        }
        catch
        {
            Runtime.Debug.LogError("BuildSettings not found.");
            return null;
        }

        Project? project = Project.Current;
        if (project == null) return null;

        BuildInvocationContext context = BuildInvocationContext.FromProfile(project, settings, targetProfile, outputPath);
        return StartBuildAsync(context, andRun);
    }

    /// <summary>
    /// Start a player build targeting <paramref name="pipelineId"/> without switching the active
    /// profile in <see cref="BuildSettings"/>.
    /// </summary>
    public static BuildProgress StartBuildForPipelineAsync(string pipelineId, bool andRun, string? outputPath = null)
    {
        BuildSettings? settings;
        try
        {
            settings = EditorRegistries.GetSettings<BuildSettings>();
        }
        catch
        {
            Runtime.Debug.LogError("BuildSettings not found.");
            return null;
        }

        Project? project = Project.Current;
        if (project == null) return null;

        BuildInvocationContext context = BuildInvocationContext.FromPipeline(project, settings, pipelineId, outputPath);
        return StartBuildAsync(context, andRun);
    }

    public static BuildProgress StartBuildAsync(BuildInvocationContext context, bool andRun)
        => StartBuildAsync(context, andRun, null);

    internal static BuildProgress StartBuildAsync(BuildInvocationContext context, bool andRun, DesktopBuildOutput? overwrite)
    {
        ArgumentNullException.ThrowIfNull(context);

        string destination = context.Options.OutputDirectory;
        if (string.IsNullOrWhiteSpace(destination)) return null;

        var pipeline = ResolvePipelineById(context.PipelineId);
        var progress = new BuildProgress();

        var assetSettings = EditorRegistries.GetSettings<AssetSettings>();
        IDisposable buildScope = PlayerBuildLifecycle.Begin();
        try
        {
            // The editor must keep pumping input even when asset loading is synchronous.
            if (!Program.BuildMode || assetSettings?.AsyncAssetLoading == true)
            {
                System.Threading.Tasks.Task task = System.Threading.Tasks.Task.Run(() =>
                {
                    ProcessBuild(context, pipeline, destination, progress, andRun, buildScope, overwrite);
                });

                if (Program.BuildMode)
                {
                    task.Wait();
                }
            }
            else
            {
                ProcessBuild(context, pipeline, destination, progress, andRun, buildScope, overwrite);
            }
        }
        catch
        {
            buildScope.Dispose();
            throw;
        }

        return progress;
    }

    public static void ProcessBuild(string projectPath, BuildPipeline pipeline, BuildSettings settings, string outputPath, BuildProgress progress, bool andRun)
    {
        Project? project = Project.Current;
        BuildInvocationContext? context = project != null
            ? BuildInvocationContext.FromPipeline(project, settings, pipeline.Id, outputPath)
            : null;
        ProcessBuildCore(context, projectPath, settings, pipeline, outputPath, progress, andRun, PlayerBuildLifecycle.Begin());
    }

    private static void ProcessBuild(BuildInvocationContext context, BuildPipeline pipeline,
        string outputPath, BuildProgress progress, bool andRun, IDisposable buildScope, DesktopBuildOutput? overwrite)
        => ProcessBuildCore(context, context.Project.RootPath, context.Settings, pipeline, outputPath, progress, andRun, buildScope, overwrite);

    private static void ProcessBuildCore(BuildInvocationContext? context, string projectPath, BuildSettings settings,
        BuildPipeline pipeline, string outputPath, BuildProgress progress, bool andRun, IDisposable buildScope, DesktopBuildOutput? overwrite = null)
    {
        using (buildScope)
        {
            long start = Stopwatch.GetTimestamp();
            var cancellation = progress.CancellationToken;
            void ReportStage(string message, float value)
            {
                cancellation.ThrowIfCancellationRequested();
                BuildProgressLog($"[Build] [{Stopwatch.GetElapsedTime(start).TotalSeconds:F1}s] {message}", value);
                RequestBuildRepaint();
            }

            // MSBuild repeats diagnostics in its summary. Keep every line in the transcript,
            // but avoid evicting earlier stages from the Console's bounded message store.
            var warnings = new HashSet<string>(StringComparer.Ordinal);
            void ReportCompilerOutput(string line, LogSeverity severity)
            {
                if (severity == LogSeverity.Warning)
                {
                    lock (warnings)
                    {
                        if (!warnings.Add(line)) return;
                    }
                }
                BuildLog("[Build] " + line, severity);
                RequestBuildRepaint();
            }

            var report = new BuildReport
            {
                Summary = new BuildSummary
                {
                    Target = BuildReport.ResolveTarget(pipeline.Id),
                    PipelineId = pipeline.Id,
                    DisplayName = pipeline.DisplayName,
                    ProfileName = context?.Profile?.Name ?? settings.ActivePipelineId ?? pipeline.DisplayName,
                    ProjectPath = projectPath,
                    OutputPath = outputPath,
                    BuildStartedAtUtc = DateTimeOffset.UtcNow,
                    IsDevelopment = context?.Options.Config == BuildConfiguration.Debug || settings.Config == BuildConfiguration.Debug,
                },
            };

            BuildResult result;
            progress.OnLog += ReportStage;
            progress.CompilerOutput += ReportCompilerOutput;
            using IDisposable reportScope = BuildPipeline.BeginBuildReportScope(report);
            try
            {
                ConsolePanel.OnPlayerBuildStarted();
                string targetLabel = context?.CacheSpec?.DisplayName ?? pipeline.Id;
                progress.Log($"Starting {pipeline.DisplayName} build ({targetLabel}) to {outputPath}...", 0f);

                using (report.BeginStep("Preprocess Build Callbacks"))
                    BuildCallbackDispatcher.RunPreprocessBuild(report, cancellation);

                if (context?.CacheSpec != null && XEngine.Editor.Build.PlatformCache.PlatformCacheManager.Current is { } cacheManager)
                {
                    using (report.BeginStep("Flush Platform Cache"))
                    {
                        progress.Log($"Waiting for platform cache '{context.CacheSpec.DisplayName}'...", 0.02f);
                        cacheManager.FlushTargetAsync(context.CacheSpec.TargetKey, cancellation).GetAwaiter().GetResult();
                    }
                }

                // Keep compilation and post-processing isolated from existing files in
                // the destination, including for headless builds.
                cancellation.ThrowIfCancellationRequested();
                var desktopOutput = context != null && pipeline.GetType() == typeof(DesktopBuildPipeline)
                    ? overwrite ?? DesktopBuildOutput.Resolve(context) : null;
                using var staging = desktopOutput?.BeginStaging(context!, overwrite: overwrite != null);
                using (report.BeginStep($"{pipeline.DisplayName} Pipeline"))
                {
                    if (staging != null)
                        result = ((DesktopBuildPipeline)pipeline).BuildStagedAsync(context!, staging, progress, cancellation)
                            .GetAwaiter().GetResult();
                    else
                        result = context != null
                            ? pipeline.BuildAsync(context, progress, cancellation).GetAwaiter().GetResult()
                            : pipeline.BuildAsync(projectPath, settings, outputPath, progress, cancellation).GetAwaiter().GetResult();
                }
                cancellation.ThrowIfCancellationRequested();
                if (result.Success)
                {
                    report.Summary.OutputPath = result.OutputPath;
                    report.Summary.AssetCount = result.AssetCount;
                    using (report.BeginStep("Legacy BuildPostProcessor Hooks"))
                    {
                        var postErrors = BuildPostProcessor.RunAll(new BuildPostContext
                        {
                            ProjectPath = projectPath,
                            OutputDirectory = result.OutputPath,
                            Platform = pipeline.Id,
                            CancellationToken = cancellation,
                        });
                        if (postErrors.Count > 0)
                        {
                            result.Success = false;
                            result.Errors = string.Join(Environment.NewLine, postErrors);
                        }
                    }
                }
                if (result.Success)
                {
                    using (report.BeginStep("Postprocess Build Callbacks"))
                        BuildCallbackDispatcher.RunPostprocessBuild(report, cancellation);
                }
                progress.StopAcceptingCancellation();
                cancellation.ThrowIfCancellationRequested();
                if (staging != null)
                {
                    if (result.Success) staging.Publish();
                    result.OutputPath = desktopOutput!.Folder;
                    report.Summary.OutputPath = result.OutputPath;
                }
                if (andRun && result.Success)
                    result = LaunchBuildResult(context, projectPath, pipeline, result, settings, progress);
            }
            catch (BuildFailedException bfex)
            {
                progress.StopAcceptingCancellation();
                report.AddMessage(BuildMessageSeverity.Error, bfex.Message);
                result = new BuildResult { Errors = bfex.Message };
            }
            catch (Exception ex)
            {
                progress.StopAcceptingCancellation();
                if (!cancellation.IsCancellationRequested)
                    report.AddMessage(BuildMessageSeverity.Error, ex.Message);
                result = cancellation.IsCancellationRequested
                    ? new BuildResult { Canceled = true }
                    : new BuildResult { Errors = ex.ToString() };
            }
            finally
            {
                progress.OnLog -= ReportStage;
                progress.CompilerOutput -= ReportCompilerOutput;
            }

            // Include cache preparation, post-processors and Build & Run in the same clock.
            result.Duration = Stopwatch.GetElapsedTime(start);
            report.Summary.BuildEndedAtUtc = DateTimeOffset.UtcNow;
            report.Summary.TotalTimeSeconds = result.Duration.TotalSeconds;
            report.Summary.Result = result.Canceled ? BuildOutcome.Cancelled
                : result.Success ? BuildOutcome.Succeeded : BuildOutcome.Failed;
            report.Summary.AssetCount = result.AssetCount;
            if (!string.IsNullOrWhiteSpace(result.OutputPath))
                report.Summary.OutputPath = result.OutputPath;
            if (result.Success)
                report.ScanOutputDirectory();
            result.Report = report;
            LastBuildReport = report;
            try
            {
                if (!string.IsNullOrWhiteSpace(projectPath) && Directory.Exists(projectPath))
                    report.SaveToProjectLibrary(projectPath);
                if (!string.IsNullOrWhiteSpace(Program.BuildReportPath))
                    report.Save(Program.BuildReportPath);
            }
            catch { }
            try { BuildReportCompleted?.Invoke(report); } catch { }
            if (!result.Success && !result.Canceled && string.IsNullOrWhiteSpace(result.Errors))
            {
                string errors = progress.ToString(LogSeverity.Error).Trim();
                result.Errors = errors.Length > 0 ? errors : $"{pipeline.Id} returned no error details.";
            }
            string elapsed = $"{result.Duration.TotalSeconds:F1}s";
            string summary = result.Canceled
                ? $"[Build] CANCELED ({elapsed})"
                : result.Success
                ? $"[Build] SUCCESS ({elapsed}): {result.AssetCount} assets -> {result.OutputPath}"
                : $"[Build] FAILED ({elapsed}): {result.Errors}";
            var severity = result.Canceled ? LogSeverity.Normal : result.Success ? LogSeverity.Success : LogSeverity.Error;
            progress.Log(summary, severity);
            result.LogPath = WriteBuildLog(projectPath, progress, pipeline is DesktopBuildPipeline ? null : result.Log);
            if (Program.BuildMode)
                Environment.ExitCode = result.Success ? 0 : 1;
            progress.Complete(result);
            BuildLog(result.LogPath == null ? summary : $"{summary}\nLog: {result.LogPath}", severity);
            RequestBuildRepaint();
        }
    }

    private static BuildResult LaunchBuildResult(
        BuildInvocationContext? context,
        string projectPath,
        BuildPipeline pipeline,
        BuildResult result,
        BuildSettings settings,
        BuildProgress progress)
    {
        BuildLaunchResult launch = pipeline.LaunchAsync(new BuildLaunchRequest
        {
            Context = context,
            ProjectPath = projectPath,
            Settings = settings,
            Build = result,
            Progress = progress,
        }).GetAwaiter().GetResult();

        if (launch.Handled)
        {
            if (!string.IsNullOrWhiteSpace(launch.Diagnostics))
                progress.Log(launch.Diagnostics, launch.Success ? LogSeverity.Normal : LogSeverity.Error);
            progress.Log("[Build & Run] " + launch.Message, launch.Success ? LogSeverity.Success : LogSeverity.Error);
            if (!launch.Success)
            {
                result.Success = false;
                result.Errors = string.IsNullOrWhiteSpace(result.Errors)
                    ? launch.Message
                    : result.Errors + Environment.NewLine + launch.Message;
            }
            return result;
        }

        string exe = result.RelativeExecutablePath is { } relative
            ? Path.Combine(result.OutputPath, relative)
            : pipeline.GetExecutablePath(result.OutputPath, settings);
        if (!File.Exists(exe))
        {
            result.Success = false;
            result.Errors = $"Player executable not found: {exe}";
            return result;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true });
            progress.Log("[Build & Run] Launched " + Path.GetFileName(exe) + ".", LogSeverity.Success);
        }
        catch (Exception exception)
        {
            result.Success = false;
            result.Errors = "Failed to launch: " + exception.Message;
        }
        return result;
    }

    private static int s_repaintQueued;

    private static void RequestBuildRepaint()
    {
        if (Program.BuildMode || EditorApplication.Instance == null ||
            System.Threading.Interlocked.Exchange(ref s_repaintQueued, 1) != 0) return;
        XEngine.Async.XTask.Post(static () =>
        {
            System.Threading.Interlocked.Exchange(ref s_repaintQueued, 0);
            EditorApplication.Instance?.InvalidateSurface(EditorSurfaceDirtyReason.ExplicitRepaint);
        });
    }

    private static string? WriteBuildLog(string projectPath, BuildProgress progress, string? platformLog)
    {
        try
        {
            string directory = Path.Combine(projectPath, "Logs");
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, "PlayerBuild.log");
            using var writer = new StreamWriter(path, append: false);
            foreach (var entry in progress.GetEntries())
                writer.WriteLine($"[{entry.Timestamp:HH:mm:ss.fff}] [{entry.Severity}] {entry.Message}");
            if (!string.IsNullOrWhiteSpace(platformLog))
                writer.WriteLine(platformLog);
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            BuildLog($"[Build] Could not save PlayerBuild.log: {ex.Message}", LogSeverity.Warning);
            return null;
        }
    }

    /// <summary>
    /// Selects the build pipeline to run based on <see cref="BuildSettings.ActivePipelineId"/>.
    /// This mirrors the reflection scan in <see cref="BuildSettingsPanel.GetBuildPlatforms"/> so the
    /// CLI/ProjectBuilder and the Build panel always agree. A blank id falls back to the desktop
    /// pipeline for back-compat with projects saved before multi-platform support; an unknown id
    /// is a hard error rather than a silent desktop build.
    /// </summary>
    internal static BuildPipeline ResolvePipeline(BuildSettings settings)
        => ResolvePipelineById(settings.ActivePipelineId ?? "");

    internal static BuildPipeline ResolvePipelineById(string wanted)
    {
        wanted ??= "";

        // First registered non-abstract BuildPipeline subclass whose Id matches.
        foreach (var type in ScriptAssemblyManager.GetAllTypes())
        {
            if (!type.IsSubclassOf(typeof(BuildPipeline)) || type.IsAbstract)
                continue;

            BuildPipeline? instance = null;
            try { instance = Activator.CreateInstance(type) as BuildPipeline; }
            catch { continue; }
            if (instance == null)
                continue;

            if (string.IsNullOrEmpty(wanted))
            {
                // Back-compat: no persisted selection -> desktop is the historical default.
                if (type == typeof(DesktopBuildPipeline))
                    return instance;
                continue;
            }

            if (string.Equals(instance.Id, wanted, StringComparison.OrdinalIgnoreCase))
                return instance;
        }

        if (string.IsNullOrEmpty(wanted))
            return new DesktopBuildPipeline();

        throw new InvalidOperationException(
            $"Unknown or unavailable build pipeline id '{wanted}'. " +
            "Select a platform in the Build panel or pass a valid --platform value.");
    }
}
