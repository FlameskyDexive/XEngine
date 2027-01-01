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

using XEngine.Editor.Projects.Build;

namespace XEngine.Editor.Build.Web;

internal sealed class WebPlayerProjectOptions
{
    public string ProjectName { get; init; } = "XEngineGame";
    public string ApplicationId { get; init; } = "com.xengine.game";
    public string ApplicationLabel { get; init; } = "XEngine";
    public WebSubTarget SubTarget { get; init; } = WebSubTarget.Browser;
    public bool WasmEnableSIMD { get; init; } = true;
    public string CanvasSelector { get; init; } = "#canvas";
    public string RuntimeProjectPath { get; init; } = string.Empty;
    public Guid DefaultSceneGuid { get; init; }
    public XEngine.Runtime.AssetPackagingMode PackagingMode { get; init; } = XEngine.Runtime.AssetPackagingMode.LooseFiles;
    public string WeChatAppId { get; init; } = WebHostTemplates.WeChatGameTouristAppId;
    public string DouyinAppId { get; init; } = "testAppId";
    public string PlatformAppId { get; init; } = string.Empty;
    public string DeviceOrientation { get; init; } = "landscape";
    public bool EnableIOSHighPerformanceMode { get; init; } = true;
    public string CdnBaseUrl { get; init; } = string.Empty;
    public int DownloadTimeoutMs { get; init; } = MiniGamePlatformRegistry.DefaultMiniGameDownloadTimeoutMs;
    public long MaxLocalCacheBytes { get; init; } = MiniGameCacheAndDownloaderTemplate.DefaultMaxLocalCacheBytes;
    public float MaxDevicePixelRatio { get; init; } = 2.0f;
    public MiniGameSplashOptions? Splash { get; init; }
    public string? ProjectRoot { get; init; }
    public WebResolvedFeatureManifest? Features { get; init; }
    public bool EnableOpenDataContext { get; init; }
    public QuickGameSigningOptions? QuickGameSigning { get; init; }
    public bool EnableSelectiveAot { get; init; } = true;
    public bool IncludeMiniGameTemplates { get; init; } = true;
    public IReadOnlyList<WebManagedAssemblyInput> UserAssemblies { get; init; } = Array.Empty<WebManagedAssemblyInput>();
    public IReadOnlyList<WebManagedTypeRoot> ManagedTypeRoots { get; init; } = Array.Empty<WebManagedTypeRoot>();
}

internal sealed record WebPlayerProjectLayout(
    string RootDirectory,
    string ProjectPath,
    string OwnershipManifestPath,
    string AssemblyName,
    string RuntimeIdentifier,
    WebSubTarget SubTarget,
    bool WasmEnableSIMD);

/// <summary>
/// Creates a relocatable <c>net11.0</c> + <c>browser-wasm</c> player with Browser / WeChat / Douyin
/// canvas adapters. Publish still requires the <c>wasm-tools</c> workload.
/// </summary>
internal static class WebPlayerProjectGenerator
{
    private const int OwnershipSchemaVersion = 1;
    private static readonly UTF8Encoding s_utf8NoBom = new(false);
    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    internal static async Task<WebPlayerProjectLayout> GenerateAsync(
        string outputDirectory,
        WebPlayerProjectOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentNullException.ThrowIfNull(options);

        string root = Path.GetFullPath(outputDirectory);
        if (Directory.Exists(root) && HasEntries(root))
            throw new IOException($"Web export directory must be empty: {root}");

        ValidateOptions(options);
        MiniGamePlatformDescriptor descriptor = MiniGamePlatformRegistry.Get(options.SubTarget);
        string assemblyName = GetAssemblyName(options.ProjectName);
        bool simd = descriptor.ResolveEffectiveSimd(options.WasmEnableSIMD);
        bool wasmEh = descriptor.AllowWasmExceptionHandling;
        WebResolvedFeatureManifest resolvedFeatures = options.Features
            ?? WebResolvedFeatureManifest.AllEnabled(allowWebGpu: descriptor.AllowWebGpu);
        bool linkWebGpu = descriptor.AllowWebGpu && resolvedFeatures.EnableWebGpu;
        string playerDirectory = Path.Combine(root, "Player");
        string wwwDirectory = Path.Combine(playerDirectory, "wwwroot");
        string projectPath = Path.Combine(playerDirectory, assemblyName + ".csproj");
        string ownershipManifestPath = Path.Combine(root, "xengine-web-project.json");

        Directory.CreateDirectory(playerDirectory);
        Directory.CreateDirectory(wwwDirectory);
        string nativeDir = Path.Combine(
            Path.GetDirectoryName(options.RuntimeProjectPath)!,
            "Platforms", "Browser", "native");
        string nativeDestDir = Path.Combine(playerDirectory, "native");
        CopyNativeIfExists(nativeDir, nativeDestDir, "xengine_webgl2.c");
        CopyNativeIfExists(nativeDir, nativeDestDir, "xengine_web_image.c");
        CopyNativeIfExists(nativeDir, nativeDestDir, "xengine_minigame_host.c");
        if (linkWebGpu)
        {
            CopyNativeIfExists(nativeDir, nativeDestDir, "xengine_webgpu.c");
            CopyEmdawnwebgpuPackage(options.RuntimeProjectPath, playerDirectory);
        }

        IReadOnlyList<string> profiledAssemblies = Array.Empty<string>();
        if (options.EnableSelectiveAot)
        {
            string? runtimeDir = Path.GetDirectoryName(typeof(XEngine.Runtime.EngineObject).Assembly.Location);
            List<string> candidates = WebAotProfileGenerator.CollectCandidateAssemblies(runtimeDir, options.UserAssemblies);
            WebAotProfileSummary aotSummary = WebAotProfileGenerator.Generate(
                Path.Combine(playerDirectory, WebAotProfileGenerator.ProfileFileName),
                candidates);
            profiledAssemblies = aotSummary.ProfiledAssemblyNames;
        }

        await WriteTextAsync(
                projectPath,
                CreateProject(options, assemblyName, simd, wasmEh, linkWebGpu, profiledAssemblies, resolvedFeatures),
                cancellationToken)
            .ConfigureAwait(false);
        await WriteTextAsync(
                Path.Combine(playerDirectory, "BrowserPlayer.cs"),
                WebManagedPlayerSource.CreatePlayer(options),
                cancellationToken)
            .ConfigureAwait(false);
        await WriteTextAsync(
                Path.Combine(playerDirectory, WebManagedTrimRoots.SourceFileName),
                WebManagedTrimRoots.CreateSource(options.ManagedTypeRoots),
                cancellationToken)
            .ConfigureAwait(false);
        WebManagedTrimRoots.WriteDescriptor(
            Path.Combine(playerDirectory, WebManagedTrimRoots.DescriptorFileName),
            assemblyName,
            options.UserAssemblies,
            resolvedFeatures);
        await WriteTextAsync(
                Path.Combine(wwwDirectory, "index.html"),
                WebHostTemplates.CreateIndexHtml(options.ApplicationLabel),
                cancellationToken)
            .ConfigureAwait(false);
        await WriteTextAsync(
                Path.Combine(wwwDirectory, "main.js"),
                WebHostTemplates.CreateBrowserMainJs(linkWebGpu),
                cancellationToken)
            .ConfigureAwait(false);

        IReadOnlyList<MiniGamePlatformDescriptor> miniGameTargets = descriptor.IsMiniGame
            ? [descriptor]
            : options.IncludeMiniGameTemplates
                ? [MiniGamePlatformRegistry.WeChat, MiniGamePlatformRegistry.Douyin]
                : [];

        for (int i = 0; i < miniGameTargets.Count; i++)
        {
            MiniGamePlatformDescriptor target = miniGameTargets[i] with { AllowWebGpu = miniGameTargets[i].AllowWebGpu && linkWebGpu };
            string targetDir = Path.Combine(root, target.OutputDirectoryName);
            string appId = ResolveAppId(options, target);
            MiniGameManifestGenerator.WriteInitialProjectFiles(
                targetDir,
                target,
                options.ApplicationLabel,
                appId,
                options.DeviceOrientation,
                options.EnableIOSHighPerformanceMode,
                options.DownloadTimeoutMs,
                options.EnableOpenDataContext,
                options.QuickGameSigning);
            WebHostTemplates.WriteMiniGameHostFiles(
                targetDir,
                target,
                options.CdnBaseUrl,
                options.MaxDevicePixelRatio,
                options.Splash,
                options.ProjectRoot,
                options.MaxLocalCacheBytes);
        }
        await WriteOwnershipManifestAsync(
                root,
                ownershipManifestPath,
                assemblyName,
                options.SubTarget,
                simd,
                wasmEh,
                linkWebGpu,
                resolvedFeatures,
                cancellationToken)
            .ConfigureAwait(false);

        return new WebPlayerProjectLayout(
            root,
            projectPath,
            ownershipManifestPath,
            assemblyName,
            "browser-wasm",
            options.SubTarget,
            simd);
    }

    internal static string GetAssemblyName(string projectName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectName);
        return SanitizeIdentifier(projectName) + ".Web";
    }

    internal static string FindRuntimeProject(string searchRoot)
    {
        string? directory = Path.GetFullPath(searchRoot);
        if (File.Exists(directory))
            directory = Path.GetDirectoryName(directory);
        while (directory != null)
        {
            string candidate = Path.Combine(directory, "XEngine.Runtime", "XEngine.Runtime.csproj");
            if (File.Exists(candidate))
                return candidate;
            directory = Path.GetDirectoryName(directory);
        }
        throw new FileNotFoundException(
            "XEngine.Runtime.csproj was not found. The Web player must ProjectReference the engine Runtime with IsBrowserTarget.");
    }

    private static void ValidateOptions(WebPlayerProjectOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.ProjectName))
            throw new ArgumentException("Web project name cannot be empty.", nameof(options));
        if (string.IsNullOrWhiteSpace(options.RuntimeProjectPath) || !File.Exists(options.RuntimeProjectPath))
            throw new FileNotFoundException("Web player requires XEngine.Runtime.csproj.", options.RuntimeProjectPath);
        if (string.IsNullOrWhiteSpace(options.CanvasSelector))
            throw new ArgumentException("Canvas selector cannot be empty.", nameof(options));
    }

    private static string CreateProject(
        WebPlayerProjectOptions options,
        string assemblyName,
        bool simd,
        bool wasmEh,
        bool linkWebGpu,
        IReadOnlyList<string> profiledAssemblies,
        WebResolvedFeatureManifest features)
    {
        string runtimePath = options.RuntimeProjectPath.Replace('\\', '/');
        string simdValue = simd ? "true" : "false";
        string ehValue = wasmEh ? "true" : "false";
        string aotProps = string.Empty;
        string aotTarget = string.Empty;
        if (options.EnableSelectiveAot && profiledAssemblies.Count > 0)
        {
            var cond = new StringBuilder();
            for (int i = 0; i < profiledAssemblies.Count; i++)
            {
                if (i > 0) cond.Append(" and ");
                cond.Append("'%(_XEngineAotCandidates.Filename)' != '");
                cond.Append(Xml(profiledAssemblies[i]));
                cond.Append('\'');
            }
            aotProps = $"""
                <RunAOTCompilation Condition="'$(Configuration)' == 'Release' and Exists('$(MSBuildThisFileDirectory){WebAotProfileGenerator.ProfileFileName}')">true</RunAOTCompilation>
                <WasmStripILAfterAOT>false</WasmStripILAfterAOT>
                <WasmNativeDebugSymbols>false</WasmNativeDebugSymbols>
                <WasmNativeStrip>true</WasmNativeStrip>
                <WasmBitcodeCompileOptimizationFlag>-O2</WasmBitcodeCompileOptimizationFlag>
                <EmccLinkOptimizationFlag>-Oz</EmccLinkOptimizationFlag>
                <WasmAotProfilePath Condition="Exists('$(MSBuildThisFileDirectory){WebAotProfileGenerator.ProfileFileName}')">$(MSBuildThisFileDirectory){WebAotProfileGenerator.ProfileFileName}</WasmAotProfilePath>
            """;
            aotTarget = $"""
              <!-- Profile-guided selective AOT: compile only profiled hot engine/game assemblies,
                   leaving cold BCL/third-party assemblies interpreted to stay well under the 4 MiB
                   WeChat/Douyin dotnet.native.wasm.br main-package budget. -->
              <Target Name="_XEngineSelectHotAotAssemblies" BeforeTargets="_WasmAotCompileApp" Condition="'$(_WasmShouldAOT)' == 'true'">
                <ItemGroup>
                  <_XEngineAotCandidates Include="@(_WasmAssembliesInternal)" />
                  <_AOT_InternalForceInterpretAssemblies Include="%(_XEngineAotCandidates.Identity)" Condition="{cond}" />
                </ItemGroup>
              </Target>
            """;
        }
        const string hostExports =
            ",--export=xengine_web_begin_image,--export=xengine_web_check_image,--export=xengine_web_release_image,--export=xengine_webgl2_write_image" +
            ",--export=xengine_host_register_callbacks,--export=xengine_host_is_ready,--export=xengine_host_tick,--export=xengine_host_pointer,--export=xengine_host_wheel,--export=xengine_host_resize,--export=xengine_host_visibility,--export=xengine_host_memory_warning,--export=xengine_host_safe_area,--export=xengine_host_download_complete,--export=xengine_host_ime_input,--export=xengine_host_alloc,--export=xengine_host_free,--export=xengine_host_dispatch_command,--export=xengine_host_read_package_file,--export=xengine_host_read_storage_all,--export=xengine_host_start_download";
        string extraFlags = linkWebGpu
            ? $"""
                <EmccFlags>$(EmccFlags) --use-port=native/emdawnwebgpu_pkg/emdawnwebgpu.port.py:cpp_bindings=false</EmccFlags>
                <EmccExtraLDFlags>$(EmccExtraLDFlags) -sDEFAULT_TO_CXX=1 -sMIN_WEBGL_VERSION=2 -sMAX_WEBGL_VERSION=2 -sFULL_ES3=1 -Wl,--export=xengine_webgl2_create,--export=xengine_webgl2_make_current,--export=xengine_webgl2_get_proc_address,--export=xengine_webgl2_clear_rgba8,--export=xengine_webgl2_canvas_width,--export=xengine_webgl2_canvas_height,--export=xengine_webgl2_start_main_loop,--export=xengine_webgl2_on_native_frame,--export=xengine_webgl2_frame_count,--export=xengine_webgpu_create_canvas_surface,--export=xengine_webgpu_import_adapter,--export=xengine_webgpu_import_device,--export=xengine_webgpu_write_image{hostExports}</EmccExtraLDFlags>
            """
            : $"""
                <EmccExtraLDFlags>$(EmccExtraLDFlags) -sMIN_WEBGL_VERSION=2 -sMAX_WEBGL_VERSION=2 -sFULL_ES3=1 -Wl,--export=xengine_webgl2_create,--export=xengine_webgl2_make_current,--export=xengine_webgl2_get_proc_address,--export=xengine_webgl2_clear_rgba8,--export=xengine_webgl2_canvas_width,--export=xengine_webgl2_canvas_height,--export=xengine_webgl2_start_main_loop,--export=xengine_webgl2_on_native_frame,--export=xengine_webgl2_frame_count{hostExports}</EmccExtraLDFlags>
            """;
        string nativeRefs = linkWebGpu
            ? """
                <NativeFileReference Include="native/xengine_webgl2.c" />
                <NativeFileReference Include="native/xengine_web_image.c" />
                <NativeFileReference Include="native/xengine_minigame_host.c" />
                <NativeFileReference Include="native/xengine_webgpu.c" />
            """
            : """
                <NativeFileReference Include="native/xengine_webgl2.c" />
                <NativeFileReference Include="native/xengine_web_image.c" />
                <NativeFileReference Include="native/xengine_minigame_host.c" />
            """;
        var userRefsBuilder = new StringBuilder();
        for (int i = 0; i < options.UserAssemblies.Count; i++)
        {
            WebManagedAssemblyInput asm = options.UserAssemblies[i];
            userRefsBuilder.Append("    <Reference Include=\"");
            userRefsBuilder.Append(Xml(asm.Name));
            userRefsBuilder.Append("\"><HintPath>");
            userRefsBuilder.Append(Xml(asm.SourcePath.Replace('\\', '/')));
            userRefsBuilder.AppendLine("</HintPath></Reference>");
        }
        string userRefs = userRefsBuilder.ToString();
        var featureSwitchesBuilder = new StringBuilder();
        IReadOnlyList<string> disabledSwitches = features.GetDisabledSwitchNames();
        for (int i = 0; i < disabledSwitches.Count; i++)
        {
            featureSwitchesBuilder.Append("    <RuntimeHostConfigurationOption Include=\"");
            featureSwitchesBuilder.Append(Xml(disabledSwitches[i]));
            featureSwitchesBuilder.AppendLine("\" Value=\"false\" Trim=\"true\" />");
        }
        // TrimMode=partial skips assemblies without IsTrimmable=true; opt in pure math/disabled physics libraries
        // so unused Silk.NET.Maths types and feature-stripped Jitter2/Box2D.NET payloads are linked out cleanly.
        featureSwitchesBuilder.AppendLine("    <TrimmableAssembly Include=\"Silk.NET.Maths\" />");
        if (!features.EnablePhysics3D)
            featureSwitchesBuilder.AppendLine("    <TrimmableAssembly Include=\"Jitter2\" />");
        if (!features.EnablePhysics2D)
            featureSwitchesBuilder.AppendLine("    <TrimmableAssembly Include=\"Box2D.NET\" />");
        string featureSwitchItems = featureSwitchesBuilder.ToString();
        string defineSymbol = MiniGamePlatformRegistry.Get(options.SubTarget).DefineSymbol;
        string subTargetDefine = string.IsNullOrEmpty(defineSymbol) ? string.Empty : ";" + defineSymbol;
        var runtimeExtraProps = new StringBuilder("IsBrowserTarget=true");
        if (!linkWebGpu)
            runtimeExtraProps.Append(";XEngineIncludeWebGPU=false");
        if (!features.Enable3D)
            runtimeExtraProps.Append(";XEngineInclude3DAssets=false");
        if (!features.EnablePostProcessing)
            runtimeExtraProps.Append(";XEngineIncludePostProcessAssets=false");
        string runtimeAdditionalProps = runtimeExtraProps.ToString();
        return $"""
            <Project Sdk="Microsoft.NET.Sdk.WebAssembly">
              <PropertyGroup>
                <TargetFramework>net11.0</TargetFramework>
                <RuntimeIdentifier>browser-wasm</RuntimeIdentifier>
                <OutputType>Exe</OutputType>
                <AssemblyName>{Xml(assemblyName)}</AssemblyName>
                <RootNamespace>XEngine.Generated.Web</RootNamespace>
                <Nullable>enable</Nullable>
                <ImplicitUsings>disable</ImplicitUsings>
                <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
                <InvariantGlobalization>true</InvariantGlobalization>
                <ServerGarbageCollection>false</ServerGarbageCollection>
                <PublishTrimmed>true</PublishTrimmed>
                <TrimMode>partial</TrimMode>
                <JsonSerializerIsReflectionEnabledByDefault>true</JsonSerializerIsReflectionEnabledByDefault>
                <WasmEnableThreads>false</WasmEnableThreads>
                <WasmEnableSIMD>{simdValue}</WasmEnableSIMD>
                <WasmEnableExceptionHandling>{ehValue}</WasmEnableExceptionHandling>
                <WasmBuildNative>true</WasmBuildNative>
                {aotProps}
                <WasmMainJSPath>wwwroot/main.js</WasmMainJSPath>
                <!-- The SDK emcc cache is frozen. Emscripten computes a relative path between
                     its SDK and the writable port cache, so they must be on the same Windows drive.
                     Keep private SDKs on non-system drives working when building next to the SDK. -->
                <WasmCachePath>$(MSBuildThisFileDirectory)obj/emcc-cache/</WasmCachePath>
                <WasmCachePath Condition="'$(OS)' == 'Windows_NT' and '$([System.IO.Path]::GetPathRoot($(MSBuildSDKsPath)))' == '$([System.IO.Path]::GetPathRoot($(LocalAppData)))'">$(LocalAppData)\Temp\xengine-emcc-cache\</WasmCachePath>
                <!-- Long project-local paths can exceed the Windows process command line
                     limit while building libc. Allow a short shared per-SDK cache on the
                     toolchain drive without modifying SDK files or freezing the cache. -->
                <WasmCachePath Condition="'$(XEngineWasmCachePath)' != ''">$(XEngineWasmCachePath)</WasmCachePath>
                {extraFlags}
                <IsBrowserTarget>true</IsBrowserTarget>
                <DefineConstants>$(DefineConstants);XENGINE_WEB;XENGINE_MOBILE{subTargetDefine}</DefineConstants>
                <XEngineEnableAnalyzers>false</XEngineEnableAnalyzers>
                <OverrideHtmlAssetPlaceholders>true</OverrideHtmlAssetPlaceholders>
                <StaticWebAssetFingerprintingEnabled>false</StaticWebAssetFingerprintingEnabled>
                <StaticWebAssetsFingerprintContent>false</StaticWebAssetsFingerprintContent>
                <!-- Fingerprinted `_framework/dotnet.*.js` breaks `import './_framework/dotnet.js'`
                     and WeChat/Douyin path instantiate (they need a stable package-relative name). -->
              </PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="{Xml(runtimePath)}">
                  <AdditionalProperties>{runtimeAdditionalProps}</AdditionalProperties>
                </ProjectReference>
                <TrimmerRootDescriptor Include="{WebManagedTrimRoots.DescriptorFileName}" />
                {featureSwitchItems}
                {nativeRefs}
                {userRefs}
              </ItemGroup>
              {aotTarget}
              <!-- The WebAssembly SDK compiles runtime.c with wasm_m2n_invoke.g.h but does not
                   list that header as a dependency, so incremental publishes keep a stale
                   interp-to-native table (missing VFFFF etc.). -->
              <Target Name="_XEngineRebuildMonoRuntimeForInterpTrampolines" AfterTargets="_GenerateManagedToNative">
                <Delete Files="$(_WasmIntermediateOutputPath)runtime.o" />
              </Target>
            </Project>
            """;
    }

    private static async Task WriteOwnershipManifestAsync(
        string root,
        string manifestPath,
        string assemblyName,
        WebSubTarget subTarget,
        bool simd,
        bool wasmEh,
        bool linkWebGpu,
        WebResolvedFeatureManifest features,
        CancellationToken cancellationToken)
    {
        string normalizedManifestPath = Path.GetFullPath(manifestPath);
        string[] files = Directory.GetFiles(root, "*", SearchOption.AllDirectories);
        Array.Sort(files, StringComparer.Ordinal);
        var entries = new List<object>(files.Length);
        for (int i = 0; i < files.Length; i++)
        {
            if (string.Equals(Path.GetFullPath(files[i]), normalizedManifestPath, StringComparison.OrdinalIgnoreCase))
                continue;
            string relativePath = Path.GetRelativePath(root, files[i]).Replace('\\', '/');
            entries.Add(new
            {
                path = relativePath,
                sha256 = await HashFileAsync(files[i], cancellationToken).ConfigureAwait(false),
            });
        }

        await WriteTextAsync(
                manifestPath,
                JsonSerializer.Serialize(new
                {
                    schemaVersion = OwnershipSchemaVersion,
                    platform = "web",
                    runtimeIdentifier = "browser-wasm",
                    subTarget = subTarget.ToString(),
                    wasmEnableSIMD = simd,
                    wasmEnableExceptionHandling = wasmEh,
                    wasmEnableThreads = false,
                    graphics = linkWebGpu ? "WebGPU+WebGL2" : "WebGL2",
                    assemblyName,
                    featureStrip = features.ToReportObject(),
                    files = entries,
                }, s_jsonOptions),
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static void CopyEmdawnwebgpuPackage(string runtimeProjectPath, string playerDirectory)
    {
        string? runtimeDir = Path.GetDirectoryName(runtimeProjectPath);
        string? repoRoot = runtimeDir != null ? Path.GetDirectoryName(runtimeDir) : null;
        if (repoRoot == null)
            return;
        string source = Path.Combine(repoRoot, "ThirdParty", "emdawnwebgpu_pkg");
        if (!Directory.Exists(source))
            source = Path.Combine(repoRoot, "ThirdParty", "emdawnwebgpu", "extract", "emdawnwebgpu_pkg");
        if (!Directory.Exists(source))
            return;
        string dest = Path.Combine(playerDirectory, "native", "emdawnwebgpu_pkg");
        CopyDirectory(source, dest);
    }

    private static void CopyDirectory(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (string file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(sourceDir, file);
            string target = Path.Combine(destDir, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    private static void CopyNativeIfExists(string sourceDir, string destDir, string fileName)
    {
        string source = Path.Combine(sourceDir, fileName);
        if (!File.Exists(source))
            return;
        Directory.CreateDirectory(destDir);
        File.Copy(source, Path.Combine(destDir, fileName), overwrite: true);
    }

    private static async Task<string> HashFileAsync(string path, CancellationToken cancellationToken)
    {
        await using FileStream stream = File.OpenRead(path);
        byte[] hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static async Task WriteTextAsync(string path, string contents, CancellationToken cancellationToken)
    {
        await File.WriteAllTextAsync(path, contents.Replace("\r\n", "\n"), s_utf8NoBom, cancellationToken)
            .ConfigureAwait(false);
    }

    internal static string SanitizeIdentifier(string value)
    {
        var result = new StringBuilder(value.Length + 1);
        if (value.Length == 0 || !IsIdentifierStart(value[0]))
            result.Append('_');
        for (int i = 0; i < value.Length; i++)
            result.Append(IsIdentifierPart(value[i]) ? value[i] : '_');
        return result.ToString();
    }

    private static string ResolveAppId(WebPlayerProjectOptions options, MiniGamePlatformDescriptor target)
    {
        if (!string.IsNullOrWhiteSpace(options.PlatformAppId))
            return options.PlatformAppId.Trim();
        return target.SubTarget switch
        {
            WebSubTarget.WeChat => options.WeChatAppId,
            WebSubTarget.Douyin => options.DouyinAppId,
            _ => target.DefaultAppId,
        };
    }

    private static bool IsIdentifierStart(char value) => value == '_' || char.IsLetter(value);
    private static bool IsIdentifierPart(char value) => value == '_' || char.IsLetterOrDigit(value);
    private static string Xml(string value) => System.Security.SecurityElement.Escape(value) ?? string.Empty;

    private static bool HasEntries(string path)
    {
        using IEnumerator<string> entries = Directory.EnumerateFileSystemEntries(path).GetEnumerator();
        return entries.MoveNext();
    }
}
