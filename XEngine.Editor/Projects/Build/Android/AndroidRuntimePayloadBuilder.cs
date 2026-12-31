// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace XEngine.Editor.Build.Android;

internal static class AndroidRuntimePayloadBuilder
{
    private const string PrebuiltPayloadSubdir = "payloads";
    private const string AndroidPayloadSubdir = "android";

    internal static async Task<string> BuildAsync(
        string searchRoot,
        string outputDirectory,
        string runtimeIdentifier,
        AndroidToolchainSnapshot toolchain,
        CancellationToken cancellationToken = default,
        bool enableWebGpu = false)
        => await BuildAsync(
            searchRoot,
            outputDirectory,
            runtimeIdentifier,
            toolchain,
            editorDirectory: Path.GetDirectoryName(typeof(AndroidRuntimePayloadBuilder).Assembly.Location),
            cancellationToken, enableWebGpu).ConfigureAwait(false);

    internal static async Task<string> BuildAsync(
        string searchRoot,
        string outputDirectory,
        string runtimeIdentifier,
        AndroidToolchainSnapshot toolchain,
        string? editorDirectory,
        CancellationToken cancellationToken = default,
        bool enableWebGpu = false)
    {
        Directory.CreateDirectory(outputDirectory);
        // The stock Android payload excludes WebGPU. Never silently substitute it.
        string? prebuiltDirectory = enableWebGpu ? null : ResolvePrebuiltPayloadDirectory(editorDirectory, runtimeIdentifier);
        if (prebuiltDirectory != null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CopyDirectory(prebuiltDirectory, outputDirectory);
            EnsurePayloadComplete(outputDirectory);
            return outputDirectory;
        }

        string projectPath = FindRuntimeProject(searchRoot, editorDirectory);
        var runner = new AndroidToolchainProcessRunner();
        string[] arguments =
        [
            "build",
            projectPath,
            "-c", "Release",
            "-r", runtimeIdentifier,
            "-p:IsAndroidTarget=true",
            // The player uses the same pure IL payload for all APK ABIs. The SDK
            // otherwise stamps it with the CPU of the first resolved RID.
            "-p:PlatformTarget=AnyCPU",
            "-p:XEngineIncludeWebGPU=" + (enableWebGpu ? "true" : "false"),
            "-p:AndroidIntermediateRoot=" + Path.Combine(outputDirectory, ".obj") + Path.DirectorySeparatorChar,
            "-p:CopyLocalLockFileAssemblies=true",
            "-o", outputDirectory,
            "--nologo",
            "-v:minimal",
        ];
        AndroidToolchainProcessResult result = await runner.RunAsync(
            toolchain.DotNetExecutable,
            arguments,
            Path.GetDirectoryName(projectPath)!,
            CreateEnvironment(toolchain),
            TimeSpan.FromMinutes(5),
            cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            string output = result.CombinedOutput;
            if (output.Length > 8192)
                output = output[^8192..];
            throw new InvalidOperationException(
                "Android-target XEngine.Runtime build failed:" + Environment.NewLine + output);
        }
        EnsurePayloadComplete(outputDirectory);
        return outputDirectory;
    }

    internal static string? ResolvePrebuiltPayloadDirectory(string? editorDirectory, string runtimeIdentifier)
    {
        if (string.IsNullOrWhiteSpace(editorDirectory) || string.IsNullOrWhiteSpace(runtimeIdentifier))
            return null;

        string fullEditorDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(editorDirectory));
        string? resolved = ResolvePrebuiltPayloadForRid(fullEditorDir, runtimeIdentifier);
        if (resolved != null)
            return resolved;

        // Release editors stage payloads/android/android-{arm64,x64}, whose pure-IL Vulkan-only
        // managed closure is identical for workload-free NativeAOT (linux-bionic-{arm64,x64}) and
        // accepted directly by AndroidManagedDependencyCollector.
        string? fallbackRid = runtimeIdentifier switch
        {
            "linux-bionic-arm64" => "android-arm64",
            "linux-bionic-x64" => "android-x64",
            _ => null,
        };
        return fallbackRid != null ? ResolvePrebuiltPayloadForRid(fullEditorDir, fallbackRid) : null;
    }

    private static string? ResolvePrebuiltPayloadForRid(string fullEditorDir, string runtimeIdentifier)
    {
        string direct = Path.Combine(fullEditorDir, PrebuiltPayloadSubdir, AndroidPayloadSubdir, runtimeIdentifier);
        if (HasPayloadFiles(direct))
            return direct;

        // Inside a macOS .app bundle, non-code payload data lives under Contents/Resources/ so
        // codesign --deep does not misclassify versioned directories as nested code bundles.
        if (string.Equals(Path.GetFileName(fullEditorDir), "MacOS", StringComparison.Ordinal) &&
            Path.GetDirectoryName(fullEditorDir) is { } contentsDir &&
            string.Equals(Path.GetFileName(contentsDir), "Contents", StringComparison.Ordinal))
        {
            string resources = Path.Combine(contentsDir, "Resources", PrebuiltPayloadSubdir, AndroidPayloadSubdir, runtimeIdentifier);
            if (HasPayloadFiles(resources))
                return resources;
        }

        return null;
    }

    internal static string? ResolveNativeLibraryRoot(string searchRoot) =>
        ResolveNativeLibraryRoot(searchRoot, Path.GetDirectoryName(typeof(AndroidRuntimePayloadBuilder).Assembly.Location));

    internal static string? ResolveNativeLibraryRoot(string searchRoot, string? editorDirectory)
    {
        if (!string.IsNullOrWhiteSpace(editorDirectory))
        {
            string fullEditorDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(editorDirectory));
            string directRuntimes = Path.Combine(fullEditorDir, "runtimes");
            if (HasAndroidAudioLibrary(directRuntimes))
                return directRuntimes;

            if (string.Equals(Path.GetFileName(fullEditorDir), "MacOS", StringComparison.Ordinal) &&
                Path.GetDirectoryName(fullEditorDir) is { } contentsDir &&
                string.Equals(Path.GetFileName(contentsDir), "Contents", StringComparison.Ordinal))
            {
                string resourcesRuntimes = Path.Combine(contentsDir, "Resources", "runtimes");
                if (HasAndroidAudioLibrary(resourcesRuntimes))
                    return resourcesRuntimes;
            }
        }

        string? runtimeProject = FindAbove(searchRoot) ?? FindAbove(editorDirectory);
        if (runtimeProject != null)
        {
            string repoLibraries = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(runtimeProject)!, "..", "Libraries"));
            if (Directory.Exists(repoLibraries))
                return repoLibraries;
        }
        return null;
    }

    internal static string FindRuntimeProject(string searchRoot) =>
        FindRuntimeProject(searchRoot, Path.GetDirectoryName(typeof(AndroidRuntimePayloadBuilder).Assembly.Location));

    internal static string FindRuntimeProject(string searchRoot, string? editorDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(searchRoot);
        string? project = FindAbove(searchRoot) ?? FindAbove(editorDirectory);
        if (project != null)
            return project;
        throw new FileNotFoundException(
            "XEngine.Runtime.csproj was not found above the project or the Editor. The Editor distribution must provide a prebuilt Android Runtime payload.");
    }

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

    private static bool HasPayloadFiles(string directory) =>
        File.Exists(Path.Combine(directory, "XEngine.Runtime.dll")) &&
        File.Exists(Path.Combine(directory, "XEngine.Runtime.deps.json"));

    private static void EnsurePayloadComplete(string outputDirectory)
    {
        if (!HasPayloadFiles(outputDirectory))
            throw new InvalidDataException("Android Runtime build completed without its managed payload.");
    }

    private static bool HasAndroidAudioLibrary(string root) =>
        File.Exists(Path.Combine(root, "android-arm64", "native", "libminiaudioex.so")) ||
        File.Exists(Path.Combine(root, "android-x64", "native", "libminiaudioex.so")) ||
        File.Exists(Path.Combine(root, "android-arm", "native", "libminiaudioex.so"));

    private static void CopyDirectory(string sourceDirectory, string destinationDirectory)
    {
        foreach (string file in Directory.EnumerateFiles(sourceDirectory, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(sourceDirectory, file);
            string destination = Path.Combine(destinationDirectory, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: true);
        }
    }

    private static IReadOnlyDictionary<string, string> CreateEnvironment(AndroidToolchainSnapshot toolchain)
    {
        string dotnetRoot = Path.GetDirectoryName(toolchain.DotNetExecutable)!;
        string inheritedPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["DOTNET_ROOT"] = dotnetRoot,
            ["JAVA_HOME"] = toolchain.JavaSdkRoot,
            ["ANDROID_HOME"] = toolchain.AndroidSdkRoot,
            ["ANDROID_SDK_ROOT"] = toolchain.AndroidSdkRoot,
            ["ANDROID_NDK_ROOT"] = toolchain.AndroidNdkRoot,
            ["PATH"] = dotnetRoot + Path.PathSeparator + inheritedPath,
        };
    }
}
