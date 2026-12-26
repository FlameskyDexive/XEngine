// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using XEngine.Editor.Build.Profiles;
using XEngine.Runtime;

namespace XEngine.Editor.Build;

/// <summary>
/// Prepares a player-conditioned <c>XEngine.Runtime</c> managed payload for Desktop Player builds
/// (CoreCLR and NativeAOT) with only the selected graphics backends, offline-shader-only runtime
/// (no Slang/DXC/GLSL compilers), no editor-only embedded icons, no lightmap unwrapper, and
/// optional FFmpeg video bindings. Falls back to <see langword="null"/> when running from an
/// installed Editor without engine sources or prebuilt desktop payloads.
/// </summary>
internal static class DesktopRuntimePayloadBuilder
{
    private const string PrebuiltPayloadSubdir = "payloads";
    private const string DesktopPayloadSubdir = "desktop";

    internal static string GetCacheKey(
        string runtimeIdentifier,
        DesktopGraphicsBackends backends,
        bool includeVideoCodecs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runtimeIdentifier);

        var tags = new List<string>(6);
        if (backends.HasFlag(DesktopGraphicsBackends.Vulkan)) tags.Add("vk");
        if (backends.HasFlag(DesktopGraphicsBackends.Direct3D12)) tags.Add("d3d12");
        if (backends.HasFlag(DesktopGraphicsBackends.Direct3D11)) tags.Add("d3d11");
        if (backends.HasFlag(DesktopGraphicsBackends.OpenGL)) tags.Add("gl");
        if (backends.HasFlag(DesktopGraphicsBackends.Metal)) tags.Add("mtl");
        if (backends.HasFlag(DesktopGraphicsBackends.WebGPU)) tags.Add("wgpu");
        string backendTag = tags.Count > 0 ? string.Join("-", tags) : "none";
        string videoTag = includeVideoCodecs ? "video" : "novideo";
        return $"{runtimeIdentifier.Trim().ToLowerInvariant()}-{backendTag}-{videoTag}";
    }

    internal static string? ResolvePrebuiltPayloadDirectory(string? editorDirectory, string cacheKey)
    {
        if (string.IsNullOrWhiteSpace(editorDirectory) || string.IsNullOrWhiteSpace(cacheKey))
            return null;

        string fullEditorDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(editorDirectory));
        string direct = Path.Combine(fullEditorDir, PrebuiltPayloadSubdir, DesktopPayloadSubdir, cacheKey);
        if (HasPayloadFiles(direct))
            return direct;

        if (string.Equals(Path.GetFileName(fullEditorDir), "MacOS", StringComparison.Ordinal) &&
            Path.GetDirectoryName(fullEditorDir) is { } contentsDir &&
            string.Equals(Path.GetFileName(contentsDir), "Contents", StringComparison.Ordinal))
        {
            string resources = Path.Combine(contentsDir, "Resources", PrebuiltPayloadSubdir, DesktopPayloadSubdir, cacheKey);
            if (HasPayloadFiles(resources))
                return resources;
        }

        return null;
    }

    internal static string? FindRuntimeProject(string? searchRoot, string? editorDirectory) =>
        FindAbove(searchRoot) ?? FindAbove(editorDirectory);

    internal static string[] BuildArguments(
        string projectPath,
        string outputDirectory,
        string intermediateRoot,
        string runtimeIdentifier,
        DesktopGraphicsBackends backends,
        bool includeVideoCodecs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(intermediateRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(runtimeIdentifier);

        string normalizedObj = Path.TrimEndingDirectorySeparator(Path.GetFullPath(intermediateRoot)) + Path.DirectorySeparatorChar;
        return
        [
            "build",
            projectPath,
            "-c", "Release",
            "-r", runtimeIdentifier,
            "-p:IsDesktopPlayerBuild=true",
            "-p:IsPlayerRuntimeBuild=true",
            "-p:XEngineIncludeVulkan=" + BoolLiteral(backends.HasFlag(DesktopGraphicsBackends.Vulkan)),
            "-p:XEngineIncludeD3D12=" + BoolLiteral(backends.HasFlag(DesktopGraphicsBackends.Direct3D12)),
            "-p:XEngineIncludeD3D11=" + BoolLiteral(backends.HasFlag(DesktopGraphicsBackends.Direct3D11)),
            "-p:XEngineIncludeOpenGL=" + BoolLiteral(backends.HasFlag(DesktopGraphicsBackends.OpenGL)),
            "-p:XEngineIncludeMetal=" + BoolLiteral(backends.HasFlag(DesktopGraphicsBackends.Metal)),
            "-p:XEngineIncludeWebGPU=" + BoolLiteral(backends.HasFlag(DesktopGraphicsBackends.WebGPU)),
            "-p:XEngineIncludeWebGL2=false",
            "-p:XEngineIncludeRuntimeShaderCompilers=false",
            "-p:XEngineIncludeVideo=" + BoolLiteral(includeVideoCodecs),
            "-p:CopyLocalLockFileAssemblies=true",
            "-p:GenerateDocumentationFile=false",
            "-p:XEngineEnableAnalyzers=false",
            "-p:DesktopPlayerIntermediateRoot=" + normalizedObj,
            "-o", outputDirectory,
            "--nologo",
            "-v:minimal",
        ];
    }

    internal static async Task<string?> TryPrepareAsync(
        string projectRoot,
        string runtimeIdentifier,
        DesktopGraphicsBackends backends,
        bool includeVideoCodecs,
        string? editorDirectory = null,
        BuildProgress? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(runtimeIdentifier);

        editorDirectory ??= Path.GetDirectoryName(typeof(DesktopRuntimePayloadBuilder).Assembly.Location);
        string cacheKey = GetCacheKey(runtimeIdentifier, backends, includeVideoCodecs);

        string? prebuilt = ResolvePrebuiltPayloadDirectory(editorDirectory, cacheKey);
        if (prebuilt != null)
        {
            progress?.Log($"[Build] Using prebuilt Desktop Runtime payload '{cacheKey}'.");
            return prebuilt;
        }

        string? runtimeProject = FindRuntimeProject(projectRoot, editorDirectory);
        if (runtimeProject == null)
        {
            progress?.Log($"[Build] No desktop Player runtime for '{cacheKey}' or engine sources found. " +
                "Using the full editor runtime, which may include extra graphics backends.", LogSeverity.Warning);
            return null;
        }

        string payloadRoot = Path.Combine(projectRoot, "Library", "XEnginePlayerRuntime");
        string outputDirectory = Path.Combine(payloadRoot, cacheKey);
        string intermediateRoot = Path.Combine(payloadRoot, ".obj", cacheKey);
        Directory.CreateDirectory(outputDirectory);

        progress?.Log($"[Build] Preparing player-conditioned Desktop Runtime ({cacheKey})...");
        string[] arguments = BuildArguments(
            runtimeProject,
            outputDirectory,
            intermediateRoot,
            runtimeIdentifier,
            backends,
            includeVideoCodecs);

        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            WorkingDirectory = Path.GetDirectoryName(runtimeProject)!,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        for (int i = 0; i < arguments.Length; i++)
            psi.ArgumentList.Add(arguments[i]);

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start dotnet process for Desktop Runtime payload build.");

        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        string stdout = await stdoutTask.ConfigureAwait(false);
        string stderr = await stderrTask.ConfigureAwait(false);

        if (process.ExitCode != 0)
        {
            string combined = string.IsNullOrWhiteSpace(stderr) ? stdout : stdout + Environment.NewLine + stderr;
            if (combined.Length > 8192)
                combined = combined[^8192..];
            throw new InvalidOperationException(
                $"Desktop player-conditioned XEngine.Runtime build failed ({cacheKey}):{Environment.NewLine}{combined}");
        }

        if (!HasPayloadFiles(outputDirectory))
            throw new InvalidDataException($"Desktop Runtime payload build '{cacheKey}' completed without XEngine.Runtime.dll.");

        return outputDirectory;
    }

    private static string BoolLiteral(bool value) => value ? "true" : "false";

    private static bool HasPayloadFiles(string directory) =>
        File.Exists(Path.Combine(directory, "XEngine.Runtime.dll"));

    private static string? FindAbove(string? start)
    {
        if (string.IsNullOrWhiteSpace(start))
            return null;
        string? directory = Path.GetFullPath(start);
        if (File.Exists(directory))
            directory = Path.GetDirectoryName(directory);
        while (directory != null)
        {
            string candidate = Path.Combine(directory, "XEngine.Runtime", "XEngine.Runtime.csproj");
            if (File.Exists(candidate))
                return candidate;
            directory = Path.GetDirectoryName(directory);
        }
        return null;
    }
}
