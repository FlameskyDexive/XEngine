// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace XEngine.Editor.Build.Android;

/// <summary>
/// Packages an Android NativeAOT project into a signed APK or AAB using only the locked
/// JDK and Android SDK tools (aapt2, javac, d8, zipalign, apksigner, bundletool) without Gradle.
/// </summary>
internal sealed class AndroidNativeAotPackageBuilder(IAndroidToolchainProcessRunner? processRunner = null)
{
    private static readonly string[] s_uncompressedAssetExtensions =
    [
        ".xenginepak",
        ".bundle",
        ".bytes",
        ".xshaderpack",
    ];

    private readonly IAndroidToolchainProcessRunner _processRunner =
        processRunner ?? new AndroidToolchainProcessRunner();

    internal async Task<AndroidPackageBuildResult> BuildAsync(
        AndroidNativeAotProjectLayout layout,
        string artifactPath,
        AndroidToolchainSnapshot toolchain,
        string configuration,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(toolchain);
        if (layout.OutputMode == AndroidOutputMode.ExportProject)
            throw new ArgumentException("ExportProject does not produce a package.", nameof(layout));

        var output = new StringBuilder();
        long totalDuration = 0;

        // 1. Cross-compile libxengine_player.so + libxengine_host.so
        var payloadBuilder = new AndroidNativeAotPayloadBuilder(_processRunner);
        AndroidNativeAotPayloadResult nativePayload = await payloadBuilder.BuildAsync(
            layout,
            toolchain,
            configuration,
            timeout,
            cancellationToken).ConfigureAwait(false);
        totalDuration += nativePayload.DurationMilliseconds;
        output.AppendLine(nativePayload.BuildOutput);

        IReadOnlyDictionary<string, string> environment = CreateEnvironment(toolchain);
        string aapt2 = FindComponent(toolchain, "aapt2");
        string zipalign = FindComponent(toolchain, "zipalign");
        string apksigner = FindComponent(toolchain, "apksigner");
        string d8 = FindBuildTool(aapt2, OperatingSystem.IsWindows() ? "d8.bat" : "d8");
        string javac = FindJdkTool(toolchain.JavaSdkRoot, OperatingSystem.IsWindows() ? "javac.exe" : "javac");
        string keytool = FindJdkTool(toolchain.JavaSdkRoot, OperatingSystem.IsWindows() ? "keytool.exe" : "keytool");
        string androidJar = FindAndroidJar(toolchain.AndroidSdkRoot, layout.TargetSdkVersion);

        string workDir = Path.Combine(layout.RootDirectory, "build", "package");
        string compiledResDir = Path.Combine(workDir, "res-compiled");
        string classesDir = Path.Combine(workDir, "classes");
        string dexDir = Path.Combine(workDir, "dex");
        Directory.CreateDirectory(compiledResDir);
        Directory.CreateDirectory(classesDir);
        Directory.CreateDirectory(dexDir);

        // 2. Compile resources with aapt2
        string resourcesDir = Path.Combine(layout.RootDirectory, "Resources");
        string compiledResZip = Path.Combine(compiledResDir, "resources.zip");
        totalDuration += await RunStepAsync(
            "aapt2-compile",
            aapt2,
            ["compile", "--dir", resourcesDir, "-o", compiledResZip],
            workDir,
            environment,
            timeout,
            output,
            cancellationToken).ConfigureAwait(false);

        // 3. Link resources + manifest + assets with aapt2
        bool isAab = layout.OutputMode == AndroidOutputMode.Aab;
        string linkedArchive = Path.Combine(workDir, isAab ? "linked-proto.zip" : "unsigned.apk");
        var linkArgs = new List<string>
        {
            "link",
            "-I", androidJar,
            "--manifest", layout.ManifestPath,
            "--min-sdk-version", layout.MinSdkVersion.ToString(),
            "--target-sdk-version", layout.TargetSdkVersion.ToString(),
            "--auto-add-overlay",
            "-o", linkedArchive,
            compiledResZip,
        };
        if (isAab)
            linkArgs.Add("--proto-format");
        string assetsDir = Path.Combine(layout.RootDirectory, "Assets");
        if (Directory.Exists(assetsDir))
        {
            linkArgs.Add("-A");
            linkArgs.Add(assetsDir);
        }
        for (int i = 0; i < s_uncompressedAssetExtensions.Length; i++)
        {
            linkArgs.Add("-0");
            linkArgs.Add(s_uncompressedAssetExtensions[i]);
        }
        totalDuration += await RunStepAsync(
            "aapt2-link",
            aapt2,
            linkArgs,
            workDir,
            environment,
            timeout,
            output,
            cancellationToken).ConfigureAwait(false);

        // aapt2 on Windows joins `-A` asset paths with '\' (e.g. 'assets/xengine\Content/x.bin').
        // Backslash entry names break AssetManager on device; normalize every entry to '/'.
        NormalizeZipEntrySeparators(linkedArchive);

        // 4. Compile Java shell -> classes.dex
        string[] javaFiles = Directory.GetFiles(layout.JavaSourceDirectory, "*.java", SearchOption.AllDirectories);
        Array.Sort(javaFiles, StringComparer.Ordinal);
        var javacArgs = new List<string>
        {
            "--release", "11",
            "-classpath", androidJar,
            "-d", classesDir,
        };
        javacArgs.AddRange(javaFiles);
        totalDuration += await RunStepAsync(
            "javac",
            javac,
            javacArgs,
            workDir,
            environment,
            timeout,
            output,
            cancellationToken).ConfigureAwait(false);

        string[] classFiles = Directory.GetFiles(classesDir, "*.class", SearchOption.AllDirectories);
        Array.Sort(classFiles, StringComparer.Ordinal);
        var d8Args = new List<string>
        {
            "--min-api", layout.MinSdkVersion.ToString(),
            "--lib", androidJar,
            "--output", dexDir,
        };
        if (string.Equals(configuration, "Release", StringComparison.OrdinalIgnoreCase))
            d8Args.Add("--release");
        d8Args.AddRange(classFiles);
        totalDuration += await RunStepAsync(
            "d8",
            d8,
            d8Args,
            workDir,
            environment,
            timeout,
            output,
            cancellationToken).ConfigureAwait(false);

        string classesDex = Path.Combine(dexDir, "classes.dex");
        if (!File.Exists(classesDex))
            throw new FileNotFoundException("d8 did not produce classes.dex.", classesDex);

        // 5. Assemble APK or AAB
        var nativeLibraries = CollectNativeLibraries(layout, nativePayload);
        Directory.CreateDirectory(Path.GetDirectoryName(artifactPath)!);

        if (isAab)
        {
            string baseModuleZip = Path.Combine(workDir, "base.zip");
            AssembleAabBaseModule(linkedArchive, classesDex, nativeLibraries, layout.Abi, baseModuleZip);
            string bundletool = FindComponent(toolchain, "bundletool");
            string java = FindComponent(toolchain, "java");
            totalDuration += await RunStepAsync(
                "bundletool-build-bundle",
                java,
                ["-jar", bundletool, "build-bundle", "--modules=" + baseModuleZip, "--output=" + artifactPath],
                workDir,
                environment,
                timeout,
                output,
                cancellationToken).ConfigureAwait(false);
        }
        else
        {
            InjectDexAndNativeLibrariesIntoApk(linkedArchive, classesDex, nativeLibraries, layout.Abi);
            string alignedApk = Path.Combine(workDir, "aligned.apk");
            totalDuration += await RunStepAsync(
                "zipalign",
                zipalign,
                ["-P", "16", "-f", "4", linkedArchive, alignedApk],
                workDir,
                environment,
                timeout,
                output,
                cancellationToken).ConfigureAwait(false);

            string keystorePath = await EnsureDebugKeystoreAsync(keytool, workDir, environment, timeout, cancellationToken)
                .ConfigureAwait(false);
            totalDuration += await RunStepAsync(
                "apksigner",
                apksigner,
                [
                    "sign",
                    "--ks", keystorePath,
                    "--ks-pass", "pass:android",
                    "--ks-key-alias", "androiddebugkey",
                    "--key-pass", "pass:android",
                    "--out", artifactPath,
                    alignedApk,
                ],
                workDir,
                environment,
                timeout,
                output,
                cancellationToken).ConfigureAwait(false);
        }

        // 6. Verify NativeAOT archive structure, ELF gates, shaders, assets, signature & alignment
        IReadOnlyList<string> checks = await VerifyPackageAsync(
            artifactPath,
            layout,
            toolchain,
            environment,
            timeout,
            output,
            cancellationToken).ConfigureAwait(false);

        // 7. Measure package size report
        string sizeReportPath = Path.Combine(layout.RootDirectory, "verification", AndroidPackageSizeReport.FileName);
        AndroidPackageSizeSnapshot sizeSnapshot = AndroidPackageSizeReport.MeasureAndWrite(
            artifactPath,
            layout.OutputMode,
            layout.PackageSizeBudget,
            sizeReportPath);
        sizeSnapshot.Enforce(sizeReportPath);

        var allChecks = new List<string>(checks) { "package-size-report" };
        if (layout.PackageSizeBudget.IsEnabled)
            allChecks.Add("package-size-budget");

        var info = new FileInfo(artifactPath);
        return new AndroidPackageBuildResult(
            artifactPath,
            info.Length,
            await HashFileAsync(artifactPath, cancellationToken).ConfigureAwait(false),
            totalDuration,
            allChecks,
            Tail(output.ToString()));
    }

    private async Task<IReadOnlyList<string>> VerifyPackageAsync(
        string artifactPath,
        AndroidNativeAotProjectLayout layout,
        AndroidToolchainSnapshot toolchain,
        IReadOnlyDictionary<string, string> environment,
        TimeSpan timeout,
        StringBuilder log,
        CancellationToken cancellationToken)
    {
        using (ZipArchive archive = ZipFile.OpenRead(artifactPath))
        {
            var entryNames = new string[archive.Entries.Count];
            for (int i = 0; i < archive.Entries.Count; i++)
                entryNames[i] = archive.Entries[i].FullName;
            AndroidPackageBuilder.VerifyNativeAotArchiveEntries(entryNames, layout.OutputMode, layout.Abi);
            AndroidPackageBuilder.VerifyNativeElfEntriesForNativeAot(archive, layout, toolchain);
            if (layout.IncludesShaderPackage)
                AndroidPackageBuilder.VerifyShaderEntriesPublic(archive, layout.OutputMode);
            if (layout.IncludesAssetPayload)
                AndroidPackageBuilder.VerifyAssetPayloadForNativeAot(archive, layout);
        }

        var checks = new List<string>
        {
            "nativeaot-archive",
            "elf-16kb-alignment",
            "elf-dependency-closure",
            "elf-min-api-symbols",
        };
        if (layout.IncludesShaderPackage)
            checks.Add("vulkan-shader-package");
        if (layout.IncludesAssetPayload)
            checks.Add("asset-payload-sha256");

        if (layout.OutputMode == AndroidOutputMode.Apk)
        {
            await RunStepAsync(
                "verify-aapt2",
                FindComponent(toolchain, "aapt2"),
                ["dump", "badging", artifactPath],
                layout.RootDirectory,
                environment,
                timeout,
                log,
                cancellationToken).ConfigureAwait(false);
            checks.Add("manifest-aapt2");

            await RunStepAsync(
                "verify-apksigner",
                FindComponent(toolchain, "apksigner"),
                ["verify", "--verbose", "--print-certs", artifactPath],
                layout.RootDirectory,
                environment,
                timeout,
                log,
                cancellationToken).ConfigureAwait(false);
            checks.Add("apksigner-verify");

            await RunStepAsync(
                "verify-zipalign",
                FindComponent(toolchain, "zipalign"),
                ["-c", "-P", "16", "4", artifactPath],
                layout.RootDirectory,
                environment,
                timeout,
                log,
                cancellationToken).ConfigureAwait(false);
            checks.Add("zipalign-16kb");
        }
        else
        {
            await RunStepAsync(
                "verify-bundletool",
                FindComponent(toolchain, "java"),
                ["-jar", FindComponent(toolchain, "bundletool"), "validate", "--bundle=" + artifactPath],
                layout.RootDirectory,
                environment,
                timeout,
                log,
                cancellationToken).ConfigureAwait(false);
            checks.Add("bundletool-validate");
        }

        return checks;
    }

    private static IReadOnlyList<(string FileName, string SourcePath)> CollectNativeLibraries(
        AndroidNativeAotProjectLayout layout,
        AndroidNativeAotPayloadResult payload)
    {
        var libs = new List<(string FileName, string SourcePath)>
        {
            (AndroidNativeAotProjectGenerator.PlayerLibraryFileName, payload.PlayerLibraryPath),
            (AndroidNativeAotProjectGenerator.HostLibraryFileName, payload.HostLibraryPath),
        };

        string audioLib = Path.Combine(layout.RootDirectory, "NativeLibraries", layout.Abi, "libminiaudioex.so");
        if (File.Exists(audioLib))
            libs.Add(("libminiaudioex.so", audioLib));
        string gpuLib = Path.Combine(layout.RootDirectory, "NativeLibraries", layout.Abi, "libwgpu_native.so");
        if (File.Exists(gpuLib))
            libs.Add(("libwgpu_native.so", gpuLib));

        return libs;
    }

    private static void InjectDexAndNativeLibrariesIntoApk(
        string apkPath,
        string classesDexPath,
        IReadOnlyList<(string FileName, string SourcePath)> nativeLibraries,
        string abi)
    {
        using ZipArchive archive = ZipFile.Open(apkPath, ZipArchiveMode.Update);
        AddFileToArchive(archive, "classes.dex", classesDexPath, CompressionLevel.Optimal);
        for (int i = 0; i < nativeLibraries.Count; i++)
        {
            (string fileName, string sourcePath) = nativeLibraries[i];
            AddFileToArchive(archive, $"lib/{abi}/{fileName}", sourcePath, CompressionLevel.NoCompression);
        }
    }

    private static void AssembleAabBaseModule(
        string linkedProtoZip,
        string classesDexPath,
        IReadOnlyList<(string FileName, string SourcePath)> nativeLibraries,
        string abi,
        string baseModuleZip)
    {
        if (File.Exists(baseModuleZip))
            File.Delete(baseModuleZip);

        using ZipArchive source = ZipFile.OpenRead(linkedProtoZip);
        using ZipArchive target = ZipFile.Open(baseModuleZip, ZipArchiveMode.Create);
        foreach (ZipArchiveEntry entry in source.Entries)
        {
            string name = entry.FullName.Replace('\\', '/');
            string mapped = string.Equals(name, "AndroidManifest.xml", StringComparison.Ordinal)
                ? "manifest/AndroidManifest.xml"
                : name;
            CompressionLevel level = entry.CompressedLength == entry.Length
                ? CompressionLevel.NoCompression
                : CompressionLevel.Optimal;
            ZipArchiveEntry dest = target.CreateEntry(mapped, level);
            using Stream input = entry.Open();
            using Stream output = dest.Open();
            input.CopyTo(output);
        }

        AddFileToArchive(target, "dex/classes.dex", classesDexPath, CompressionLevel.Optimal);
        for (int i = 0; i < nativeLibraries.Count; i++)
        {
            (string fileName, string sourcePath) = nativeLibraries[i];
            AddFileToArchive(target, $"lib/{abi}/{fileName}", sourcePath, CompressionLevel.NoCompression);
        }
    }

    private static void AddFileToArchive(
        ZipArchive archive,
        string entryName,
        string sourcePath,
        CompressionLevel compressionLevel)
    {
        archive.GetEntry(entryName)?.Delete();
        ZipArchiveEntry entry = archive.CreateEntry(entryName, compressionLevel);
        using Stream input = File.OpenRead(sourcePath);
        using Stream output = entry.Open();
        input.CopyTo(output);
    }

    /// <summary>
    /// Rewrites every zip entry whose name contains '\' to the same name with '/' (aapt2 on
    /// Windows emits backslash-separated asset paths, which AssetManager cannot resolve).
    /// Two passes: a read-only pass extracts rename entries to temp files (capturing whether the
    /// entry is stored uncompressed), then a single update pass deletes and recreates them.
    /// ZipArchive forbids reading Length properties once any entry is open for writing, so the
    /// capture must complete before any write.
    /// </summary>
    private static void NormalizeZipEntrySeparators(string archivePath)
    {
        string? tempRoot = null;
        try
        {
            var originalNames = new List<string>();
            using (ZipArchive read = ZipFile.OpenRead(archivePath))
            {
                for (int i = 0; i < read.Entries.Count; i++)
                {
                    string name = read.Entries[i].FullName;
                    if (name.Contains('\\', StringComparison.Ordinal))
                        originalNames.Add(name);
                }
            }
            if (originalNames.Count == 0)
                return;

            tempRoot = Path.Combine(
                Path.GetDirectoryName(archivePath) ?? ".",
                ".normalize-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            var extracted = new List<(string TempFile, string OriginalName, string Normalized, DateTimeOffset LastWrite, bool Stored)>();
            using (ZipArchive read = ZipFile.OpenRead(archivePath))
            {
                for (int i = 0; i < originalNames.Count; i++)
                {
                    ZipArchiveEntry entry = read.GetEntry(originalNames[i])
                        ?? throw new InvalidDataException($"Android asset entry vanished during normalization: {originalNames[i]}");
                    string tempFile = Path.Combine(tempRoot, i.ToString("D6") + ".tmp");
                    using (Stream input = entry.Open())
                    using (FileStream output = File.Create(tempFile))
                        input.CopyTo(output);
                    extracted.Add((
                        tempFile,
                        originalNames[i],
                        originalNames[i].Replace('\\', '/'),
                        entry.LastWriteTime,
                        entry.CompressedLength == entry.Length));
                }
            }

            using (ZipArchive archive = ZipFile.Open(archivePath, ZipArchiveMode.Update))
            {
                for (int i = 0; i < extracted.Count; i++)
                {
                    ZipArchiveEntry? original = archive.GetEntry(extracted[i].OriginalName);
                    original?.Delete();
                }
                for (int i = 0; i < extracted.Count; i++)
                {
                    (string tempFile, string _, string normalized, DateTimeOffset lastWrite, bool stored) = extracted[i];
                    archive.GetEntry(normalized)?.Delete();
                    ZipArchiveEntry replacement = archive.CreateEntry(
                        normalized,
                        stored ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
                    replacement.LastWriteTime = lastWrite;
                    using Stream output = replacement.Open();
                    using FileStream input = File.OpenRead(tempFile);
                    input.CopyTo(output);
                }
            }
        }
        finally
        {
            if (tempRoot != null)
            {
                try { Directory.Delete(tempRoot, recursive: true); }
                catch
                {
                    // Leftover temp extraction files must not fail the build.
                }
            }
        }
    }

    private async Task<string> EnsureDebugKeystoreAsync(
        string keytool,
        string workingDirectory,
        IReadOnlyDictionary<string, string> environment,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        string userAndroidDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".android");
        string defaultKeystore = Path.Combine(userAndroidDir, "debug.keystore");
        if (File.Exists(defaultKeystore))
            return defaultKeystore;

        string localKeystore = Path.Combine(workingDirectory, "debug.keystore");
        if (File.Exists(localKeystore))
            return localKeystore;

        AndroidToolchainProcessResult result = await _processRunner.RunAsync(
            keytool,
            [
                "-genkeypair",
                "-v",
                "-keystore", localKeystore,
                "-storepass", "android",
                "-alias", "androiddebugkey",
                "-keypass", "android",
                "-keyalg", "RSA",
                "-keysize", "2048",
                "-validity", "10000",
                "-dname", "CN=Android Debug,O=Android,C=US",
            ],
            workingDirectory,
            environment,
            timeout,
            cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
            throw new InvalidOperationException($"Failed to generate debug keystore: {Tail(result.CombinedOutput)}");
        return localKeystore;
    }

    private async Task<long> RunStepAsync(
        string stepName,
        string executable,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        IReadOnlyDictionary<string, string> environment,
        TimeSpan timeout,
        StringBuilder log,
        CancellationToken cancellationToken)
    {
        AndroidToolchainProcessResult result = await _processRunner.RunAsync(
            executable,
            arguments,
            workingDirectory,
            environment,
            timeout,
            cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(result.CombinedOutput))
            log.AppendLine(result.CombinedOutput);
        if (result.ExitCode != 0)
            throw new InvalidOperationException($"Android NativeAOT step '{stepName}' failed (exit {result.ExitCode}): {Tail(result.CombinedOutput)}");
        return result.DurationMilliseconds;
    }

    internal static string FindBuildTool(string aapt2Path, string toolFileName)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(aapt2Path)) ?? string.Empty;
        string candidate = Path.Combine(dir, toolFileName);
        if (!File.Exists(candidate))
            throw new FileNotFoundException($"Android SDK build-tool '{toolFileName}' was not found.", candidate);
        return candidate;
    }

    internal static string FindJdkTool(string javaHome, string toolFileName)
    {
        string candidate = Path.Combine(javaHome, "bin", toolFileName);
        if (!File.Exists(candidate))
            throw new FileNotFoundException($"JDK tool '{toolFileName}' was not found.", candidate);
        return candidate;
    }

    internal static string FindAndroidJar(string androidSdkRoot, int targetSdkVersion)
    {
        (_, string platformDir) = AndroidToolchainResolver.ResolvePlatformDirectory(androidSdkRoot, targetSdkVersion);
        string candidate = Path.Combine(platformDir, "android.jar");
        if (!File.Exists(candidate))
            throw new FileNotFoundException($"Android platform jar for API {targetSdkVersion} was not found.", candidate);
        return candidate;
    }

    private static string FindComponent(AndroidToolchainSnapshot toolchain, string id)
    {
        for (int i = 0; i < toolchain.Components.Count; i++)
        {
            if (string.Equals(toolchain.Components[i].Id, id, StringComparison.Ordinal))
                return toolchain.Components[i].ResolvedPath;
        }
        throw new InvalidDataException($"Android toolchain lock is missing required component '{id}'.");
    }

    private static IReadOnlyDictionary<string, string> CreateEnvironment(AndroidToolchainSnapshot toolchain)
    {
        string dotnetRoot = Path.GetDirectoryName(toolchain.DotNetExecutable) ?? string.Empty;
        string javaBin = Path.Combine(toolchain.JavaSdkRoot, "bin");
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
            ["PATH"] = javaBin + Path.PathSeparator + dotnetRoot + Path.PathSeparator + inheritedPath,
        };
    }

    private static async Task<string> HashFileAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
    }

    private static string Tail(string value) => value.Length <= 4096 ? value : value[^4096..];
}
