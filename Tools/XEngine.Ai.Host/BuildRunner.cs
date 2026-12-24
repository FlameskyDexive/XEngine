using System.Diagnostics;
using System.ComponentModel;
using System.Security.Cryptography;
using System.Text.Json;
using XEngine.Ai.Protocol;

namespace XEngine.Ai.Host;

/// <summary>
/// ★ Layer 1 (B2) — Spawns engine processes for build and headless-run, capturing structured
/// results. For B2 these are synchronous (the Host's own operation store is a follow-up); a long build
/// blocks the tool call but returns a clean structured result. Build uses the editor's existing
/// <c>--buildmode</c> CLI; headless run uses the built player / a sample's headless entry.
///
/// <para>The editor exe is resolved from the Host's own directory neighbourhood (a published editor
/// build) or an explicit <c>--editor</c> path. When not found the tool reports a clear error rather
/// than a silent failure.</para>
/// </summary>
internal static class BuildRunner
{
    private const int TailBytes = 4 * 1024;

    /// <summary>Build a project via <c>XEngine.Editor --buildmode &lt;project&gt; -o &lt;output&gt;</c>.</summary>
    /// <param name="buildProfile">
    /// Optional <c>.buildprofile</c> asset to build (name, project relative path or asset GUID). When
    /// omitted the editor builds whichever profile the project has marked active.
    /// </param>
    /// <param name="platform">
    /// Optional pipeline override (<c>desktop</c>, <c>android</c>, <c>ios</c>, <c>harmonyos</c>, <c>web</c>). Only
    /// meaningful without <paramref name="buildProfile"/>, which already carries a platform.
    /// </param>
    public static async Task<ProcessRunResult> BuildAsync(
        string editorExe,
        string projectRoot,
        string outputDir,
        string? buildProfile = null,
        string? platform = null,
        CancellationToken cancellationToken = default)
    {
        if (ProjectGate.Occupied(projectRoot))
            throw new EditorFailure("PROJECT_BUSY", "build", "Save and close the editor before building.");
        string args = BuildArguments(projectRoot, outputDir, buildProfile, platform);
        return await RunAsync(editorExe, args, "build", outputDir, cancellationToken);
    }

    /// <summary>The <c>XEngine.Editor</c> command line a build tool call turns into.</summary>
    internal static string BuildArguments(string projectRoot, string outputDir, string? buildProfile, string? platform)
    {
        string args = $"--buildmode \"{projectRoot}\" -o \"{outputDir}\"";
        if (!string.IsNullOrWhiteSpace(buildProfile)) args += $" --build-profile \"{buildProfile}\"";
        if (!string.IsNullOrWhiteSpace(platform)) args += $" --platform \"{platform}\"";
        return args;
    }

    /// <summary>
    /// Run a built player headlessly. The player exe is expected at <paramref name="playerExe"/>; it
    /// honours the engine's headless flags. This is the offline equivalent of Game.RunHeadless.
    /// </summary>
    public static async Task<ProcessRunResult> RunHeadlessAsync(
        string playerExe,
        string? scene,
        int maxFrames,
        int maxSeconds,
        double? fixedDeltaSeconds = null,
        string? inputScript = null,
        int? seed = null,
        bool stopOnError = false,
        string? telemetryPath = null,
        CancellationToken cancellationToken = default)
    {
        var argParts = new List<string> { "--headless" };
        if (scene is not null) argParts.Add($"--scene \"{scene}\"");
        if (maxFrames > 0) argParts.Add($"--max-frames {maxFrames}");
        if (maxSeconds > 0) argParts.Add($"--max-seconds {maxSeconds}");
        if (fixedDeltaSeconds is > 0) argParts.Add($"--fixed-delta {fixedDeltaSeconds.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        if (!string.IsNullOrWhiteSpace(inputScript)) argParts.Add($"--input-script \"{inputScript}\"");
        if (seed.HasValue) argParts.Add($"--seed {seed.Value}");
        if (stopOnError) argParts.Add("--stop-on-error");
        if (!string.IsNullOrWhiteSpace(telemetryPath)) argParts.Add($"--telemetry \"{telemetryPath}\"");
        return await RunAsync(playerExe, string.Join(' ', argParts), "headless-run", null, cancellationToken);
    }

    public static async Task<CaptureResult> CaptureAsync(
        string playerExe,
        string outputDirectory,
        int frames,
        int fps,
        int width,
        int height,
        string? inputScript,
        bool encodeVideo,
        bool requireVideo,
        int? seed = null,
        string? telemetryPath = null,
        CancellationToken cancellationToken = default)
    {
        string directory = Path.GetFullPath(outputDirectory);
        Directory.CreateDirectory(directory);
        int requestedFrames = Math.Max(1, frames);
        int captureFps = Math.Max(1, fps);
        int captureWidth = Math.Max(1, width);
        int captureHeight = Math.Max(1, height);
        var args = new List<string>
        {
            "--headless", "--capture-dir", $"\"{directory}\"",
            "--capture-frames", requestedFrames.ToString(),
            "--capture-fps", captureFps.ToString(),
            "--capture-width", captureWidth.ToString(),
            "--capture-height", captureHeight.ToString(),
        };
        if (!string.IsNullOrWhiteSpace(inputScript)) args.AddRange(["--input-script", $"\"{inputScript}\""]);
        if (seed.HasValue) args.AddRange(["--seed", seed.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        if (!string.IsNullOrWhiteSpace(telemetryPath)) args.AddRange(["--telemetry", $"\"{telemetryPath}\""]);
        ProcessRunResult run = await RunAsync(playerExe, string.Join(' ', args), "capture", directory, cancellationToken);

        string[] framePaths = Directory.Exists(directory)
            ? Directory.GetFiles(directory, "frame-*.png").OrderBy(static p => p, StringComparer.Ordinal).ToArray()
            : [];
        string? videoPath = null;
        string videoStatus = "disabled";
        string? error = run.Succeeded ? null : run.OutputTail;
        if (encodeVideo || requireVideo)
        {
            videoStatus = "unavailable";
            string candidate = Path.Combine(directory, "capture.mp4");
            try
            {
                var ffmpeg = new ProcessStartInfo
                {
                    FileName = "ffmpeg",
                    Arguments = $"-y -framerate {captureFps} -i \"{Path.Combine(directory, "frame-%06d.png")}\" -c:v libx264 -pix_fmt yuv420p \"{candidate}\"",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                using var process = Process.Start(ffmpeg);
                if (process is not null)
                {
                    await process.WaitForExitAsync(cancellationToken);
                    if (process.ExitCode == 0 && File.Exists(candidate))
                    {
                        videoPath = candidate;
                        videoStatus = "encoded";
                    }
                    else if (requireVideo)
                    {
                        error = "ffmpeg failed to encode capture.mp4.";
                        videoStatus = "failed";
                    }
                    else
                    {
                        videoStatus = "failed";
                    }
                }
                else if (requireVideo)
                {
                    error = "ffmpeg could not be started.";
                    videoStatus = "failed";
                }
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
            {
                if (requireVideo) error = "ffmpeg is required but was not available: " + ex.Message;
                videoStatus = "unavailable";
            }
        }

        bool succeeded = run.Succeeded && framePaths.Length == requestedFrames && (error is null || !requireVideo);
        string? firstHash = framePaths.Length == 0 ? null : HashFile(framePaths[0]);
        string? lastHash = framePaths.Length == 0 ? null : HashFile(framePaths[^1]);
        return new CaptureResult(succeeded, directory, requestedFrames, framePaths.Length, captureWidth, captureHeight, captureFps,
            videoPath, videoStatus, framePaths, error, firstHash, lastHash);
    }

    private static string HashFile(string path)
        => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    private static async Task<ProcessRunResult> RunAsync(
        string exe, string args, string label, string? outputPath, CancellationToken cancellationToken)
    {
        if (!File.Exists(exe))
        {
            // ★ P1-6: actionable hint. The most common cause is passing the project root instead of the
            // published editor exe; tell the AI exactly what shape of path to supply.
            throw new FileNotFoundException(
                $"Executable not found: {exe}. The --editor argument must be the absolute path to a " +
                "published XEngine.Editor executable (e.g. C:/xengine/bin/XEngine.Editor.exe), not the " +
                "project root. Publish with 'dotnet publish XEngine.Editor -c Release' first.", exe);
        }

        var psi = new ProcessStartInfo
        {
            FileName = exe,
            Arguments = args,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        var sw = Stopwatch.StartNew();
        using var process = new Process { StartInfo = psi };
        process.Start();

        // Read both streams fully (prevents deadlock when the child fills its stdout/stderr pipe).
        var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        sw.Stop();

        string combined = await stdout + "\n" + await stderr;
        string tail = combined.Length > TailBytes ? combined[(combined.Length - TailBytes)..] : combined;

        return new ProcessRunResult(
            Command: $"{label}: {Path.GetFileName(exe)} {args}",
            Succeeded: process.ExitCode == 0,
            ExitCode: process.ExitCode,
            DurationMs: sw.ElapsedMilliseconds,
            OutputPath: outputPath,
            OutputTail: tail.Trim());
    }
}
