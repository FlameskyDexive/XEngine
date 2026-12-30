using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using System.Linq;

using XEngine.Editor.AssetBundles.PlatformVariants;
using XEngine.Editor.Build.Ios;
using XEngine.Editor.Build.Profiles;
using XEngine.Editor.Build.Web;
using XEngine.Editor.Importers;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Build;
using XEngine.Editor.Projects.Settings;
using XEngine.Editor.Theming;
using XEngine.Runtime;
using XEngine.Runtime.RHI;

namespace XEngine.Editor.Build;

/// <summary>
/// Build pipeline for Browser / WeChat / Douyin (<c>net11.0</c> + <c>browser-wasm</c>).
/// Generates a relocatable player, then publishes when <c>wasm-tools</c> is installed.
/// </summary>
public class WebBuildPipeline : BuildPipeline
{
    internal const string MissingWasmToolsError =
        "Generated net11.0 browser-wasm player sources. `dotnet publish -r browser-wasm` requires the wasm-tools workload.";

    public override string DisplayName => "Web";

    public override string Id => "xengine.web";

    public override string Icon => EditorIcons.Globe;

    public override string[] SupportedRuntimeIdentifiers => ["browser-wasm"];

    public override BuildResult Build(BuildSettings settings, BuildProgress? progress)
        => BuildAsync(Project.Current?.RootPath ?? "", settings, outputDirectory: null, progress)
            .GetAwaiter().GetResult();

    public override async Task<BuildResult> BuildAsync(
        string projectPath,
        BuildSettings settings,
        string? outputDirectory = null,
        BuildProgress? progress = null,
        CancellationToken cancellation = default)
    {
        Project? project = Project.Current;
        if (project != null)
        {
            return await BuildAsync(
                    BuildInvocationContext.FromActive(project, settings, outputDirectory),
                    progress,
                    cancellation)
                .ConfigureAwait(false);
        }

        return await BuildAsyncCore(
                projectPath,
                settings,
                context: null,
                outputDirectory,
                progress,
                cancellation)
            .ConfigureAwait(false);
    }

    public override Task<BuildResult> BuildAsync(
        BuildInvocationContext context,
        BuildProgress? progress = null,
        CancellationToken cancellation = default)
        => BuildAsyncCore(
            context.Project.RootPath,
            context.Settings,
            context,
            context.OutputDirectoryOverride,
            progress,
            cancellation);

    private async Task<BuildResult> BuildAsyncCore(
        string projectPath,
        BuildSettings settings,
        BuildInvocationContext? context,
        string? outputDirectory,
        BuildProgress? progress,
        CancellationToken cancellation)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            cancellation.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(settings);
            string exportRoot = PrepareExportRoot(projectPath, outputDirectory);
            progress?.Log("[Web] Generating browser-wasm player project...", 0.2f);

            WebBuildProfile profile = context != null
                ? context.GetPlatformProfile<WebBuildProfile>(GetType())
                : settings.GetProfile<WebBuildProfile>(GetType());
            ResolvedBuildOptions options = context?.Options ?? ResolvedBuildOptions.From(settings, outputDirectory);

            Guid defaultSceneGuid = Guid.Empty;
            string? stagedAssetPayload = null;
            string? mobileContent = null;
            IReadOnlyList<WebManagedAssemblyInput> userAssemblies = Array.Empty<WebManagedAssemblyInput>();
            IReadOnlyList<WebManagedTypeRoot> typeRoots = Array.Empty<WebManagedTypeRoot>();
            MiniGamePlatformDescriptor targetDescriptor = MiniGamePlatformRegistry.Get(profile.SubTarget);
            int assetCount = 0;
            bool webGpu = targetDescriptor.ResolveEffectiveWebGpu(profile.GraphicsMode == WebGraphicsMode.WebGpuWithWebGL2Fallback);
            WebResolvedFeatureManifest resolvedFeatures = BuildFeatureDetector.DetectWebFeatures(
                profile.FeatureStrip,
                collectedAssets: null,
                project: null,
                userAssemblies: null,
                platformAllowsWebGpu: webGpu);

            if (context != null && EditorAssetBackend.Instance != null)
            {
                progress?.Log("[Web] Collecting user scripts, scenes, assets, and offline WebGL2 shaders...", 0.1f);
                userAssemblies = WebManagedDependencyCollector.Collect(context.Project);
                AssetCollector.CollectionResult assets = CollectAssets(
                    context,
                    progress,
                    assetBundleOnly: options.PackagingMode == AssetPackagingMode.AssetBundle);

                assetCount = assets.AllAssets.Count;
                resolvedFeatures = BuildFeatureDetector.DetectWebFeatures(
                    profile.FeatureStrip,
                    assets.AllAssets,
                    context.Project,
                    userAssemblies,
                    platformAllowsWebGpu: webGpu);

                for (int i = 0; i < options.Scenes.Count; i++)
                {
                    if (options.Scenes[i].Enabled && options.Scenes[i].SceneGuid != Guid.Empty)
                    {
                        defaultSceneGuid = options.Scenes[i].SceneGuid;
                        break;
                    }
                }

                // Collect trim roots for user/runtime serialized types referenced by scenes & prefabs.
                var iosCompatAssemblies = new List<IosManagedAssemblyInput>(userAssemblies.Count + 1)
                {
                    new("XEngine.Runtime", typeof(EngineObject).Assembly.Location, "engine-runtime", "Web Runtime root"),
                };
                for (int i = 0; i < userAssemblies.Count; i++)
                    iosCompatAssemblies.Add(new(userAssemblies[i].Name, userAssemblies[i].SourcePath, userAssemblies[i].Role, "Web user assembly"));
                IosManagedTypeRootCollection collectedRoots = IosManagedTypeRootCollector.Collect(assets, iosCompatAssemblies);
                var mappedRoots = new List<WebManagedTypeRoot>(collectedRoots.Types.Count);
                for (int i = 0; i < collectedRoots.Types.Count; i++)
                    mappedRoots.Add(new WebManagedTypeRoot(collectedRoots.Types[i].AssemblyName, collectedRoots.Types[i].TypeName));
                typeRoots = mappedRoots;

                stagedAssetPayload = PrepareWebAssetPayload(context, profile, assets, defaultSceneGuid, resolvedFeatures, exportRoot, progress, out mobileContent);
            }

            WebPlayerProjectLayout layout = await WebPlayerProjectGenerator.GenerateAsync(
                    exportRoot,
                    CreateOptions(profile, options.PackagingMode, defaultSceneGuid, userAssemblies, typeRoots, projectPath, resolvedFeatures),
                    cancellation)
                .ConfigureAwait(false);

            progress?.Log("[Web] Player sources written to " + layout.RootDirectory, 0.45f);

            // A Browser player is compiled with browser exception handling and a browser
            // host. It cannot also be deployed to a mini-game, which uses its own host,
            // packaging and size budgets. Include the extra templates only on source export.
            IReadOnlyList<MiniGamePlatformDescriptor> activeMiniGameTargets = targetDescriptor.IsMiniGame
                ? [targetDescriptor]
                : profile.OutputMode == WebOutputMode.ExportProject
                    ? [MiniGamePlatformRegistry.WeChat, MiniGamePlatformRegistry.Douyin]
                    : [];

            if (profile.OutputMode == WebOutputMode.ExportProject)
            {
                if (stagedAssetPayload != null)
                {
                    if (profile.SubTarget == WebSubTarget.Browser)
                        WebAssetPackager.DistributePayload(
                            stagedAssetPayload,
                            Path.Combine(layout.RootDirectory, "Player", "wwwroot"),
                            Path.Combine(layout.RootDirectory, "cdn-remote"),
                            WebAssetDeliveryMode.SubpackageOnly,
                            profile.CdnBaseUrl,
                            browserMobileContent: mobileContent);
                    HashSet<string>? startScenePaths = profile.AssetDeliveryMode == WebAssetDeliveryMode.FourTierSubpackageAndCdn
                        ? WebAssetPackager.CollectStartSceneRelativePaths(stagedAssetPayload, defaultSceneGuid)
                        : null;
                    for (int i = 0; i < activeMiniGameTargets.Count; i++)
                    {
                        MiniGamePlatformDescriptor target = activeMiniGameTargets[i];
                        string targetDir = Path.Combine(layout.RootDirectory, target.OutputDirectoryName);
                        if (!Directory.Exists(targetDir))
                            continue;
                        if (profile.AssetDeliveryMode == WebAssetDeliveryMode.FourTierSubpackageAndCdn)
                        {
                            WebFourTierDistributionSummary fourTier = WebAssetPackager.DistributeFourTier(
                                stagedAssetPayload,
                                new WebFourTierDistributionOptions(
                                    MiniGameRootDirectory: targetDir,
                                    RemoteCdnDirectory: Path.Combine(layout.RootDirectory, "cdn-remote"),
                                    Descriptor: target,
                                    StartSceneRelativePaths: startScenePaths,
                                    LocalSubpackageBundlePatterns: profile.LocalSubpackageBundles,
                                    CdnBaseUrl: profile.CdnBaseUrl,
                                    AliasDisallowedLocalExtensionsToBin: true));
                            var allRoots = new List<string> { "dotnet/" };
                            allRoots.AddRange(fourTier.SubpackageRoots);
                            MiniGameManifestGenerator.RewriteManifestSubpackages(
                                targetDir,
                                target,
                                allRoots,
                                profile.DeviceOrientation,
                                profile.EnableIOSHighPerformanceMode,
                                profile.DownloadTimeoutMs);
                        }
                        else
                        {
                            WebAssetPackager.DistributePayload(
                                stagedAssetPayload,
                                Path.Combine(targetDir, "cdn"),
                                Path.Combine(layout.RootDirectory, "cdn-remote"),
                                profile.AssetDeliveryMode,
                                profile.CdnBaseUrl,
                                aliasDisallowedLocalExtensionsToBin: true);
                        }
                    }
                }
                WebPublishPlanner.WriteRuntimeBaseline(layout.RootDirectory);
                progress?.Log("[Web] Exported relocatable project (ExportProject mode, skipped dotnet publish).", 0.95f);
                return new BuildResult
                {
                    Success = true,
                    AssetCount = assetCount,
                    OutputPath = layout.RootDirectory,
                    Log = "Exported Web player project to " + layout.RootDirectory + " (" + profile.SubTarget + ")",
                    Duration = stopwatch.Elapsed,
                };
            }

            WebPublishPlan publish = WebPublishPlanner.Create(
                layout.ProjectPath,
                layout.RootDirectory,
                options.Config);
            progress?.Log("[Web] Publishing browser-wasm (wasm-tools, IsBrowserTarget=true)...", 0.65f);
            await WebPublishPlanner.RunAsync(publish, cancellation).ConfigureAwait(false);

            string framework = Path.Combine(publish.WwwRootDirectory, "_framework");
            if (!Directory.Exists(framework))
            {
                return Failure(
                    "dotnet publish did not produce wwwroot/_framework at " + framework + ".",
                    stopwatch.Elapsed,
                    layout.RootDirectory);
            }

            WebPublishPlanner.WriteStableFrameworkAliases(framework);
            HashSet<string>? publishStartScenePaths =
                stagedAssetPayload != null && profile.AssetDeliveryMode == WebAssetDeliveryMode.FourTierSubpackageAndCdn
                    ? WebAssetPackager.CollectStartSceneRelativePaths(stagedAssetPayload, defaultSceneGuid)
                    : null;
            for (int i = 0; i < activeMiniGameTargets.Count; i++)
            {
                MiniGamePlatformDescriptor target = activeMiniGameTargets[i];
                string targetDir = Path.Combine(layout.RootDirectory, target.OutputDirectoryName);
                if (!Directory.Exists(targetDir))
                    continue;
                IReadOnlyList<string>? extraSubpackageRoots = null;
                if (stagedAssetPayload != null && profile.AssetDeliveryMode == WebAssetDeliveryMode.FourTierSubpackageAndCdn)
                {
                    WebFourTierDistributionSummary fourTier = WebAssetPackager.DistributeFourTier(
                        stagedAssetPayload,
                        new WebFourTierDistributionOptions(
                            MiniGameRootDirectory: targetDir,
                            RemoteCdnDirectory: Path.Combine(layout.RootDirectory, "cdn-remote"),
                            Descriptor: target,
                            StartSceneRelativePaths: publishStartScenePaths,
                            LocalSubpackageBundlePatterns: profile.LocalSubpackageBundles,
                            CdnBaseUrl: profile.CdnBaseUrl,
                            AliasDisallowedLocalExtensionsToBin: true));
                    extraSubpackageRoots = fourTier.SubpackageRoots;
                }

                MiniGamePlatformKind legacyKind = target.SubTarget == WebSubTarget.Douyin
                    ? MiniGamePlatformKind.Douyin
                    : MiniGamePlatformKind.WeChat;
                MiniGamePackager.Pack(
                    framework,
                    targetDir,
                    new MiniGamePackOptions(
                        legacyKind,
                        PreferBrotliOnly: profile.UseBrotliWasmOnly || target.PreferBrotliWasmOnly,
                        DeviceOrientation: profile.DeviceOrientation,
                        EnableIOSHighPerformanceMode: profile.EnableIOSHighPerformanceMode,
                        CdnBaseUrl: profile.CdnBaseUrl,
                        DownloadTimeoutMs: profile.DownloadTimeoutMs,
                        MaxDevicePixelRatio: profile.MaxDevicePixelRatio,
                        Descriptor: target with { AllowWebGpu = target.AllowWebGpu && resolvedFeatures.EnableWebGpu },
                        Splash: MiniGameSplashOptions.FromProfile(profile),
                        ProjectRoot: projectPath,
                        MaxLocalCacheBytes: profile.MaxLocalCacheBytes,
                        DeferredCodeAssemblies: profile.DeferredCodeAssemblies,
                        ExtraSubpackageRoots: extraSubpackageRoots));
                if (stagedAssetPayload != null && profile.AssetDeliveryMode != WebAssetDeliveryMode.FourTierSubpackageAndCdn)
                {
                    WebAssetPackager.DistributePayload(
                        stagedAssetPayload,
                        Path.Combine(targetDir, "cdn"),
                        Path.Combine(layout.RootDirectory, "cdn-remote"),
                        profile.AssetDeliveryMode,
                        profile.CdnBaseUrl,
                        aliasDisallowedLocalExtensionsToBin: true);
                }
            }
            if (stagedAssetPayload != null && profile.SubTarget == WebSubTarget.Browser)
            {
                WebAssetPackager.DistributePayload(
                    stagedAssetPayload,
                    publish.WwwRootDirectory,
                    Path.Combine(layout.RootDirectory, "cdn-remote"),
                    WebAssetDeliveryMode.SubpackageOnly,
                    profile.CdnBaseUrl,
                    browserMobileContent: mobileContent);
            }
            if (targetDescriptor.IsMiniGame)
            {
                string targetDir = Path.Combine(layout.RootDirectory, targetDescriptor.OutputDirectoryName);
                WasmBinaryAuditor.AuditMiniGameAndWrite(layout.RootDirectory, targetDir, profile.SubTarget);
            }
            WebPackageSizeSnapshot size = WebPublishPlanner.WriteSizeReport(layout.RootDirectory, framework, resolvedFeatures);
            string sizeReport = Path.Combine(layout.RootDirectory, "verification", WebPublishPlanner.SizeReportFileName);
            size.Enforce(sizeReport);
            WebPublishPlanner.WriteRuntimeBaseline(layout.RootDirectory);
            progress?.Log("[Web] Published " + publish.WwwRootDirectory, 0.95f);
            return new BuildResult
            {
                Success = true,
                AssetCount = assetCount,
                OutputPath = layout.RootDirectory,
                Log = "Published " + publish.WwwRootDirectory + " (" + profile.SubTarget + ")",
                Duration = stopwatch.Elapsed,
            };
        }
        catch (Exception ex)
        {
            return Failure(ex.Message, stopwatch.Elapsed);
        }
    }

    public override string GetExecutablePath(string outputPath, BuildSettings settings)
    {
        string productName = ResolveProductName();
        string assemblyName = WebPlayerProjectGenerator.GetAssemblyName(productName);
        string published = Path.Combine(outputPath, "publish", "wwwroot", "index.html");
        if (File.Exists(published))
            return published;
        string www = Path.Combine(outputPath, "Player", "wwwroot", "index.html");
        if (File.Exists(www))
            return www;
        return Path.Combine(outputPath, "Player", assemblyName + ".csproj");
    }

    internal Func<string, string[], CancellationToken, Task<(int ExitCode, string Output)>>? LaunchCommandRunner { get; set; }
    internal Func<string?>? WeChatCliLocator { get; set; }
    internal Func<string?>? DouyinCliLocator { get; set; }

    public override async Task<BuildLaunchResult> LaunchAsync(
        BuildLaunchRequest request,
        CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Build == null || !request.Build.Success || string.IsNullOrWhiteSpace(request.Build.OutputPath))
            return BuildLaunchResult.Failed("Web Build & Run requires a successful build output directory.");

        WebBuildProfile profile = request.Settings.GetProfile<WebBuildProfile>(GetType());
        string outputRoot = Path.GetFullPath(request.Build.OutputPath);

        if (profile.SubTarget == WebSubTarget.WeChat)
            return await LaunchWeChatAsync(outputRoot, request.Progress, cancellation).ConfigureAwait(false);
        if (profile.SubTarget == WebSubTarget.Douyin)
            return await LaunchDouyinAsync(outputRoot, request.Progress, cancellation).ConfigureAwait(false);
        MiniGamePlatformDescriptor launchDescriptor = MiniGamePlatformRegistry.Get(profile.SubTarget);
        if (launchDescriptor.IsMiniGame)
            return await LaunchGenericMiniGameAsync(outputRoot, launchDescriptor, request.Progress, cancellation).ConfigureAwait(false);
        return await LaunchBrowserAsync(outputRoot, request.Settings, request.Progress, cancellation).ConfigureAwait(false);
    }

    private async Task<BuildLaunchResult> LaunchWeChatAsync(
        string outputRoot,
        BuildProgress? progress,
        CancellationToken cancellation)
    {
        string wechatDir = Path.Combine(outputRoot, "wechat");
        if (!Directory.Exists(wechatDir))
            return BuildLaunchResult.Failed("WeChat mini-game package directory was not found: " + wechatDir);

        string? cli = (WeChatCliLocator ?? (() => WebToolchainLocator.LocateWeChatCli()))();
        if (string.IsNullOrWhiteSpace(cli))
        {
            return BuildLaunchResult.Failed(
                $"WeChat DevTools CLI not found. Open '{wechatDir}' manually in WeChat DevTools or set {WebToolchainLocator.WeChatCliEnvVar}.");
        }

        progress?.Log($"[Web] Opening WeChat DevTools for '{wechatDir}'...", 0.96f);
        Func<string, string[], CancellationToken, Task<(int ExitCode, string Output)>> runner =
            LaunchCommandRunner ?? RunExternalCommandAsync;
        (int exitCode, string output) = await runner(cli, ["open", "--project", wechatDir], cancellation).ConfigureAwait(false);
        return exitCode == 0
            ? BuildLaunchResult.Succeeded("Opened WeChat DevTools: " + wechatDir, output)
            : BuildLaunchResult.Failed($"WeChat DevTools CLI exited with code {exitCode}.", output);
    }

    private async Task<BuildLaunchResult> LaunchDouyinAsync(
        string outputRoot,
        BuildProgress? progress,
        CancellationToken cancellation)
    {
        string douyinDir = Path.Combine(outputRoot, "douyin");
        if (!Directory.Exists(douyinDir))
            return BuildLaunchResult.Failed("Douyin mini-game package directory was not found: " + douyinDir);

        string? cli = (DouyinCliLocator ?? (() => WebToolchainLocator.LocateDouyinCli()))();
        if (string.IsNullOrWhiteSpace(cli))
        {
            return BuildLaunchResult.Failed(
                $"Douyin DevTools CLI not found. Import '{douyinDir}' manually in Douyin Developer Tools or set {WebToolchainLocator.DouyinCliEnvVar}.");
        }

        progress?.Log($"[Web] Opening Douyin DevTools for '{douyinDir}'...", 0.96f);
        Func<string, string[], CancellationToken, Task<(int ExitCode, string Output)>> runner =
            LaunchCommandRunner ?? RunExternalCommandAsync;
        bool isDouyinIdeCli = Path.GetFileNameWithoutExtension(cli)
            .Equals("douyinide", StringComparison.OrdinalIgnoreCase);
        string[] args = isDouyinIdeCli
            ? ["open-project-window", "-c", "XEngine", "--path", douyinDir, "--type", "microgame"]
            : ["open", "--project", douyinDir];
        (int exitCode, string output) = await runner(cli, args, cancellation).ConfigureAwait(false);
        return exitCode == 0
            ? BuildLaunchResult.Succeeded("Opened Douyin DevTools: " + douyinDir, output)
            : BuildLaunchResult.Failed($"Douyin DevTools CLI exited with code {exitCode}.", output);
    }

    private async Task<BuildLaunchResult> LaunchGenericMiniGameAsync(
        string outputRoot,
        MiniGamePlatformDescriptor descriptor,
        BuildProgress? progress,
        CancellationToken cancellation)
    {
        string targetDir = Path.Combine(outputRoot, descriptor.OutputDirectoryName);
        if (!Directory.Exists(targetDir))
            return BuildLaunchResult.Failed($"{descriptor.DisplayName} package directory was not found: {targetDir}");

        string? cli = descriptor.SubTarget == WebSubTarget.WeChatMiniProgram
            ? (WeChatCliLocator ?? (() => WebToolchainLocator.LocateWeChatCli()))()
            : WebToolchainLocator.LocateCliForPlatform(descriptor.SubTarget);
        if (string.IsNullOrWhiteSpace(cli))
        {
            return BuildLaunchResult.Failed(
                $"{descriptor.DisplayName} DevTools CLI not found. Import '{targetDir}' manually in {descriptor.DisplayName} Developer Tools.");
        }

        progress?.Log($"[Web] Opening {descriptor.DisplayName} DevTools for '{targetDir}'...", 0.96f);
        Func<string, string[], CancellationToken, Task<(int ExitCode, string Output)>> runner =
            LaunchCommandRunner ?? RunExternalCommandAsync;
        (int exitCode, string output) = await runner(cli, ["open", "--project", targetDir], cancellation).ConfigureAwait(false);
        return exitCode == 0
            ? BuildLaunchResult.Succeeded($"Opened {descriptor.DisplayName} DevTools: {targetDir}", output)
            : BuildLaunchResult.Failed($"{descriptor.DisplayName} DevTools CLI exited with code {exitCode}.", output);
    }

    private async Task<BuildLaunchResult> LaunchBrowserAsync(
        string outputRoot,
        BuildSettings settings,
        BuildProgress? progress,
        CancellationToken cancellation)
    {
        string entry = GetExecutablePath(outputRoot, settings);
        if (!File.Exists(entry))
            return BuildLaunchResult.Failed("Web build entry file not found: " + entry);

        progress?.Log($"[Web] Launching browser preview '{entry}'...", 0.96f);
        if (LaunchCommandRunner != null)
        {
            (int exitCode, string output) = await LaunchCommandRunner(entry, Array.Empty<string>(), cancellation).ConfigureAwait(false);
            return exitCode == 0
                ? BuildLaunchResult.Succeeded("Launched browser preview: " + entry, output)
                : BuildLaunchResult.Failed($"Browser launch exited with code {exitCode}.", output);
        }

        Process.Start(new ProcessStartInfo(entry) { UseShellExecute = true });
        return BuildLaunchResult.Succeeded("Opened Web preview: " + entry);
    }

    private static async Task<(int ExitCode, string Output)> RunExternalCommandAsync(
        string fileName,
        string[] arguments,
        CancellationToken cancellation)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        for (int i = 0; i < arguments.Length; i++)
            psi.ArgumentList.Add(arguments[i]);

        using var process = new Process { StartInfo = psi };
        if (!process.Start())
            return (-1, "Failed to start process: " + fileName);

        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(cancellation);
        Task<string> stderrTask = process.StandardError.ReadToEndAsync(cancellation);
        await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
        await process.WaitForExitAsync(cancellation).ConfigureAwait(false);
        return (process.ExitCode, (stdoutTask.Result + "\n" + stderrTask.Result).Trim());
    }

    private string PrepareWebAssetPayload(
        BuildInvocationContext context,
        WebBuildProfile profile,
        AssetCollector.CollectionResult assets,
        Guid defaultSceneGuid,
        WebResolvedFeatureManifest features,
        string exportRoot,
        BuildProgress? progress,
        out string? mobileContent)
    {
        mobileContent = null;
        Project project = context.Project;
        ResolvedBuildOptions options = context.Options;
        string stagedRoot = Path.Combine(project.BuildTempPath, "WebAssets-" + Guid.NewGuid().ToString("N"));
        string contentDir = Path.Combine(stagedRoot, "Content");
        string settingsDir = Path.Combine(stagedRoot, "Settings");
        string shadersDir = Path.Combine(stagedRoot, "Shaders");
        Directory.CreateDirectory(contentDir);
        Directory.CreateDirectory(settingsDir);

        TexturePlatformSettings textureSettings = new()
        {
            Platform = BuildTarget.Web,
            Override = true,
            MaxTextureSize = profile.MaxTextureSize > 0 ? profile.MaxTextureSize : 1024,
            Format = profile.TextureFormat,
        };
        textureSettings = context.Profile?.AssetImportOverrides.ApplyTo(textureSettings) ?? textureSettings;
        var textureOverrides = WebTextureVariantPackager.CreateSingleFormatOverrides(
            project,
            assets.AllAssets,
            textureSettings,
            profile.AstcBlockSize,
            context.CacheStore,
            context.CacheSpec);

        void WriteContent(string destination, Dictionary<Guid, byte[]> overrides, bool handheld)
        {
            bool compressMeshes = context.CompressMeshVertexData;
            _ = options.PackagingMode switch
            {
                AssetPackagingMode.LooseFiles => CopyLooseAssets(assets.AllAssets, destination, progress, overrides, compressMeshes, handheld: handheld),
                AssetPackagingMode.XEnginePak => PackAssets(assets.AllAssets, destination, options.MaxPakSizeMB, progress, overrides, compressMeshes, handheld: handheld),
                AssetPackagingMode.AssetBundle => PackAssetBundles(BuildTarget.Web, destination, progress, overrides, packedAssetGuids: null, compressMeshes, handheld),
                _ => throw new InvalidOperationException($"Unsupported Web asset packaging mode: {options.PackagingMode}"),
            };

            GenerateManifest(Path.Combine(destination, "asset_manifest.bin"), assets.AllAssets, assets.ResourcesMap, defaultSceneGuid);
        }

        // Only binary inputs differ. Reuse the imported textures and logical
        // addresses, and keep the additional files out of mini-game exports.
        if (profile.SubTarget == WebSubTarget.Browser &&
            !string.IsNullOrWhiteSpace(profile.MobileBinaryVariant))
        {
            mobileContent = stagedRoot + "-mobile";
            Directory.CreateDirectory(mobileContent);
            var handheld = new Dictionary<Guid, byte[]>(textureOverrides);
            BuildBinaryAssetVariants.MergeNamed(project, profile.MobileBinaryVariant, assets.AllAssets, handheld, progress);
            WriteContent(mobileContent, handheld, handheld: true);
        }
        BuildBinaryAssetVariants.Merge(project, context.Profile, assets.AllAssets, textureOverrides, progress);
        WriteContent(contentDir, textureOverrides, profile.SubTarget != WebSubTarget.Browser);
        ExportSettings(context, settingsDir, progress);

        if (profile.TextureVariantMode == WebTextureVariantMode.MultiVariantCdn)
        {
            string remoteCdnDir = Path.Combine(exportRoot, "cdn-remote");
            WebTextureVariantPackager.EmitMultiVariantManifest(
                stagedContentRoot: stagedRoot,
                variantOutputRoot: remoteCdnDir,
                manifestOutputDirectory: stagedRoot,
                astcBlockSize: profile.AstcBlockSize,
                project: project,
                baseSettings: textureSettings);
        }

        progress?.Log("[Web] Compiling offline WebGL2 (GLSL ES 3.00) shader variants...", 0.25f);
        VulkanShaderVariantCollection variants = WebGL2ShaderVariantCollector.CollectForBuild(assets.AllAssets);
        var selections = new List<ShaderArtifactBuildSelection>(WebGL2ShaderVariantCollector.CreateArtifactSelections(variants, features));
        if (features.EnableWebGpu)
        {
            // Start from the full variant set: the WebGL2 filter removes compute, VG and GI.
            progress?.Log("[Web] Compiling WebGPU WGSL variants alongside the WebGL2 fallback...", 0.27f);
            foreach (var variant in VulkanShaderVariantCollector.CollectForBuild(
                         assets.AllAssets, usePrimitiveFallbacks: features.Mode == WebFeatureStripMode.Auto).Descriptors)
                selections.Add(new(variant.ShaderAssetGuid, variant.PassName,
                    GraphicsBackend.WebGPU, variant.CanonicalKeywordSet));
        }
        if (selections.Count > 0)
        {
            progress?.Log($"[Web] Preparing {selections.Count} offline shader variants.", 0.28f);
            if (!ShaderImporter.CompileArtifactSelections(project, selections, allowMissingIndex: true, cancellation: progress?.CancellationToken ?? default))
                throw new InvalidOperationException("Failed to compile collected Web shader variants.");

            var selectedShaderGuids = new HashSet<Guid>();
            for (int i = 0; i < selections.Count; i++)
                selectedShaderGuids.Add(selections[i].ShaderAssetGuid);

            string rawShadersDir = Path.Combine(stagedRoot, "Shaders.raw");
            try
            {
                ShaderArtifactBuildPackager.Prepare(
                    project,
                    selectedShaderGuids,
                    rawShadersDir,
                    includeBuiltInShaders: false,
                    targetBackend: features.EnableWebGpu ? null : GraphicsBackend.WebGL2,
                    selections: selections);
                // .NET browser-wasm does not ship native libbrotli (BrotliDecoder throws
                // PlatformNotSupportedException). Write a ZIP/Deflate shaders.xshaderpack so
                // ShaderPackArchive.OpenProvider selects ZipAssetStreamProvider on Web/MiniGame.
                if (Directory.Exists(shadersDir))
                    Directory.Delete(shadersDir, recursive: true);
                Directory.CreateDirectory(shadersDir);
                string zipPackPath = Path.Combine(shadersDir, XEngine.Runtime.RHI.Shaders.ShaderPackArchive.DefaultFileName);
                System.IO.Compression.ZipFile.CreateFromDirectory(
                    rawShadersDir,
                    zipPackPath,
                    System.IO.Compression.CompressionLevel.SmallestSize,
                    includeBaseDirectory: false);
            }
            finally
            {
                if (Directory.Exists(rawShadersDir))
                    try { Directory.Delete(rawShadersDir, recursive: true); } catch { }
            }
        }

        return stagedRoot;
    }

    private static WebPlayerProjectOptions CreateOptions(
        WebBuildProfile profile,
        AssetPackagingMode packagingMode = AssetPackagingMode.LooseFiles,
        Guid defaultSceneGuid = default,
        IReadOnlyList<WebManagedAssemblyInput>? userAssemblies = null,
        IReadOnlyList<WebManagedTypeRoot>? typeRoots = null,
        string? projectRoot = null,
        WebResolvedFeatureManifest? features = null)
    {
        string productName = ResolveProductName();
        string runtimeProject = WebPlayerProjectGenerator.FindRuntimeProject(
            Path.GetDirectoryName(typeof(EngineObject).Assembly.Location) ?? Directory.GetCurrentDirectory());
        MiniGamePlatformDescriptor descriptor = MiniGamePlatformRegistry.Get(profile.SubTarget);
        bool simd = descriptor.ResolveEffectiveSimd(profile.WasmEnableSIMD);
        return new WebPlayerProjectOptions
        {
            ProjectName = productName,
            ApplicationId = string.IsNullOrWhiteSpace(profile.ApplicationId)
                ? "com.xengine.game"
                : profile.ApplicationId,
            ApplicationLabel = productName,
            SubTarget = profile.SubTarget,
            IncludeMiniGameTemplates = profile.OutputMode == WebOutputMode.ExportProject,
            WasmEnableSIMD = simd,
            CanvasSelector = string.IsNullOrWhiteSpace(profile.CanvasSelector)
                ? "#canvas"
                : profile.CanvasSelector,
            RuntimeProjectPath = runtimeProject,
            DefaultSceneGuid = defaultSceneGuid,
            PackagingMode = packagingMode,
            WeChatAppId = profile.WeChatAppId,
            DouyinAppId = profile.DouyinAppId,
            PlatformAppId = profile.PlatformAppId,
            DeviceOrientation = profile.DeviceOrientation,
            EnableIOSHighPerformanceMode = profile.EnableIOSHighPerformanceMode,
            CdnBaseUrl = profile.CdnBaseUrl,
            DownloadTimeoutMs = profile.DownloadTimeoutMs,
            MaxLocalCacheBytes = profile.MaxLocalCacheBytes,
            MaxDevicePixelRatio = profile.MaxDevicePixelRatio,
            Splash = MiniGameSplashOptions.FromProfile(profile),
            ProjectRoot = projectRoot,
            Features = features,
            EnableOpenDataContext = profile.EnableOpenDataContext,
            QuickGameSigning = new QuickGameSigningOptions(
                profile.QuickGameCertificatePath,
                profile.QuickGamePrivateKeyPath),
            UserAssemblies = userAssemblies ?? Array.Empty<WebManagedAssemblyInput>(),
            ManagedTypeRoots = typeRoots ?? Array.Empty<WebManagedTypeRoot>(),
        };
    }

    private static string ResolveProductName()
    {
        string productName = "XEngine";
        GeneralSettings? general = EditorRegistries.GetSettings<GeneralSettings>();
        if (!string.IsNullOrWhiteSpace(general?.ProductName))
            productName = general.ProductName;
        return productName;
    }

    private static string PrepareExportRoot(string projectPath, string? outputDirectory)
    {
        string raw = string.IsNullOrWhiteSpace(outputDirectory) ? "Builds" : outputDirectory;
        string resolved = Path.GetFullPath(Path.Combine(
            string.IsNullOrWhiteSpace(projectPath) ? Directory.GetCurrentDirectory() : projectPath,
            raw));

        string exportRoot = Path.Combine(resolved, "xengine-web-player");
        if (Directory.Exists(exportRoot) && HasEntries(exportRoot))
            exportRoot = Path.Combine(resolved, "xengine-web-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(exportRoot);
        return exportRoot;
    }

    private static bool HasEntries(string path)
    {
        using IEnumerator<string> entries = Directory.EnumerateFileSystemEntries(path).GetEnumerator();
        return entries.MoveNext();
    }

    private static BuildResult Failure(string errors, TimeSpan duration, string? outputPath = null) => new()
    {
        Success = false,
        Errors = errors,
        OutputPath = outputPath ?? string.Empty,
        Duration = duration,
    };
}
