// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using XEngine.Editor.Theming;

namespace XEngine.Editor.Build.Android;

internal sealed record AndroidNativeAotPayloadResult(
    string Abi,
    string PlayerLibraryPath,
    string HostLibraryPath,
    string UnstrippedDirectory,
    long DurationMilliseconds,
    string BuildOutput);

/// <summary>
/// Cross-compiles the generated Android NativeAOT managed player (<c>libxengine_player.so</c>)
/// and C++ JNI host (<c>libxengine_host.so</c>) using the locked .NET SDK and Android NDK.
/// </summary>
internal sealed class AndroidNativeAotPayloadBuilder(IAndroidToolchainProcessRunner? processRunner = null)
{
    private readonly IAndroidToolchainProcessRunner _processRunner =
        processRunner ?? new AndroidToolchainProcessRunner();

    internal async Task<AndroidNativeAotPayloadResult> BuildAsync(
        AndroidNativeAotProjectLayout layout,
        AndroidToolchainSnapshot toolchain,
        string configuration,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(toolchain);
        ArgumentException.ThrowIfNullOrWhiteSpace(configuration);

        string ndkLlvmRoot = FindNdkLlvmRoot(toolchain.AndroidNdkRoot);
        string ndkBin = Path.Combine(ndkLlvmRoot, "bin");
        string sysroot = Path.Combine(ndkLlvmRoot, "sysroot");
        string clangPlusPlus = Path.Combine(ndkBin, OperatingSystem.IsWindows() ? "clang++.exe" : "clang++");
        string llvmStrip = Path.Combine(ndkBin, OperatingSystem.IsWindows() ? "llvm-strip.exe" : "llvm-strip");
        if (!File.Exists(clangPlusPlus))
            throw new FileNotFoundException("Android NDK clang++ was not found.", clangPlusPlus);
        if (!Directory.Exists(sysroot))
            throw new DirectoryNotFoundException($"Android NDK sysroot was not found: {sysroot}");

        string targetTriple = GetClangTargetTriple(layout.Abi, layout.MinSdkVersion);
        string publishDir = Path.Combine(layout.RootDirectory, "build", "native-player", layout.Abi);
        string unstrippedDir = Path.Combine(layout.RootDirectory, "build", "native-unstripped", layout.Abi);
        string packagedDir = Path.Combine(layout.RootDirectory, "build", "native-packaged", layout.Abi);
        Directory.CreateDirectory(publishDir);
        Directory.CreateDirectory(unstrippedDir);
        Directory.CreateDirectory(packagedDir);

        var output = new StringBuilder();
        long totalDuration = 0;

        string publishDotNet = SelectPublishDotNetExecutable(toolchain);
        IReadOnlyDictionary<string, string> publishEnv = CreateCrossCompileEnvironment(toolchain, ndkBin, publishDotNet);
        string[] publishArgs =
        [
            "publish",
            layout.PlayerProjectPath,
            "-c", configuration,
            "-r", layout.RuntimeIdentifier,
            "-o", publishDir,
            "-p:TargetTriple=" + targetTriple,
            "-p:SysRoot=" + sysroot,
            "-p:LinkerFlavor=lld",
            "--nologo",
        ];

        AndroidToolchainProcessResult publishResult = await _processRunner.RunAsync(
            publishDotNet,
            publishArgs,
            layout.PlayerProjectDirectory,
            publishEnv,
            timeout,
            cancellationToken).ConfigureAwait(false);
        totalDuration += publishResult.DurationMilliseconds;
        output.AppendLine(publishResult.CombinedOutput);
        if (publishResult.ExitCode != 0)
        {
            string failure = Tail(publishResult.CombinedOutput);
            if (failure.Contains("CS0246", StringComparison.Ordinal))
            {
                failure += Environment.NewLine +
                    "[XEngine] Hint: this locked .NET SDK switches bionic NativeAOT compile references to " +
                    "type-forwarder assemblies (CS0246). Set 'Android NativeAOT .NET SDK' to a dotnet 10.0.400+ " +
                    "SDK in the Android build profile, or install one machine-wide.";
            }
            throw new InvalidOperationException(
                $"Android NativeAOT player publish failed (exit {publishResult.ExitCode}) using '{publishDotNet}': {failure}");
        }

        string publishedPlayer = Path.Combine(publishDir, AndroidNativeAotProjectGenerator.PlayerLibraryFileName);
        if (!File.Exists(publishedPlayer))
        {
            throw new FileNotFoundException(
                "Android NativeAOT publish did not produce libxengine_player.so.",
                publishedPlayer);
        }

        string unstrippedPlayer = Path.Combine(unstrippedDir, AndroidNativeAotProjectGenerator.PlayerLibraryFileName);
        File.Copy(publishedPlayer, unstrippedPlayer, overwrite: true);

        string hostSource = Path.Combine(layout.NativeSourceDirectory, AndroidNativeAotHostSource.HostJniFileName);
        string unstrippedHost = Path.Combine(unstrippedDir, AndroidNativeAotProjectGenerator.HostLibraryFileName);
        string[] hostArgs =
        [
            "--target=" + targetTriple,
            "--sysroot=" + sysroot,
            "-std=c++17",
            IsReleaseConfiguration(configuration) ? "-O2" : "-O0",
            "-g",
            "-fPIC",
            "-shared",
            "-static-libstdc++",
            "-I" + layout.NativeSourceDirectory,
            "-Wl,-soname," + AndroidNativeAotProjectGenerator.HostLibraryFileName,
            "-Wl,--build-id=sha1",
            "-Wl,-z,max-page-size=16384",
            hostSource,
            "-L" + unstrippedDir,
            "-lxengine_player",
            "-landroid",
            "-llog",
            "-lvulkan",
            "-o", unstrippedHost,
        ];

        AndroidToolchainProcessResult hostResult = await _processRunner.RunAsync(
            clangPlusPlus,
            hostArgs,
            layout.NativeSourceDirectory,
            publishEnv,
            timeout,
            cancellationToken).ConfigureAwait(false);
        totalDuration += hostResult.DurationMilliseconds;
        output.AppendLine(hostResult.CombinedOutput);
        if (hostResult.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"Android NativeAOT JNI host build failed (exit {hostResult.ExitCode}): {Tail(hostResult.CombinedOutput)}");
        }

        string packagedPlayer = Path.Combine(packagedDir, AndroidNativeAotProjectGenerator.PlayerLibraryFileName);
        string packagedHost = Path.Combine(packagedDir, AndroidNativeAotProjectGenerator.HostLibraryFileName);
        File.Copy(unstrippedPlayer, packagedPlayer, overwrite: true);
        File.Copy(unstrippedHost, packagedHost, overwrite: true);

        if (IsReleaseConfiguration(configuration) && File.Exists(llvmStrip))
        {
            foreach (string libraryPath in new[] { packagedPlayer, packagedHost })
            {
                AndroidToolchainProcessResult stripResult = await _processRunner.RunAsync(
                    llvmStrip,
                    ["--strip-unneeded", libraryPath],
                    packagedDir,
                    publishEnv,
                    timeout,
                    cancellationToken).ConfigureAwait(false);
                totalDuration += stripResult.DurationMilliseconds;
                if (stripResult.ExitCode != 0)
                {
                    throw new InvalidOperationException(
                        $"Android NativeAOT strip failed for {Path.GetFileName(libraryPath)}: {Tail(stripResult.CombinedOutput)}");
                }
            }
        }

        return new AndroidNativeAotPayloadResult(
            layout.Abi,
            packagedPlayer,
            packagedHost,
            unstrippedDir,
            totalDuration,
            Tail(output.ToString()));
    }

    internal static string GetClangTargetTriple(string abi, int minSdkVersion) => abi switch
    {
        "arm64-v8a" => $"aarch64-linux-android{minSdkVersion}",
        "x86_64" => $"x86_64-linux-android{minSdkVersion}",
        _ => throw new NotSupportedException($"Unsupported Android NativeAOT ABI: {abi}"),
    };

    internal static string FindNdkLlvmRoot(string androidNdkRoot)
    {
        string prebuilt = Path.Combine(androidNdkRoot, "toolchains", "llvm", "prebuilt");
        if (!Directory.Exists(prebuilt))
            throw new DirectoryNotFoundException($"Android NDK LLVM prebuilt directory was not found: {prebuilt}");

        string preferred = OperatingSystem.IsWindows() ? "windows-x86_64" : OperatingSystem.IsMacOS() ? "darwin-x86_64" : "linux-x86_64";
        string candidate = Path.Combine(prebuilt, preferred);
        if (Directory.Exists(candidate))
            return candidate;

        string[] dirs = Directory.GetDirectories(prebuilt);
        Array.Sort(dirs, StringComparer.Ordinal);
        if (dirs.Length == 0)
            throw new DirectoryNotFoundException($"Android NDK LLVM host directory was not found under: {prebuilt}");
        return dirs[0];
    }

    /// <summary>
    /// Selects the dotnet executable for the bionic NativeAOT player publish. Order: the
    /// <see cref="EditorSettings.AndroidNativeAotDotNetRoot"/> override, then a machine-wide dotnet
    /// 10.0.400+ (Program Files / DOTNET_ROOT / PATH — no Android workload needed for this
    /// workload-free publish), and finally the locked toolchain SDK.
    /// </summary>
    internal static string SelectPublishDotNetExecutable(AndroidToolchainSnapshot toolchain)
    {
        string? overrideRoot = EditorSettings.Instance.AndroidNativeAotDotNetRoot;
        if (!string.IsNullOrWhiteSpace(overrideRoot))
        {
            string overrideDotNet = Path.Combine(overrideRoot, GetDotNetFileName());
            if (!File.Exists(overrideDotNet))
                throw new FileNotFoundException("Configured Android NativeAOT .NET SDK root has no dotnet executable.", overrideDotNet);
            return overrideDotNet;
        }

        if (OperatingSystem.IsWindows())
        {
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!string.IsNullOrWhiteSpace(programFiles))
            {
                string candidate = Path.Combine(programFiles, "dotnet", GetDotNetFileName());
                if (File.Exists(candidate) && IsSupportedPublishSdk(candidate))
                    return candidate;
            }
        }
        else if (OperatingSystem.IsMacOS())
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string[] macCandidates =
            [
                "/usr/local/share/dotnet/dotnet",
                "/opt/homebrew/share/dotnet/dotnet",
                string.IsNullOrWhiteSpace(home) ? string.Empty : Path.Combine(home, ".dotnet", "dotnet"),
            ];
            for (int i = 0; i < macCandidates.Length; i++)
            {
                if (!string.IsNullOrWhiteSpace(macCandidates[i]) && File.Exists(macCandidates[i]) && IsSupportedPublishSdk(macCandidates[i]))
                    return macCandidates[i];
            }
        }
        else
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string[] linuxCandidates =
            [
                "/usr/share/dotnet/dotnet",
                string.IsNullOrWhiteSpace(home) ? string.Empty : Path.Combine(home, ".dotnet", "dotnet"),
            ];
            for (int i = 0; i < linuxCandidates.Length; i++)
            {
                if (!string.IsNullOrWhiteSpace(linuxCandidates[i]) && File.Exists(linuxCandidates[i]) && IsSupportedPublishSdk(linuxCandidates[i]))
                    return linuxCandidates[i];
            }
        }

        string? dotnetRootEnv = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        if (!string.IsNullOrWhiteSpace(dotnetRootEnv))
        {
            string candidate = Path.Combine(dotnetRootEnv, GetDotNetFileName());
            if (File.Exists(candidate) && IsSupportedPublishSdk(candidate))
                return candidate;
        }

        string pathEnvironment = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (string directory in pathEnvironment.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate = Path.Combine(directory.Trim(), GetDotNetFileName());
            if (File.Exists(candidate) && IsSupportedPublishSdk(candidate))
                return candidate;
        }

        return toolchain.DotNetExecutable;
    }

    private static string GetDotNetFileName() =>
        OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";

    private static bool IsSupportedPublishSdk(string dotnetExecutable)
    {
        try
        {
            using var process = new System.Diagnostics.Process
            {
                StartInfo = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = dotnetExecutable,
                    Arguments = "--version",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                },
            };
            if (!process.Start())
                return false;
            string output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(10_000);
            if (process.ExitCode != 0)
                return false;
            // Bionic runtime-pack publishing needs SDK 10.0.400+ (see EditorSettings doc comment).
            string[] segments = output.Trim().Split('.');
            return segments.Length >= 2 &&
                int.TryParse(segments[0], out int major) && major >= 10 &&
                int.TryParse(segments[1], out int minor) && minor >= 0 &&
                (major > 10 || TryParseFeatureBand(segments.Length > 2 ? segments[2] : string.Empty) >= 400);
        }
        catch
        {
            return false;
        }
    }

    private static int TryParseFeatureBand(string segment)
    {
        // SDK versions look like "10.0.401" — the feature band is the leading digits of the patch.
        var digits = new StringBuilder();
        foreach (char c in segment)
        {
            if (c is >= '0' and <= '9') digits.Append(c);
            else break;
        }
        return digits.Length > 0 && int.TryParse(digits.ToString(), out int band) ? band : 0;
    }

    private static IReadOnlyDictionary<string, string> CreateCrossCompileEnvironment(
        AndroidToolchainSnapshot toolchain,
        string ndkBin,
        string publishDotNet)
    {
        string dotnetRoot = Path.GetDirectoryName(publishDotNet) ?? string.Empty;
        string inheritedPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["DOTNET_ROOT"] = dotnetRoot,
            ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1",
            ["DOTNET_NOLOGO"] = "1",
            ["JAVA_HOME"] = toolchain.JavaSdkRoot,
            ["ANDROID_HOME"] = toolchain.AndroidSdkRoot,
            ["ANDROID_SDK_ROOT"] = toolchain.AndroidSdkRoot,
            ["ANDROID_NDK_ROOT"] = toolchain.AndroidNdkRoot,
            ["PATH"] = ndkBin + Path.PathSeparator + dotnetRoot + Path.PathSeparator + inheritedPath,
        };
    }

    private static bool IsReleaseConfiguration(string configuration) =>
        string.Equals(configuration, "Release", StringComparison.OrdinalIgnoreCase);

    private static string Tail(string value) => value.Length <= 4096 ? value : value[^4096..];
}
