// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace XEngine.Editor.Build.Android;

internal sealed record AndroidNativeAotProjectLayout(
    string RootDirectory,
    string PlayerProjectDirectory,
    string PlayerProjectPath,
    string PlayerExportsPath,
    string NativeSourceDirectory,
    string JavaSourceDirectory,
    string ManifestPath,
    string ProjectMetadataPath,
    string AssemblyName,
    string ApplicationId,
    string Abi,
    string RuntimeIdentifier,
    AndroidOutputMode OutputMode,
    int MinSdkVersion,
    int TargetSdkVersion,
    bool IncludesShaderPackage,
    bool IncludesAssetPayload,
    string? AssetManifestPath,
    XEngine.Runtime.AssetPackagingMode AssetPackagingMode,
    IReadOnlyList<string> ManagedAssemblyNames,
    IReadOnlyList<string> NativeAudioAbis,
    AndroidPackageSizeBudget PackageSizeBudget);

/// <summary>Generates a deterministic standalone Android NativeAOT player project.</summary>
internal static class AndroidNativeAotProjectGenerator
{
    internal const string PlayerLibraryName = "libxengine_player";
    internal const string PlayerLibraryFileName = "libxengine_player.so";
    internal const string HostLibraryFileName = "libxengine_host.so";

    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    internal static async Task<AndroidNativeAotProjectLayout> GenerateAsync(
        string outputDirectory,
        AndroidPlayerProjectOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentNullException.ThrowIfNull(options);
        ValidateOptions(options);

        string root = Path.GetFullPath(outputDirectory);
        if (Directory.Exists(root) && HasEntries(root))
            throw new IOException($"Android NativeAOT output directory must be empty: {root}");

        IReadOnlyList<string> abis = AndroidAbiMapper.NormalizeForNativeAot(options.TargetAbis);
        if (abis.Count != 1)
            throw new ArgumentException("Android NativeAOT project generation requires exactly one ABI.", nameof(options));

        string abi = abis[0];
        string runtimeIdentifier = AndroidAbiMapper.ToNativeAotRuntimeIdentifier(abi);
        IReadOnlyList<string> permissions = AndroidPlayerProjectGenerator.NormalizePermissions(options.AdditionalPermissions);
        AndroidManagedTypeRootCollection managedTypeRoots = options.ManagedTypeRoots ?? AndroidManagedTypeRootCollection.Empty;

        string playerDir = Path.Combine(root, "Player");
        string playerProjectPath = Path.Combine(playerDir, PlayerLibraryName + ".csproj");
        string playerExportsPath = Path.Combine(playerDir, AndroidNativeAotManagedPlayerSource.SourceFileName);
        string playerRootsPath = Path.Combine(playerDir, AndroidManagedTrimRoots.SourceFileName);
        string manifestPath = Path.Combine(root, "Properties", "AndroidManifest.xml");
        string metadataPath = Path.Combine(root, "xengine-android-project.json");

        Directory.CreateDirectory(root);
        Directory.CreateDirectory(playerDir);
        Directory.CreateDirectory(Path.Combine(root, "Properties"));
        Directory.CreateDirectory(Path.Combine(root, "Resources", "mipmap"));
        Directory.CreateDirectory(Path.Combine(root, "Resources", "values"));

        bool includesShaderPackage = !string.IsNullOrWhiteSpace(options.ShaderPackageDirectory);
        bool includesAssetPayload = !string.IsNullOrWhiteSpace(options.AssetPayloadDirectory);

        if (includesShaderPackage)
            CopyShaderPackage(options.ShaderPackageDirectory!, root);
        if (includesAssetPayload)
            CopyAssetPayload(options.AssetPayloadDirectory!, root);
        if (options.ManagedDependencies != null)
            await CopyManagedDependenciesAsync(options.ManagedDependencies, playerDir, cancellationToken).ConfigureAwait(false);

        IReadOnlyList<string> nativeAudioAbis = CopyNativeAudioLibraries(options.NativeLibraryRoot, root, abis);
        options.CopyWebGpuLibraries(root, abis);

        await WriteTextAsync(
                playerProjectPath,
                CreatePlayerProject(options, runtimeIdentifier),
                cancellationToken)
            .ConfigureAwait(false);
        await WriteTextAsync(
                Path.Combine(playerDir, "xengine_player.map"),
                CreateLinkerVersionScript(),
                cancellationToken)
            .ConfigureAwait(false);
        await WriteTextAsync(
                playerExportsPath,
                AndroidNativeAotManagedPlayerSource.Create(options),
                cancellationToken)
            .ConfigureAwait(false);
        await WriteTextAsync(
                playerRootsPath,
                AndroidManagedTrimRoots.CreateSource(managedTypeRoots),
                cancellationToken)
            .ConfigureAwait(false);
        await WriteTextAsync(
                Path.Combine(playerDir, "Directory.Build.props"),
                CreateDirectoryBuildProps(),
                cancellationToken)
            .ConfigureAwait(false);
        await WriteTextAsync(
                Path.Combine(root, "global.json"),
                CreateGlobalJson(),
                cancellationToken)
            .ConfigureAwait(false);
        await WriteTextAsync(
                manifestPath,
                CreateManifest(options, permissions),
                cancellationToken)
            .ConfigureAwait(false);
        await WriteDefaultThemesAsync(root, cancellationToken).ConfigureAwait(false);
        await CopyLauncherIconAsync(options.ApplicationIconPath, root, cancellationToken).ConfigureAwait(false);
        await AndroidNativeAotHostSource.WriteToAsync(root, options.ApplicationId, cancellationToken).ConfigureAwait(false);

        AndroidManagedTypeRootReport.Write(
            Path.Combine(root, "trimming", AndroidManagedTypeRootReport.FileName),
            managedTypeRoots);

        if (!string.IsNullOrWhiteSpace(options.ToolchainLockPath))
        {
            string sourceLock = Path.GetFullPath(options.ToolchainLockPath);
            if (!File.Exists(sourceLock))
                throw new FileNotFoundException("Android toolchain lock is missing.", sourceLock);
            File.Copy(sourceLock, Path.Combine(root, "xengine-android-toolchain.lock.json"), overwrite: false);
        }

        IReadOnlyList<string> managedAssemblyNames = GetManagedAssemblyNames(options.ManagedDependencies);
        await WriteProjectMetadataAsync(
                root,
                metadataPath,
                options,
                abi,
                runtimeIdentifier,
                permissions,
                managedAssemblyNames,
                nativeAudioAbis,
                cancellationToken)
            .ConfigureAwait(false);

        return new AndroidNativeAotProjectLayout(
            root,
            playerDir,
            playerProjectPath,
            playerExportsPath,
            Path.Combine(root, "Native"),
            Path.Combine(root, "Java"),
            manifestPath,
            metadataPath,
            PlayerLibraryName,
            options.ApplicationId,
            abi,
            runtimeIdentifier,
            options.OutputMode,
            options.MinSdkVersion,
            options.TargetSdkVersion,
            includesShaderPackage,
            includesAssetPayload,
            includesAssetPayload ? Path.Combine(root, "Assets", "xengine", "android-assets.json") : null,
            options.AssetPackagingMode,
            managedAssemblyNames,
            nativeAudioAbis,
            options.PackageSizeBudget ?? AndroidPackageSizeBudget.Disabled);
    }

    private static void ValidateOptions(AndroidPlayerProjectOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.ApplicationId))
            throw new ArgumentException("Android application id is required.", nameof(options));
        if (string.IsNullOrWhiteSpace(options.ApplicationLabel))
            throw new ArgumentException("Android application label is required.", nameof(options));
        if (options.MinSdkVersion < 24)
            throw new ArgumentOutOfRangeException(nameof(options), "Android Vulkan builds require MinSdkVersion >= 24.");
        if (options.TargetSdkVersion < options.MinSdkVersion)
            throw new ArgumentOutOfRangeException(nameof(options), "TargetSdkVersion must be >= MinSdkVersion.");
        if (!string.IsNullOrWhiteSpace(options.AssetPayloadDirectory) &&
            !File.Exists(Path.Combine(options.AssetPayloadDirectory, "android-assets.json")))
        {
            throw new InvalidDataException("Android asset payload is missing android-assets.json.");
        }
    }

    private static string CreatePlayerProject(AndroidPlayerProjectOptions options, string runtimeIdentifier)
    {
        var project = new StringBuilder($$"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net11.0</TargetFramework>
                <AssemblyName>{{PlayerLibraryName}}</AssemblyName>
                <RootNamespace>XEngine.Generated.Android</RootNamespace>
                <RuntimeIdentifier>{{Xml(runtimeIdentifier)}}</RuntimeIdentifier>
                <PublishAot>true</PublishAot>
                <PublishAotUsingRuntimePack>true</PublishAotUsingRuntimePack>
                <DisableUnsupportedError>true</DisableUnsupportedError>
                <CppCompilerAndLinker>clang</CppCompilerAndLinker>
                <NativeLib>Shared</NativeLib>
                <UseNativeLibPrefix>false</UseNativeLibPrefix>
                <SelfContained>true</SelfContained>
                <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
                <Nullable>enable</Nullable>
                <ImplicitUsings>disable</ImplicitUsings>
                <IsAndroidTarget>true</IsAndroidTarget>
                <DefineConstants>$(DefineConstants);XENGINE_ANDROID;XENGINE_MOBILE;XENGINE_ANDROID_NATIVEAOT</DefineConstants>
                <XEngineEnableAnalyzers>false</XEngineEnableAnalyzers>
                <ServerGarbageCollection>false</ServerGarbageCollection>
                <InvariantGlobalization>true</InvariantGlobalization>
                <EventSourceSupport>false</EventSourceSupport>
                <HttpActivityPropagationSupport>false</HttpActivityPropagationSupport>
                <MetadataUpdaterSupport>false</MetadataUpdaterSupport>
                <UseSystemResourceKeys>true</UseSystemResourceKeys>
                <DebuggerSupport Condition="'$(Configuration)' != 'Debug'">false</DebuggerSupport>
                <StackTraceSupport Condition="'$(Configuration)' != 'Debug'">false</StackTraceSupport>
                <EnableUnsafeBinaryFormatterSerialization>false</EnableUnsafeBinaryFormatterSerialization>
                <OptimizationPreference>Speed</OptimizationPreference>
                <IlcFoldIdenticalMethodBodies>true</IlcFoldIdenticalMethodBodies>
                <IlcOptimizationPreference>Speed</IlcOptimizationPreference>
                <TrimMode>full</TrimMode>
                <StripSymbols>false</StripSymbols>
              </PropertyGroup>
              <ItemGroup>
                <LinkerArg Include="-Wl,-soname,{{PlayerLibraryFileName}}" />
                <LinkerArg Include="-Wl,--build-id=sha1" />
                <LinkerArg Include="-Wl,-z,max-page-size=16384" />
                <LinkerArg Include="-Wl,--gc-sections" />
                <LinkerArg Include="-Wl,--icf=safe" />
                <LinkerArg Include="-Wl,-Bsymbolic" />
                <LinkerArg Include="-Wl,--pack-dyn-relocs=android" />
                <LinkerArg Include="-Wl,--version-script,$(MSBuildThisFileDirectory)xengine_player.map" />
              </ItemGroup>
            """);

        if (options.ManagedDependencies != null && options.ManagedDependencies.Assemblies.Count > 0)
        {
            project.AppendLine("  <ItemGroup>");
            for (int i = 0; i < options.ManagedDependencies.Assemblies.Count; i++)
            {
                string name = options.ManagedDependencies.Assemblies[i].Name;
                project.Append("    <Reference Include=\"").Append(Xml(name)).AppendLine("\">");
                project.Append("      <HintPath>Managed/").Append(Xml(name)).AppendLine(".dll</HintPath>");
                project.AppendLine("      <Private>true</Private>");
                project.AppendLine("      <SpecificVersion>false</SpecificVersion>");
                project.AppendLine("    </Reference>");
            }
            project.AppendLine("  </ItemGroup>");
            var aotRooted = new List<string>();
            for (int i = 0; i < options.ManagedDependencies.Assemblies.Count; i++)
            {
                string name = options.ManagedDependencies.Assemblies[i].Name;
                if (ManagedTrimRootPolicy.ShouldRootAssemblyForNativeAot(name))
                    aotRooted.Add(name);
            }
            if (aotRooted.Count > 0)
            {
                project.AppendLine("  <ItemGroup>");
                for (int i = 0; i < aotRooted.Count; i++)
                    project.Append("    <TrimmerRootAssembly Include=\"").Append(Xml(aotRooted[i])).AppendLine("\" />");
                project.AppendLine("  </ItemGroup>");
            }
        }

        project.AppendLine("</Project>");
        return project.ToString();
    }

    private static string CreateManifest(
        AndroidPlayerProjectOptions options,
        IReadOnlyList<string> permissions)
    {
        XNamespace android = "http://schemas.android.com/apk/res/android";
        var manifest = new XElement(
            "manifest",
            new XAttribute(XNamespace.Xmlns + "android", android.NamespaceName),
            new XAttribute("package", options.ApplicationId),
            new XAttribute(android + "versionCode", options.VersionCode),
            new XAttribute(android + "versionName", options.VersionName),
            new XElement(
                "uses-sdk",
                new XAttribute(android + "minSdkVersion", options.MinSdkVersion),
                new XAttribute(android + "targetSdkVersion", options.TargetSdkVersion)),
            new XElement(
                "uses-feature",
                new XAttribute(android + "name", "android.hardware.vulkan.level"),
                new XAttribute(android + "version", "0"),
                new XAttribute(android + "required", "true")),
            new XElement(
                "uses-feature",
                new XAttribute(android + "name", "android.hardware.vulkan.version"),
                new XAttribute(android + "version", "0x00401000"),
                new XAttribute(android + "required", "true")));

        for (int i = 0; i < permissions.Count; i++)
        {
            manifest.Add(new XElement(
                "uses-permission",
                new XAttribute(android + "name", permissions[i])));
        }

        var activity = new XElement(
            "activity",
            new XAttribute(android + "name", options.ApplicationId + ".MainActivity"),
            new XAttribute(android + "exported", "true"),
            new XAttribute(android + "launchMode", "singleTask"),
            new XAttribute(android + "configChanges", "orientation|screenSize|screenLayout|smallestScreenSize|keyboardHidden|keyboard|navigation|uiMode|density"),
            new XElement(
                "intent-filter",
                new XElement("action", new XAttribute(android + "name", "android.intent.action.MAIN")),
                new XElement("category", new XAttribute(android + "name", "android.intent.category.LAUNCHER"))));
        string? manifestOrientation = GetManifestScreenOrientation(options.ScreenOrientation);
        if (manifestOrientation != null)
            activity.SetAttributeValue(android + "screenOrientation", manifestOrientation);

        manifest.Add(new XElement(
            "application",
            new XAttribute(android + "label", options.ApplicationLabel),
            new XAttribute(android + "icon", "@mipmap/ic_launcher"),
            new XAttribute(android + "allowBackup", "false"),
            new XAttribute(android + "extractNativeLibs", "false"),
            new XAttribute(android + "resizeableActivity", options.ResizableActivity ? "true" : "false"),
            new XAttribute(android + "usesCleartextTraffic", "false"),
            new XAttribute(android + "theme", "@style/Theme.XEngine.Splash"),
            activity));

        var document = new XDocument(new XDeclaration("1.0", "utf-8", null), manifest);
        return document.Declaration + Environment.NewLine + document.ToString(SaveOptions.None);
    }

    private static string? GetManifestScreenOrientation(AndroidScreenOrientation orientation) => orientation switch
    {
        AndroidScreenOrientation.Unspecified => null,
        AndroidScreenOrientation.Portrait => "portrait",
        AndroidScreenOrientation.Landscape => "landscape",
        AndroidScreenOrientation.Sensor => "sensor",
        AndroidScreenOrientation.SensorPortrait => "sensorPortrait",
        AndroidScreenOrientation.SensorLandscape => "sensorLandscape",
        AndroidScreenOrientation.FullSensor => "fullSensor",
        _ => throw new ArgumentOutOfRangeException(nameof(orientation), orientation, "Unsupported Android screen orientation."),
    };

    private static string CreateLinkerVersionScript() =>
        """
        {
          global:
            xengine_android_player_*;
          local:
            *;
        };
        """;

    private static string CreateGlobalJson() =>
        """
        {
          "sdk": {
            "version": "11.0.100",
            "rollForward": "latestFeature",
            "allowPrerelease": false
          }
        }
        """;

    private static string CreateDirectoryBuildProps() =>
        """
        <Project>
          <PropertyGroup>
            <BaseIntermediateOutputPath>obj\</BaseIntermediateOutputPath>
            <MSBuildProjectExtensionsPath>$(BaseIntermediateOutputPath)</MSBuildProjectExtensionsPath>
          </PropertyGroup>
        </Project>
        """;

    private static async Task WriteDefaultThemesAsync(string projectRoot, CancellationToken cancellationToken)
    {
        const string baseStyles = """
            <?xml version="1.0" encoding="utf-8"?>
            <resources>
              <style name="Theme.XEngine.App" parent="@android:style/Theme.Material.NoActionBar.Fullscreen" />
              <style name="Theme.XEngine.Splash" parent="@style/Theme.XEngine.App" />
            </resources>
            """;
        await WriteTextAsync(
                Path.Combine(projectRoot, "Resources", "values", "styles.xml"),
                baseStyles,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task CopyLauncherIconAsync(
        string? applicationIconPath,
        string projectRoot,
        CancellationToken cancellationToken)
    {
        string destination = Path.Combine(projectRoot, "Resources", "mipmap", "ic_launcher.png");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);

        using Stream? source = string.IsNullOrWhiteSpace(applicationIconPath)
            ? new MemoryStream(MobileBrandingIcon.GetDefaultLauncherPng(), writable: false)
            : File.OpenRead(applicationIconPath);
        if (source == null)
            throw new InvalidOperationException("Missing embedded XEngine launcher icon.");

        await using FileStream output = new(
            destination,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            1024 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        await source.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
    }

    private static void CopyShaderPackage(string sourceDirectory, string projectRoot)
    {
        string source = Path.GetFullPath(sourceDirectory);
        string rawDir = Path.Combine(projectRoot, "Resources", "raw");
        Directory.CreateDirectory(rawDir);
        string destination = Path.Combine(rawDir, "android_vulkan.xshaderpack");
        XEngine.Runtime.RHI.Shaders.ShaderPackArchive.WriteFromDirectory(source, destination);
    }

    private static void CopyAssetPayload(string sourceDirectory, string projectRoot)
    {
        string source = Path.GetFullPath(sourceDirectory);
        string destinationRoot = Path.Combine(projectRoot, "Assets", "xengine");
        Directory.CreateDirectory(destinationRoot);
        string[] files = Directory.GetFiles(source, "*", SearchOption.AllDirectories);
        Array.Sort(files, StringComparer.Ordinal);
        for (int i = 0; i < files.Length; i++)
        {
            string relative = Path.GetRelativePath(source, files[i]).Replace('\\', '/');
            string destination = Path.Combine(destinationRoot, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(files[i], destination, overwrite: false);
        }
    }

    private static async Task CopyManagedDependenciesAsync(
        AndroidManagedDependencyCollection dependencies,
        string playerDirectory,
        CancellationToken cancellationToken)
    {
        string managedDir = Path.Combine(playerDirectory, "Managed");
        Directory.CreateDirectory(managedDir);
        for (int i = 0; i < dependencies.Assemblies.Count; i++)
        {
            AndroidManagedAssemblyInput assembly = dependencies.Assemblies[i];
            string destination = Path.Combine(managedDir, assembly.Name + ".dll");
            await using FileStream input = new(
                assembly.SourcePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                1024 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using FileStream output = new(
                destination,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                1024 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
        }
    }

    private static IReadOnlyList<string> CopyNativeAudioLibraries(
        string? nativeLibraryRoot,
        string projectRoot,
        IReadOnlyList<string> abis)
    {
        if (string.IsNullOrWhiteSpace(nativeLibraryRoot))
            return Array.Empty<string>();

        var copied = new List<string>(abis.Count);
        for (int i = 0; i < abis.Count; i++)
        {
            string abi = abis[i];
            string source = Path.Combine(nativeLibraryRoot, "android-" + abi, "native", "libminiaudioex.so");
            if (!File.Exists(source))
                source = Path.Combine(nativeLibraryRoot, AndroidAbiMapper.ToRuntimeIdentifier(abi), "native", "libminiaudioex.so");
            if (!File.Exists(source))
                continue;
            string destination = Path.Combine(projectRoot, "NativeLibraries", abi, "libminiaudioex.so");
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(source, destination, overwrite: false);
            copied.Add(abi);
        }
        return copied;
    }

    private static async Task WriteProjectMetadataAsync(
        string root,
        string metadataPath,
        AndroidPlayerProjectOptions options,
        string abi,
        string runtimeIdentifier,
        IReadOnlyList<string> permissions,
        IReadOnlyList<string> managedAssemblyNames,
        IReadOnlyList<string> nativeAudioAbis,
        CancellationToken cancellationToken)
    {
        string normalizedMetadata = Path.GetFullPath(metadataPath);
        string[] files = Directory.GetFiles(root, "*", SearchOption.AllDirectories);
        Array.Sort(files, StringComparer.Ordinal);
        var entries = new List<object>(files.Length);
        for (int i = 0; i < files.Length; i++)
        {
            if (string.Equals(Path.GetFullPath(files[i]), normalizedMetadata, PathComparison))
                continue;
            entries.Add(new
            {
                path = Path.GetRelativePath(root, files[i]).Replace('\\', '/'),
                sha256 = await HashFileAsync(files[i], cancellationToken).ConfigureAwait(false),
            });
        }

        string json = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            runtimeBackend = nameof(AndroidRuntimeBackend.NativeAOT),
            applicationId = options.ApplicationId,
            applicationLabel = options.ApplicationLabel,
            versionCode = options.VersionCode,
            versionName = options.VersionName,
            minSdkVersion = options.MinSdkVersion,
            targetSdkVersion = options.TargetSdkVersion,
            abi,
            runtimeIdentifier,
            outputMode = options.OutputMode.ToString(),
            toolchainFingerprint = options.ToolchainFingerprint,
            permissions,
            managedAssemblies = managedAssemblyNames,
            nativeAudioAbis,
            files = entries,
        }, s_jsonOptions);

        await WriteTextAsync(metadataPath, json, cancellationToken).ConfigureAwait(false);
    }

    private static IReadOnlyList<string> GetManagedAssemblyNames(AndroidManagedDependencyCollection? dependencies)
    {
        if (dependencies == null || dependencies.Assemblies.Count == 0)
            return Array.Empty<string>();
        var names = new string[dependencies.Assemblies.Count];
        for (int i = 0; i < names.Length; i++)
            names[i] = dependencies.Assemblies[i].Name;
        return names;
    }

    private static async Task<string> HashFileAsync(string path, CancellationToken cancellationToken)
    {
        await using FileStream stream = new(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            1024 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
    }

    private static Task WriteTextAsync(string path, string content, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string normalized = content.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd() + "\n";
        return File.WriteAllTextAsync(path, normalized, new UTF8Encoding(false), cancellationToken);
    }

    private static bool HasEntries(string path)
    {
        using IEnumerator<string> entries = Directory.EnumerateFileSystemEntries(path).GetEnumerator();
        return entries.MoveNext();
    }

    private static string Xml(string value) => System.Security.SecurityElement.Escape(value) ?? string.Empty;

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
