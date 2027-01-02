using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using XEngine.Editor.Build.Profiles;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Importers;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Scripting;
using XEngine.Editor.Projects.Settings;
using XEngine.Runtime;
using XEngine.Runtime.Backends.D3D12;
using XEngine.Runtime.RHI;

namespace XEngine.Editor.Build;

/// <summary>
/// Build pipeline for Windows, Linux, and macOS desktop targets.
/// </summary>
public class DesktopBuildPipeline : BuildPipeline
{
    public override string DisplayName => "Desktop";
    public override string Id => "xengine.desktop";
    public override string[] SupportedRuntimeIdentifiers => ["win-x64", "linux-x64", "linux-arm64", "osx-x64", "osx-arm64"];

    public override BuildResult Build(BuildSettings settings, BuildProgress? progress)
    {
        return BuildAsync(Project.Current!.RootPath, settings, outputDirectory: null).GetAwaiter().GetResult();
    }

    public override async Task<BuildResult> BuildAsync(
        string projectPath,
        BuildSettings settings,
        string? outputDirectory = null,
        BuildProgress? progress = null,
        CancellationToken cancellation = default)
    {
        var project = Project.Current;
        if (project == null)
            return new BuildResult { Success = false, Errors = "No project open." };

        return await BuildAsync(
                BuildInvocationContext.FromActive(project, settings, outputDirectory),
                progress,
                cancellation)
            .ConfigureAwait(false);
    }

    public override async Task<BuildResult> BuildAsync(
        BuildInvocationContext context,
        BuildProgress? progress = null,
        CancellationToken cancellation = default)
    {
        // Direct callers have no overwrite prompt or post-processors. They still
        // need a private workspace for pruning files and assembling .app bundles.
        try
        {
            var output = DesktopBuildOutput.Resolve(context);
            using var staging = output.BeginStaging(context, overwrite: false);
            var result = await BuildStagedAsync(context, staging, progress, cancellation).ConfigureAwait(false);
            if (result.Success)
            {
                cancellation.ThrowIfCancellationRequested();
                staging.Publish();
            }
            result.OutputPath = output.Folder;
            return result;
        }
        catch (Exception ex)
        {
            return new BuildResult { Errors = ex.ToString() };
        }
    }

    internal async Task<BuildResult> BuildStagedAsync(
        BuildInvocationContext context, DesktopBuildOutput.Staging staging,
        BuildProgress? progress, CancellationToken cancellation)
    {
        var sw = Stopwatch.StartNew();

        context = context.WithOutputDirectory(staging.Folder);
        var project = context.Project;
        var settings = context.Settings;
        try
        {
            DesktopBuildProfile desktopProfile = context.GetPlatformProfile<DesktopBuildProfile>(this.GetType());
            bool isNativeAot = desktopProfile.IsNativeAot;
            if (isNativeAot && !IsNativeAotHost(desktopProfile.Platform))
                return new BuildResult
                {
                    Success = false,
                    Errors = $"Desktop NativeAOT for {desktopProfile.RuntimeIdentifier} requires a {desktopProfile.Platform} build host. " +
                        "Build on the target OS or choose CoreCLR (JIT) for cross-OS publishing."
                };
            string deployment = isNativeAot ? "NativeAOT"
                : !desktopProfile.SelfContained ? "CoreCLR (JIT, framework-dependent)"
                : desktopProfile.IsSingleFile ? "CoreCLR (JIT, self-contained single file)"
                : "CoreCLR (JIT, self-contained)";
            progress?.Log($"[Desktop] {desktopProfile.RuntimeIdentifier} · {deployment}");
            ResolvedBuildOptions options = context.Options;
            DesktopBuildOutput output = DesktopBuildOutput.Resolve(context);
            string outputDirectory = output.Folder;

            // 0. Compile user scripts (all user assemblies: default + asmdef-defined).
            progress?.Log("Compiling scripts...", 0.03f);
            var compileResult = ScriptCompiler.CompileForPlayer(project, progress);
            if (!compileResult.Success)
                return new BuildResult { Success = false, Errors = $"Script compilation failed:\n{compileResult.Errors}" };
            progress?.Log("Scripts compiled successfully.");

            // 1. Validate
            progress?.Log("Validating project...", 0.05f);
            var enabledScenes = options.Scenes.Where(s => s.Enabled && s.SceneGuid != Guid.Empty).ToList();
            if (enabledScenes.Count == 0)
            {
                return new BuildResult { Success = false, Errors = "No scenes in build. Add at least one scene." };
            }

            string targetPlatform = BuildPlatforms.FromBuildTarget(desktopProfile.Platform);

            // User game-side assemblies to ship (default + asmdef, in dependency order).
            var buildAssemblies = ScriptCompiler.GetBuildAssemblies(project, targetPlatform);

            // Compilation may have taken a while. Do not sweep new files into the app.
            foreach (string entry in Directory.EnumerateFileSystemEntries(outputDirectory))
                return new BuildResult { Errors = $"Unexpected file in build staging directory: {entry}" };

            string contentDir = Path.Combine(outputDirectory, "Content");
            string settingsDir = Path.Combine(contentDir, "Settings");

            // 1b. Always save current scene before building (build uses the cache which comes from the .scene file)
            if (EditorSceneManager.CurrentScenePath != null)
            {
                EditorSceneManager.Save();
                progress?.Log("Auto-saved current scene.");
            }
            else
            {
                Runtime.Debug.LogWarning("[Build] Current scene has no save path. Save it first for accurate build.");
            }

            // 1c. Reimport all build scenes to ensure caches are fresh
            var db = EditorAssetBackend.Instance;
            foreach (var sceneEntry in enabledScenes)
            {
                if (db != null && sceneEntry.SceneGuid != Guid.Empty)
                    db.Reimport(sceneEntry.SceneGuid);
            }

            progress?.Log("Start collecting assets...");

            // 2. Collect assets and ensure all caches exist
            // AssetBundle mode is collector-authoritative: pre-build cache/shader staging must use
            // the same explicit-root closure that the bundle writer uses. The legacy collector's
            // AllAssets option is intentionally ignored here so an unrelated project asset cannot
            // leak into the player inputs.
            var collection = CollectAssets(
                context,
                progress,
                assetBundleOnly: options.PackagingMode == AssetPackagingMode.AssetBundle);
            progress?.Log($"Collected {collection.AllAssets.Count} assets, {collection.ResourcesMap.Count} resources.");

            // Reimport any collected assets missing their cache file
            progress?.Log("Verifying asset caches...", 0.15f);
            int reimported = 0;
            foreach (var guid in collection.AllAssets)
            {
                cancellation.ThrowIfCancellationRequested();
                string cachePath = Path.Combine(project.CachePath, $"{guid}.asset");
                if (!File.Exists(cachePath))
                {
                    db?.Reimport(guid);
                    reimported++;
                }
            }
            if (reimported > 0)
                progress?.Log($"Reimported {reimported} assets with missing caches.");

            // 3. Clean and generate player source
            progress?.Log("Generating player...", 0.3f);
            string buildTempDir = project.BuildTempPath;
            if (Directory.Exists(buildTempDir))
                try { Directory.Delete(buildTempDir, true); } catch { }
            Directory.CreateDirectory(buildTempDir);

            // Choose the player backends before compiling anything. Cross-builds must use
            // the profile target and configured backends, even on a different host OS.
            bool wantsMetal = desktopProfile.Platform == BuildTarget.MacOS &&
                (desktopProfile.GraphicsBackends == DesktopGraphicsBackends.Auto ||
                 desktopProfile.GraphicsBackends.HasFlag(DesktopGraphicsBackends.Metal));
            bool hasMetalCompiler = wantsMetal && HasMetalShaderCompiler();
            if (wantsMetal && !hasMetalCompiler)
                progress?.Log(
                    "[Build] Xcode's metal compiler not found — packaging Vulkan-only shader variants. "
                    + "Install Xcode 16+ for Metal artifacts.", Runtime.LogSeverity.Warning);

            DesktopGraphicsBackends targetBackends = BuildFeatureDetector.ResolveDesktopBackends(desktopProfile, hasMetalCompiler);
            GraphicsBackend[] backendFallbackOrder = BuildFeatureDetector.ResolveDesktopBackendFallbackOrder(targetBackends, desktopProfile.Platform);
            GraphicsBackend primaryBackend = backendFallbackOrder[0];
            bool includeVideoCodecs = BuildFeatureDetector.ShouldIncludeVideoCodecs(
                desktopProfile.VideoCodecs,
                collection.AllAssets,
                project,
                buildAssemblies);
            bool stripDebugSymbols = options.Config == BuildConfiguration.Release && desktopProfile.StripDebugSymbolsInRelease;
            progress?.Log(
                $"[Build] Desktop features: backends={targetBackends} (primary={primaryBackend}), " +
                $"videoCodecs={includeVideoCodecs} ({desktopProfile.VideoCodecs}), stripSymbols={stripDebugSymbols}.",
                0.305f);

            bool packageWebGpu = targetBackends.HasFlag(DesktopGraphicsBackends.WebGPU);
            bool packageVulkan = targetBackends.HasFlag(DesktopGraphicsBackends.Vulkan);
            bool packageD3D12 = desktopProfile.Platform == BuildTarget.Windows && targetBackends.HasFlag(DesktopGraphicsBackends.Direct3D12);
            bool packageD3D11 = desktopProfile.Platform == BuildTarget.Windows && targetBackends.HasFlag(DesktopGraphicsBackends.Direct3D11);
            bool packageMetal = desktopProfile.Platform == BuildTarget.MacOS && hasMetalCompiler && targetBackends.HasFlag(DesktopGraphicsBackends.Metal);

            VulkanShaderVariantCollection? runtimeVariants = (packageWebGpu || packageVulkan || packageD3D12 || packageD3D11)
                ? VulkanShaderVariantCollector.CollectForBuild(collection.AllAssets,
                    usePrimitiveFallbacks: desktopProfile.Platform == BuildTarget.Windows)
                : null;
            VulkanShaderVariantCollection? metalRuntimeVariants = packageMetal
                ? MetalShaderVariantCollector.CollectForBuild(collection.AllAssets)
                : null;

            int backendMultiplier = (packageWebGpu ? 1 : 0) + (packageVulkan ? 1 : 0) + (packageD3D12 ? 1 : 0) + (packageD3D11 ? 1 : 0);
            var runtimeSelections = new List<ShaderArtifactBuildSelection>(
                (runtimeVariants?.Descriptors.Count ?? 0) * backendMultiplier + (metalRuntimeVariants?.Descriptors.Count ?? 0));
            if (runtimeVariants != null)
            {
                foreach (var variant in runtimeVariants.Descriptors)
                {
                    if (packageWebGpu)
                        runtimeSelections.Add(new(variant.ShaderAssetGuid, variant.PassName,
                            GraphicsBackend.WebGPU, variant.CanonicalKeywordSet));
                    if (packageVulkan)
                        runtimeSelections.Add(new(variant.ShaderAssetGuid, variant.PassName,
                            GraphicsBackend.Vulkan, variant.CanonicalKeywordSet));
                    if (packageD3D12)
                        runtimeSelections.Add(new(variant.ShaderAssetGuid, variant.PassName,
                            GraphicsBackend.Direct3D12, variant.CanonicalKeywordSet));
                    if (packageD3D11)
                        runtimeSelections.Add(new(variant.ShaderAssetGuid, variant.PassName,
                            GraphicsBackend.Direct3D11, variant.CanonicalKeywordSet));
                }
            }
            if (metalRuntimeVariants != null)
            {
                foreach (var variant in metalRuntimeVariants.Descriptors)
                    runtimeSelections.Add(new(variant.ShaderAssetGuid, variant.PassName,
                        GraphicsBackend.Metal, variant.CanonicalKeywordSet));
            }
            progress?.Log($"Compiling {runtimeSelections.Count} Desktop runtime shader selection(s)...", 0.31f);
            if (runtimeSelections.Count > 0 && !ShaderImporter.CompileArtifactSelections(project, runtimeSelections, cancellation: cancellation))
                throw new InvalidOperationException("Failed to compile Desktop runtime shader variants.");
            if (packageD3D12)
            {
                // These passes are created by the device without a Shader asset. Give each a
                // stable import index so all packaging modes use the regular artifact catalog.
                runtimeSelections.Add(ShaderImporter.CompileInternalShader(project, D3D12InternalShaders.CubemapMip()));
                runtimeSelections.Add(ShaderImporter.CompileInternalShader(project, D3D12InternalShaders.FramebufferBlit()));
            }
            string shaderPackageDir = Path.Combine(buildTempDir, "Shaders");
            // Import indexes can retain artifacts from other target environments (for example,
            // iOS Simulator Metal beside macOS Metal). Runtime lookup does not include that tier,
            // so package exactly the selections compiled for this desktop build.
            ShaderArtifactBuildPackage shaderPackage = ShaderArtifactBuildPackager.Prepare(
                project,
                collection.AllAssets,
                shaderPackageDir,
                selections: runtimeSelections);
            progress?.Log(
                $"Prepared {shaderPackage.ArtifactCount} shader artifacts for " +
                $"{shaderPackage.ShaderAssetCount} shader assets ({shaderPackage.ArtifactBytes} bytes).",
                0.32f);

            Guid defaultScene = enabledScenes[0].SceneGuid;
            var textureOverrides = BuildTexturePayloadDowngrader.CreateOverrides(
                project,
                collection.AllAssets,
                BuildTexturePayloadDowngrader.ResolveSettings(context.Profile, desktopProfile.Platform),
                context.CacheStore,
                context.CacheSpec);
            BuildBinaryAssetVariants.Merge(project, context.Profile, collection.AllAssets, textureOverrides, progress);
            bool compressMeshes = context.CompressMeshVertexData;

            // For embedded mode, copy assets to temp dir before csproj generation
            // so they can be included as EmbeddedResource
            List<string>? embeddedAssetPaths = null;
            if (options.PackagingMode == AssetPackagingMode.Embedded)
            {
                progress?.Log("Preparing embedded assets...", 0.35f);
                string embeddedDir = Path.Combine(buildTempDir, "Assets");
                Directory.CreateDirectory(embeddedDir);
                CopyLooseAssets(collection.AllAssets, embeddedDir, progress, textureOverrides, compressMeshes, separateWorldPages: false);
                GenerateManifest(Path.Combine(embeddedDir, "asset_manifest.bin"),
                    collection.AllAssets, collection.ResourcesMap, defaultScene, enabledScenes);

                string compressedShadersDir = Path.Combine(buildTempDir, "ShadersCompressed");
                long compressedShaderBytes = ShaderArtifactBuildPackager.WritePreparedAsCompressedPack(
                    shaderPackageDir,
                    compressedShadersDir);
                Directory.Delete(shaderPackageDir, recursive: true);
                Directory.Move(compressedShadersDir, shaderPackageDir);
                progress?.Log(
                    $"Compressed embedded shader pack: {shaderPackage.ArtifactBytes / 1024.0:F0} KB -> {compressedShaderBytes / 1024.0:F0} KB.",
                    0.36f);

                // Collect paths for csproj
                embeddedAssetPaths = new();
                foreach (var f in Directory.EnumerateFiles(embeddedDir, "*.*", SearchOption.AllDirectories))
                    embeddedAssetPaths.Add(f);
                foreach (var f in Directory.EnumerateFiles(shaderPackageDir, "*.*", SearchOption.AllDirectories))
                    embeddedAssetPaths.Add(f);
            }

            bool isSingleFile = desktopProfile.IsSingleFile;
            bool emitPlayerRoots = isNativeAot || desktopProfile.PublishTrimmed;

            string engineLocation = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)!;
            string? runtimePayloadDir = await DesktopRuntimePayloadBuilder.TryPrepareAsync(
                project.RootPath,
                desktopProfile.RuntimeIdentifier,
                targetBackends,
                includeVideoCodecs,
                engineLocation,
                progress,
                cancellation).ConfigureAwait(false);

            if (emitPlayerRoots)
            {
                var typeRoots = ManagedTrimRootPolicy.CollectDesktopTypeRoots(
                    collection,
                    engineLocation,
                    buildAssemblies,
                    runtimePayloadDir);
                File.WriteAllText(
                    Path.Combine(buildTempDir, ManagedTrimRootPolicy.DesktopRootsSourceFileName),
                    ManagedTrimRootPolicy.CreateDesktopRootsSource(typeRoots),
                    new UTF8Encoding(false));
                progress?.Log($"Generated {typeRoots.Types.Count} Desktop managed type root(s) for trimming/AOT.", 0.37f);
            }

            GeneratePlayerSource(project, settings, desktopProfile, defaultScene, buildTempDir,
                buildAssemblies.Select(b => b.Name).ToList(), options.PackagingMode, backendFallbackOrder);
            GeneratePlayerCsproj(project, settings, desktopProfile, buildTempDir, embeddedAssetPaths, context,
                targetBackends, includeVideoCodecs, stripDebugSymbols, buildAssemblies, emitPlayerRoots, runtimePayloadDir);
            progress?.Log("Generated player source and project.");

            // 4. Compile

            progress?.Log("Compiling player...", 0.7f);

            string csprojPath = Path.Combine(buildTempDir, $"{project.Name}.Player.csproj");

            var args = new StringBuilder();
            args.Append($"publish \"{csprojPath}\"");
            args.Append($" -c {options.Config.ToString()}");
            args.Append($" -r {desktopProfile.RuntimeIdentifier}");
            args.Append($" -o \"{outputDirectory}\"");
            // Keep the SDK's publish mode in sync with the generated entry point even
            // when the game's Directory.Build.targets supplies a different default.
            args.Append(isNativeAot ? " -p:PublishAot=true" : " -p:PublishAot=false");
            if (!isNativeAot)
                args.Append($" --self-contained {desktopProfile.SelfContained.ToString().ToLowerInvariant()}");

            var (exitCode, stdout, stderr) = await RunDotnetAsync(args.ToString(),
                progress,
                cancellation).ConfigureAwait(false);

            // RunDotnetAsync already streamed both channels into the build log.
            if (exitCode != 0)
            {
                if (progress?.CompilerOutput == null)
                    ScriptCompiler.LogBuildOutput(stdout, stderr);
                return new BuildResult
                {
                    Success = false,
                    OutputPath = outputDirectory,
                    Log = progress?.ToString(LogSeverity.Normal),
                    Errors = progress?.ToString(LogSeverity.Error),
                    Duration = sw.Elapsed,
                    AssetCount = 0
                };
            }

            if (isNativeAot)
                ValidateNativeAotOutput(outputDirectory, project.Name, desktopProfile.Platform);

            // 4b. Copy pre-compiled user game assemblies (default + asmdef) into the output root.
            // NativeAOT links user assemblies directly into the native executable at publish time.
            var userAssemblyFiles = new List<string>();
            if (!isNativeAot)
            {
                foreach (var asm in buildAssemblies)
                {
                    if (!File.Exists(asm.DllPath))
                    {
                        Runtime.Debug.LogWarning($"[Build] Expected user assembly missing: {asm.DllPath}");
                        continue;
                    }
                    string destDll = Path.Combine(outputDirectory, Path.GetFileName(asm.DllPath));
                    File.Copy(asm.DllPath, destDll, true);
                    userAssemblyFiles.Add(Path.GetFileName(asm.DllPath));

                    string pdb = Path.ChangeExtension(asm.DllPath, ".pdb");
                    if (!stripDebugSymbols && File.Exists(pdb))
                    {
                        File.Copy(pdb, Path.Combine(outputDirectory, Path.GetFileName(pdb)), true);
                        userAssemblyFiles.Add(Path.GetFileName(pdb));
                    }
                    progress?.Log($"Copied game assembly: {Path.GetFileName(asm.DllPath)}");
                }
            }

            // 4c. Copy managed plugins (to runtimes/, where the managed resolver probes) and native
            //     plugins (to runtimes/{rid}/native, where the native resolver probes), filtered to
            //     this platform and excluding editor-only plugins.
            CopyPlugins(project, outputDirectory, targetPlatform, desktopProfile.RuntimeIdentifier, progress);

            // 4d. Organize assemblies - move dependency DLLs to runtimes/ subfolder (framework-dependent / multi-file CoreCLR only)
            if (!isNativeAot && !isSingleFile)
                OrganizePublishOutput(outputDirectory, project.Name, userAssemblyFiles);

            // 4e. Prune unused optional managed assemblies and Release debug artifacts so MSBuild's
            //     transitive copy from the Editor directory cannot bloat the Player.
            int prunedManaged = PruneExcludedPlayerFiles(
                outputDirectory,
                targetBackends,
                includeVideoCodecs,
                stripDebugSymbols);
            if (prunedManaged > 0)
                progress?.Log($"Pruned {prunedManaged} unused managed/debug file(s) from the Player.");

            // 5. Package assets AFTER publish (publish may clean the output dir)
            // For embedded mode, assets were already baked into the assembly at compile time
            progress?.Log("Packaging assets...", 0.8f);
            int assetCount = collection.AllAssets.Count;
            if (options.PackagingMode != AssetPackagingMode.Embedded)
            {
                Directory.CreateDirectory(contentDir);
                HashSet<Guid>? packedAssetGuids = options.PackagingMode == AssetPackagingMode.AssetBundle
                    ? new HashSet<Guid>()
                    : null;
                switch (options.PackagingMode)
                {
                    case AssetPackagingMode.XEnginePak:
                        assetCount = PackAssets(collection.AllAssets, contentDir, options.MaxPakSizeMB, progress, textureOverrides, compressMeshes);
                        break;
                    case AssetPackagingMode.LooseFiles:
                        assetCount = CopyLooseAssets(collection.AllAssets, contentDir, progress, textureOverrides, compressMeshes);
                        break;
                    case AssetPackagingMode.AssetBundle:
                        // Build every collector package into Content/{packageName}/. Each package
                        // writes its own version/manifest/bundle closure; no loose-cache manifest or
                        // project-wide asset archive is emitted in AB-only mode.
                        assetCount = PackAssetBundles(
                            desktopProfile.Platform,
                            contentDir,
                            progress,
                            textureOverrides,
                            packedAssetGuids,
                            compressMeshes);
                if (packedAssetGuids != null && packedAssetGuids.Count != collection.AllAssets.Count)
                {
                    throw new InvalidOperationException(
                        $"AssetBundle collector closure changed between preflight and write " +
                        $"({collection.AllAssets.Count} preflight assets, {packedAssetGuids.Count} written).");
                }
                break;
            }

            // Video sources stay streaming payloads outside the cache assets: copy each
            // selected VideoClip's source media to Content/payload/{guid}{ext}, addressed
            // by GUID at runtime (VideoClip.TryGetPayloadPath) — never an absolute path.
            if (options.PackagingMode != AssetPackagingMode.Embedded)
            {
                CopyVideoPayloads(collection.AllAssets, contentDir, progress);
            }
            if (options.PackagingMode != AssetPackagingMode.AssetBundle)
                    GenerateManifest(Path.Combine(contentDir, "asset_manifest.bin"),
                        collection.AllAssets, collection.ResourcesMap, defaultScene, enabledScenes);
                long compressedShaderBytes = ShaderArtifactBuildPackager.WritePreparedAsCompressedPack(
                    shaderPackageDir,
                    Path.Combine(contentDir, "Shaders"));
                progress?.Log(
                    $"Packaged compressed shader pack ({shaderPackage.ArtifactCount} artifacts, " +
                    $"{shaderPackage.ArtifactBytes / 1024.0:F0} KB raw -> {compressedShaderBytes / 1024.0:F0} KB compressed).");
            }
            progress?.Log($"Packaged {assetCount} assets ({options.PackagingMode}).");

            // 6. Export settings
            ExportSettings(context, settingsDir, progress);
            progress?.Log("Exported project settings.");

            // 7. Copy native libraries from the engine runtime payload. The editor can run with its
            //    managed assemblies directly under the app root or under runtimes/, so resolve both
            //    layouts. The generated Player project references XEngine.Runtime and Silk assemblies
            //    as bare files; NuGet's runtime-native assets (including GLFW) therefore do not flow
            //    through dotnet publish and must be copied explicitly for this RID.
            progress?.Log("Copying native libraries...", 0.9f);
            string engineDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)!;
            int nativeLibrariesCopied = CopyEngineRuntimeNativeLibraries(
                engineDir,
                outputDirectory,
                desktopProfile.RuntimeIdentifier,
                includeVideoCodecs: includeVideoCodecs,
                includeWebGpu: targetBackends.HasFlag(DesktopGraphicsBackends.WebGPU),
                nativeAot: isNativeAot,
                singleFile: isSingleFile);
            progress?.Log($"Copied {nativeLibrariesCopied} engine native runtime file(s) for {desktopProfile.RuntimeIdentifier}.");
            int removedShaderCompilerFiles = RemoveRuntimeShaderCompilerFiles(outputDirectory);
            progress?.Log(
                $"Removed {removedShaderCompilerFiles} Runtime shader compiler file(s) from the Player.");

            output.NameLauncher(project.Name, desktopProfile.Platform);
            if (output.Bundle != null)
            {
                progress?.Log("Bundling macOS .app...", 0.92f);
                var general = EditorRegistries.GetSettings<GeneralSettings>();
                BundleMacApp(output, general);
            }

            // 7c. Measure package size breakdown and write package-size-report.json outside macOS .app bundle.
            DesktopPackageSizeSnapshot sizeSnapshot = DesktopPackageSizeReport.MeasureAndWrite(
                desktopProfile,
                outputDirectory,
                Path.Combine(outputDirectory, DesktopPackageSizeReport.FileName),
                output.RelativeExecutablePath);
            string sizeSummary = sizeSnapshot.FormatSummary();
            progress?.Log(sizeSummary, 0.96f);
            Runtime.Debug.Log(sizeSummary);

            // 8. Clean temp
            if (Directory.Exists(buildTempDir))
                try { Directory.Delete(buildTempDir, true); } catch { }

            sw.Stop();

            return new BuildResult
            {
                Success = true,
                OutputPath = outputDirectory,
                RelativeExecutablePath = output.RelativeExecutablePath,
                Log = progress?.ToString(),
                Duration = sw.Elapsed,
                AssetCount = assetCount
            };
        }
        catch (Exception ex)
        {
            return new BuildResult
            {
                Success = false,
                Errors = ex.ToString(),
                Duration = sw.Elapsed
            };
        }
    }

    internal static bool IsNativeAotHost(BuildTarget platform) => platform switch
    {
        BuildTarget.Windows => OperatingSystem.IsWindows(),
        BuildTarget.Linux => OperatingSystem.IsLinux(),
        BuildTarget.MacOS => OperatingSystem.IsMacOS(),
        _ => false,
    };

    internal static void ValidateNativeAotOutput(string directory, string name, BuildTarget platform)
    {
        string player = Path.Combine(directory, name);
        string executable = platform == BuildTarget.Windows ? player + ".exe" : player;
        if (!File.Exists(executable) || new FileInfo(executable).Length == 0)
            throw new InvalidDataException($"NativeAOT did not publish the expected executable: {executable}");
        // Check the player itself before any plugins are copied. Native DLLs are expected on Windows.
        if (File.Exists(player + ".runtimeconfig.json") || File.Exists(player + ".dll") ||
            File.Exists(Path.Combine(directory, platform == BuildTarget.Windows ? "coreclr.dll" :
                platform == BuildTarget.MacOS ? "libcoreclr.dylib" : "libcoreclr.so")))
            throw new InvalidDataException($"NativeAOT was requested but the publish directory contains a CoreCLR player: {directory}");
    }

    internal void GeneratePlayerSource(Project project, BuildSettings settings, DesktopBuildProfile desktopProfile,
        Guid defaultSceneGuid, string outputDir, List<string> gameAssemblyNames, AssetPackagingMode packagingMode,
        GraphicsBackend[] backendFallbackOrder)
    {
        GeneralSettings? general = null;
        try { general = EditorRegistries.GetSettings<GeneralSettings>(); } catch { }
        string productName = general?.ProductName ?? "XEngine";
        if (string.IsNullOrWhiteSpace(productName)) productName = "XEngine";
        WriteBranding(general, project, outputDir);

        // C# array literal of user game assemblies to load at startup (dependency order).
        string gameAssembliesLiteral = string.Join(", ", gameAssemblyNames.Select(n => $"\"{n}\""));
        string backendInitCode = backendFallbackOrder.Length <= 1
            ? $"XEngine.Runtime.RHI.GraphicsBackendSelection.Preferred = XEngine.Runtime.RHI.GraphicsBackend.{(backendFallbackOrder.Length == 1 ? backendFallbackOrder[0] : GraphicsBackend.Vulkan)};"
            : $"XEngine.Runtime.RHI.GraphicsBackendSelection.AutoCandidatesOverride = new[] {{ {string.Join(", ", backendFallbackOrder.Select(b => $"XEngine.Runtime.RHI.GraphicsBackend.{b}"))} }};";

        string assetBackendInitialization = packagingMode == AssetPackagingMode.AssetBundle
            ? $$"""
                     // AssetBundle players are backed by the package/manifest layer. Discover only
                     // directories carrying their canonical <package>.version marker; Content also
                     // contains Shaders/ and Settings/, neither of which is an AB package root.
                     var __contentRoot = Path.Combine(XEngine.Runtime.Application.DataPath, "Content");
                     var __bundlePackageRoots = new List<string>();
                     if (Directory.Exists(__contentRoot))
                     {
                         foreach (var __packageDir in Directory.EnumerateDirectories(
                             __contentRoot, "*", SearchOption.TopDirectoryOnly))
                         {
                             string __packageName = Path.GetFileName(__packageDir);
                             if (string.IsNullOrEmpty(__packageName)) continue;
                             if (!File.Exists(Path.Combine(__packageDir, __packageName + ".version"))) continue;
                             __bundlePackageRoots.Add(Path.GetRelativePath(
                                 XEngine.Runtime.Application.DataPath, __packageDir).Replace('\\', '/'));
                         }
                     }
                     __bundlePackageRoots.Sort(StringComparer.Ordinal);
                     var db = XEngine.Runtime.BundleAssetBackend.CreateFromProvider(
                         new XEngine.Runtime.AssetStreaming.DirectoryAssetStreamProvider(
                             XEngine.Runtime.Application.DataPath),
                         __bundlePackageRoots,
                         new Guid("{{defaultSceneGuid:D}}"),
                         XEngine.Runtime.AssetBundles.AssetBundlePlatform.{{desktopProfile.Platform}})
                         ?? throw new InvalidDataException(
                             "AssetBundle player has no package roots under Content/. Ensure the startup scene " +
                             "and runtime assets are assigned to an AssetBundle collector.");
            """
            : $$"""
                     var db = new XEngine.Runtime.PlayerAssetBackend(
                         XEngine.Runtime.AssetPackagingMode.{{packagingMode}}, "Content");
            """;

        // Program.cs
        File.WriteAllText(Path.Combine(outputDir, "Program.cs"), $$"""
            using System;
            using System.IO;
            using System.Linq;
            using System.Collections;
            using System.Collections.Generic;
            using System.Reflection;
            using System.Runtime.CompilerServices;
            using System.Runtime.InteropServices;
            using System.Runtime.Loader;

            // Resolve runtime imports before the window opens. Installing this in Game.Initialize
            // can split a WebGPU surface between an SDK DLL on PATH and the packaged DLL.
            #if !XENGINE_DESKTOP_NATIVEAOT
            NativeLibrary.SetDllImportResolver(typeof(XEngine.Runtime.Game).Assembly, ModuleInitializer.ResolveNativeLibrary);
            #endif

            // Configure the offline shader package before Game.Run creates PaperRenderer.
            // Packaged Players do not ship the runtime Slang compiler, so even the startup UI
            // shaders must resolve from the catalog on the first window-load callback.
            XEngine.Runtime.Application.IsPlaying = true;
            XEngine.Runtime.Application.IsEditor = false;
            XEngine.Runtime.Application.IsPlayerBuild = true;
            XEngine.Runtime.Application.DataPath = System.AppContext.BaseDirectory;
            #if XENGINE_DESKTOP_NATIVEAOT && XENGINE_DESKTOP_ROOTS
            XEngine.Generated.Desktop.XEnginePlayerRoots.Preserve();
            #endif
            var __args = Environment.GetCommandLineArgs();
            if (XEngine.Runtime.RHI.GraphicsBackendSelection.Parse(__args) == XEngine.Runtime.RHI.GraphicsBackend.Auto)
            {
                {{backendInitCode}}
            }
            XEngine.Runtime.RHI.Shaders.ShaderArtifactRuntimeLibrary.Configure(
                XEngine.Runtime.AssetPackagingMode.{{packagingMode}},
                "Content");

            var __game = new DesktopPlayer();
            if (__args.Contains("--headless") || __args.Contains("-headless"))
            {
                var __opts = new XEngine.Runtime.HeadlessRunOptions();
                string __captureDir = null;
                string __capturePipe = null;
                int __captureFrames = 0;
                int __captureWarmup = 0;
                int __captureFps = 30;
                int __captureWidth = {{desktopProfile.WindowWidth}};
                int __captureHeight = {{desktopProfile.WindowHeight}};
                for (int __i = 0; __i < __args.Length - 1; __i++)
                {
                    if ((__args[__i] == "--frames" || __args[__i] == "--max-frames") && long.TryParse(__args[__i + 1], out var __f)) __opts.MaxFrames = __f;
                    else if ((__args[__i] == "--seconds" || __args[__i] == "--max-seconds") && double.TryParse(__args[__i + 1], System.Globalization.CultureInfo.InvariantCulture, out var __s)) __opts.MaxSeconds = __s;
                    else if (__args[__i] == "--fps" && int.TryParse(__args[__i + 1], out var __fps)) __opts.TargetFps = __fps;
                    else if (__args[__i] == "--fixed-delta" && float.TryParse(__args[__i + 1], System.Globalization.CultureInfo.InvariantCulture, out var __dt)) __opts.FixedDeltaSeconds = __dt;
                    else if (__args[__i] == "--input-script") __opts.InputScriptPath = __args[__i + 1];
                    else if (__args[__i] == "--seed" && int.TryParse(__args[__i + 1], out var __seed)) __opts.Seed = __seed;
                    else if (__args[__i] == "--telemetry") __opts.TelemetryPath = __args[__i + 1];
                    else if (__args[__i] == "--stop-on-error") __opts.StopOnError = true;
                    else if (__args[__i] == "--capture-dir") __captureDir = __args[__i + 1];
                    else if (__args[__i] == "--capture-pipe-handle") __capturePipe = __args[__i + 1];
                    else if (__args[__i] == "--capture-warmup" && int.TryParse(__args[__i + 1], out var __pre)) __captureWarmup = __pre;
                    else if (__args[__i] == "--capture-frames" && int.TryParse(__args[__i + 1], out var __cf)) __captureFrames = __cf;
                    else if (__args[__i] == "--capture-fps" && int.TryParse(__args[__i + 1], out var __cfps)) __captureFps = __cfps;
                    else if (__args[__i] == "--capture-width" && int.TryParse(__args[__i + 1], out var __cw)) __captureWidth = __cw;
                    else if (__args[__i] == "--capture-height" && int.TryParse(__args[__i + 1], out var __ch)) __captureHeight = __ch;
                }
                if (!string.IsNullOrWhiteSpace(__captureDir))
                {
                    using var __rawOutput = __capturePipe == null ? null :
                        new System.IO.Pipes.AnonymousPipeClientStream(System.IO.Pipes.PipeDirection.Out, __capturePipe);
                    __game.RunCapture(new XEngine.Runtime.CaptureOptions
                    {
                        OutputDirectory = __captureDir,
                        RawFrameStream = __rawOutput,
                        Frames = __captureFrames > 0 ? __captureFrames : 90,
                        WarmupFrames = __captureWarmup,
                        Fps = __captureFps,
                        Width = __captureWidth,
                        Height = __captureHeight,
                        FixedDeltaSeconds = __captureFps > 0 ? 1f / __captureFps : 1f / 30f,
                        InputScriptPath = __opts.InputScriptPath,
                        Seed = __opts.Seed,
                        TelemetryPath = __opts.TelemetryPath,
                    });
                }
                else
                {
                    __game.RunHeadless(__opts);
                }
            }
            else
            {
                int __width = {{desktopProfile.WindowWidth}}, __height = {{desktopProfile.WindowHeight}};
                for (int __i = 0; __i < __args.Length - 1; __i++)
                {
                    if (__args[__i] == "--window-width" && int.TryParse(__args[__i + 1], out var w) && w > 0) __width = w;
                    if (__args[__i] == "--window-height" && int.TryParse(__args[__i + 1], out var h) && h > 0) __height = h;
                }
                __game.BorderlessWindow = __args.Contains("--borderless");
                __game.StartHidden = __args.Contains("--hidden-window");
                __game.Run("{{productName}}", __width, __height);
            }

            internal static class ModuleInitializer
            {
                [ModuleInitializer]
                public static void Initialize()
                {
                    #if !XENGINE_DESKTOP_NATIVEAOT
                    // 1. Managed assembly resolver
                    AssemblyLoadContext.Default.Resolving += (context, assemblyName) =>
                    {
                        string dllName = assemblyName.Name + ".dll";
                        string probePath = Path.Combine(AppContext.BaseDirectory, "runtimes", dllName);

                        // Log to file or debug output (Console may not be ready yet)
                        Log($"[Resolver] Probing: {probePath}");

                        if (File.Exists(probePath))
                        {
                            Log($"[Resolver] Found! Loading {probePath}");
                            return context.LoadFromAssemblyPath(probePath);
                        }
                            Log($"[Resolver] Not Found {probePath}!");
                        return null;
                    };
                    #endif

                    // 2. Native resolver (optional, but register early as well)
                    NativeLibrary.SetDllImportResolver(Assembly.GetExecutingAssembly(), ResolveNativeLibrary);
                    #if XENGINE_DESKTOP_NATIVEAOT
                    NativeLibrary.SetDllImportResolver(typeof(XEngine.Runtime.Game).Assembly, ResolveNativeLibrary);
                    #endif

                    #if !XENGINE_DESKTOP_NATIVEAOT
                    AssemblyLoadContext.Default.ResolvingUnmanagedDll += (assembly, libraryName) =>
                    {
                        Log($"[Native] Global resolver: {libraryName} requested by {assembly?.GetName()?.Name ?? "unknown"}");

                        string baseDir = AppContext.BaseDirectory;
                        string rid = RuntimeInformation.RuntimeIdentifier;

                        // Build RID fallback chain
                        List<string> rids = new();
                        if (!string.IsNullOrEmpty(rid))
                        {
                            rids.Add(rid);
                            int dash = rid.IndexOf('-');
                            while (dash > 0)
                            {
                                rid = rid.Substring(0, dash);
                                rids.Add(rid);
                                dash = rid.IndexOf('-');
                            }
                        }
                        rids.Add("any");
                        rids.Add("");

                        string[] exts = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
                            ? new[] { ".dll", "" }
                            : RuntimeInformation.IsOSPlatform(OSPlatform.OSX)
                                ? new[] { ".dylib", "" }
                                : new[] { ".so", ".so.1", "" };

                        string[] nameVariants = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
                            ? new[] { libraryName }
                            : new[] { libraryName, "lib" + libraryName };

                        foreach (var r in rids)
                        {
                            string nativeSubDir = string.IsNullOrEmpty(r)
                                ? Path.Combine("runtimes", "native")
                                : Path.Combine("runtimes", r, "native");

                            foreach (var name in nameVariants)
                            foreach (var ext in exts)
                            {
                                string fullPath = Path.Combine(baseDir, nativeSubDir, name + ext);
                                Log($"[Native] Probing: {fullPath}");

                                if (File.Exists(fullPath))
                                {
                                    if (NativeLibrary.TryLoad(fullPath, out IntPtr handle))
                                    {
                                        Log($"[Native] SUCCESS: {fullPath}");
                                        return handle;
                                    }
                                    else
                                    {
                                        Log($"[Native] TryLoad FAILED (missing dependency?): {fullPath}");
                                    }
                                }
                            }
                        }

                        // Fallback to root directory
                        foreach (var name in nameVariants)
                        foreach (var ext in exts)
                        {
                            string rootPath = Path.Combine(baseDir, name + ext);
                            Log($"[Native] Root probe: {rootPath}");
                            if (File.Exists(rootPath) && NativeLibrary.TryLoad(rootPath, out IntPtr handle))
                            {
                                Log($"[Native] SUCCESS from root: {rootPath}");
                                return handle;
                            }
                        }

                        Log($"[Native] NOT FOUND: {libraryName}");
                        return IntPtr.Zero;
                    };
                    #endif
                }

                public static IntPtr ResolveNativeLibrary(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
                {
                    Log($"[Native] Resolving: {libraryName} for {assembly.GetName().Name}");

                    string baseDir = AppContext.BaseDirectory;
                    string rid = RuntimeInformation.RuntimeIdentifier;

                    // Build RID fallback chain
                    List<string> rids = new();
                    if (!string.IsNullOrEmpty(rid))
                    {
                        rids.Add(rid);
                        int dash = rid.IndexOf('-');
                        while (dash > 0)
                        {
                            rid = rid.Substring(0, dash);
                            rids.Add(rid);
                            dash = rid.IndexOf('-');
                        }
                    }
                    rids.Add("any");
                    rids.Add("");

                    string[] exts = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
                        ? new[] { ".dll", "" }
                        : RuntimeInformation.IsOSPlatform(OSPlatform.OSX)
                            ? new[] { ".dylib", "" }
                            : new[] { ".so", ".so.1", "" };

                    string[] nameVariants = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
                        ? new[] { libraryName }
                        : new[] { libraryName, "lib" + libraryName };

                    foreach (var r in rids)
                    {
                        string nativeSubDir = string.IsNullOrEmpty(r)
                            ? Path.Combine("runtimes", "native")
                            : Path.Combine("runtimes", r, "native");

                        foreach (var name in nameVariants)
                        foreach (var ext in exts)
                        {
                            string fullPath = Path.Combine(baseDir, nativeSubDir, name + ext);
                            Log($"[Native] Probing: {fullPath}");

                            if (File.Exists(fullPath))
                            {
                                if (NativeLibrary.TryLoad(fullPath, out IntPtr handle))
                                {
                                    Log($"[Native] SUCCESS: {fullPath}");
                                    return handle;
                                }
                                else
                                {
                                    Log($"[Native] TryLoad FAILED (missing dependency?): {fullPath}");
                                }
                            }
                        }
                    }

                    // Last chance: root directory
                    foreach (var name in nameVariants)
                    foreach (var ext in exts)
                    {
                        string rootPath = Path.Combine(baseDir, name + ext);
                        if (File.Exists(rootPath) && NativeLibrary.TryLoad(rootPath, out IntPtr handle))
                        {
                            Log($"[Native] SUCCESS from root: {rootPath}");
                            return handle;
                        }
                    }

                    Log($"[Native] NOT FOUND: {libraryName}");
                    return IntPtr.Zero;
                }

                private static void Log(string message)
                {
                    // Diagnostics are opt-in and must not mutate a signed .app bundle.
                    string? logPath = Environment.GetEnvironmentVariable("XENGINE_NATIVE_RESOLVER_LOG");
                    if (string.IsNullOrWhiteSpace(logPath))
                        return;

                    try
                    {
                        string? directory = Path.GetDirectoryName(logPath);
                        if (!string.IsNullOrEmpty(directory))
                            Directory.CreateDirectory(directory);
                        File.AppendAllText(logPath, $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}");
                    }
                    catch
                    {
                        // Resolver diagnostics must never break native or managed assembly loading.
                    }
                }
            }

            class DesktopPlayer : XEngine.Runtime.Game
            {
                private XEngine.Runtime.PlayerAssetBackendBase? _assetDb;

                public override void Initialize()
                {
                    XEngine.Runtime.Application.IsPlaying = true;
                    XEngine.Runtime.Application.IsEditor = false;
                    XEngine.Runtime.Application.IsPlayerBuild = true;
                    XEngine.Runtime.Application.DataPath = System.AppContext.BaseDirectory;

                    #if !XENGINE_DESKTOP_NATIVEAOT
                    // Load user game script assemblies (default + asmdef-defined) in dependency order.
                    foreach (var __asmName in new string[] { {{gameAssembliesLiteral}} })
                    {
                        string __asmPath = Path.Combine(XEngine.Runtime.Application.DataPath, __asmName + ".dll");
                        if (File.Exists(__asmPath))
                            Assembly.LoadFrom(__asmPath);
                    }
                    #if XENGINE_DESKTOP_ROOTS
                    XEngine.Generated.Desktop.XEnginePlayerRoots.Preserve();
                    #endif
                    #endif

                    // Initialize built-in assets BEFORE loading any scenes/assets
                    XEngine.Runtime.BuiltInAssets.Initialize();

                     // Initialize the selected asset database. AB mode uses package manifests and
                     // never falls back to the loose/pak cache backend.
                     {{assetBackendInitialization}}
                     XEngine.Runtime.AssetDatabase.Current = db;
                    XEngine.Runtime.GameResources.Initialize(db.ResourcesMap);
                    _assetDb = db;

                    db.LoadInitialSceneWithSettingsAsync(Guid.Parse("{{defaultSceneGuid}}"),
                        Path.Combine(XEngine.Runtime.Application.DataPath, "Content", "Settings"));

                }

                public override void OnUpdate(XEngine.Runtime.Resources.Scene? scene)
                {
                    _assetDb?.TickIdleSweep();
                    base.OnUpdate(scene);
                }

                public override void OnRender(XEngine.Runtime.Resources.Scene? scene) => base.OnRender(scene);
                public override void OnGui(XEngine.Runtime.Resources.Scene? scene, XEngine.PaperUI.Paper paper) => base.OnGui(scene, paper);
            }
            """);
    }

    internal void GeneratePlayerCsproj(
        Project project,
        BuildSettings settings,
        DesktopBuildProfile desktopProfile,
        string outputDir,
        List<string>? embeddedAssetPaths = null,
        BuildInvocationContext? context = null,
        DesktopGraphicsBackends targetBackends = DesktopGraphicsBackends.Vulkan,
        bool includeVideoCodecs = false,
        bool stripDebugSymbols = true,
        IReadOnlyList<ScriptCompiler.BuildAssembly>? userAssemblies = null,
        bool includeGeneratedRoots = false,
        string? runtimePayloadDirectory = null)
    {
        // Relative references below are computed against outputDir; normalize the macOS /var
        // symlink prefix first so csc's lexical "../" resolution matches the real location.
        outputDir = ScriptCompiler.NormalizeMacSymlinkPrefix(outputDir);
        string engineDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)!;
        string runtimeDir = !string.IsNullOrWhiteSpace(runtimePayloadDirectory) && Directory.Exists(runtimePayloadDirectory)
            ? runtimePayloadDirectory
            : engineDir;
        string runtimeDll = Path.Combine(runtimeDir, "XEngine.Runtime.dll");
        string versionDefine = ScriptCompiler.GetVersionDefine();
        string platformDefines = context != null ? FinalizeDefineString(context, this) : FinalizeDefineString(settings, this);
        bool isNativeAot = desktopProfile.IsNativeAot;
        bool isSelfContained = isNativeAot || desktopProfile.SelfContained;
        bool isSingleFile = desktopProfile.IsSingleFile;

        var extraDefines = new StringBuilder();
        if (isNativeAot)
            extraDefines.Append(";XENGINE_DESKTOP_NATIVEAOT");
        if (includeGeneratedRoots)
            extraDefines.Append(";XENGINE_DESKTOP_ROOTS");

        var sb = new StringBuilder();
        sb.AppendLine("<Project Sdk=\"Microsoft.NET.Sdk\">");
        sb.AppendLine("  <PropertyGroup>");
        sb.AppendLine("    <OutputType>Exe</OutputType>");
        sb.AppendLine("    <TargetFramework>net11.0</TargetFramework>");
        sb.AppendLine("    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>");
        sb.AppendLine("    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>");
        sb.AppendLine("    <Nullable>enable</Nullable>");
        sb.AppendLine("    <XEngineEnableAnalyzers>false</XEngineEnableAnalyzers>");
        sb.AppendLine($"    <AssemblyName>{project.Name}</AssemblyName>");
        sb.AppendLine($"    <DefineConstants>XENGINE;{versionDefine};{platformDefines}{extraDefines}</DefineConstants>"); // NO XENGINE_EDITOR
        sb.AppendLine($"    <RuntimeIdentifier>{desktopProfile.RuntimeIdentifier}</RuntimeIdentifier>");
        sb.AppendLine("    <ApplicationIcon>xengine.ico</ApplicationIcon>");

        if (stripDebugSymbols)
        {
            sb.AppendLine("    <DebugType>none</DebugType>");
            sb.AppendLine("    <DebugSymbols>false</DebugSymbols>");
            sb.AppendLine("    <AllowedReferenceRelatedFileExtensions>none</AllowedReferenceRelatedFileExtensions>");
        }

        if (isNativeAot)
        {
            sb.AppendLine("    <PublishAot>true</PublishAot>");
            sb.AppendLine("    <SelfContained>true</SelfContained>");
            sb.AppendLine("    <TrimMode>full</TrimMode>");
            sb.AppendLine("    <OptimizationPreference>Size</OptimizationPreference>");
            sb.AppendLine("    <IlcOptimizationPreference>Size</IlcOptimizationPreference>");
            sb.AppendLine("    <IlcFoldIdenticalMethodBodies>true</IlcFoldIdenticalMethodBodies>");
            sb.AppendLine("    <ServerGarbageCollection>false</ServerGarbageCollection>");
            sb.AppendLine("    <EventSourceSupport>false</EventSourceSupport>");
            sb.AppendLine("    <HttpActivityPropagationSupport>false</HttpActivityPropagationSupport>");
            sb.AppendLine("    <MetadataUpdaterSupport>false</MetadataUpdaterSupport>");
            sb.AppendLine("    <UseSystemResourceKeys>true</UseSystemResourceKeys>");
            sb.AppendLine("    <EnableUnsafeBinaryFormatterSerialization>false</EnableUnsafeBinaryFormatterSerialization>");
            if (desktopProfile.InvariantGlobalization)
                sb.AppendLine("    <InvariantGlobalization>true</InvariantGlobalization>");
            if (stripDebugSymbols)
            {
                sb.AppendLine("    <StripSymbols>true</StripSymbols>");
                sb.AppendLine("    <DebuggerSupport>false</DebuggerSupport>");
                sb.AppendLine("    <StackTraceSupport>false</StackTraceSupport>");
            }
        }
        else if (isSelfContained)
        {
            sb.AppendLine("    <SelfContained>true</SelfContained>");
            if (isSingleFile)
            {
                sb.AppendLine("    <PublishSingleFile>true</PublishSingleFile>");
                sb.AppendLine("    <EnableCompressionInSingleFile>true</EnableCompressionInSingleFile>");
                sb.AppendLine("    <IncludeNativeLibrariesForSelfExtract>true</IncludeNativeLibrariesForSelfExtract>");
            }
            if (desktopProfile.InvariantGlobalization)
                sb.AppendLine("    <InvariantGlobalization>true</InvariantGlobalization>");
            if (stripDebugSymbols)
            {
                sb.AppendLine("    <EventSourceSupport>false</EventSourceSupport>");
                sb.AppendLine("    <HttpActivityPropagationSupport>false</HttpActivityPropagationSupport>");
                sb.AppendLine("    <MetadataUpdaterSupport>false</MetadataUpdaterSupport>");
                sb.AppendLine("    <UseSystemResourceKeys>true</UseSystemResourceKeys>");
                sb.AppendLine("    <DebuggerSupport>false</DebuggerSupport>");
            }
        }
        else
        {
            sb.AppendLine("    <IncludeNativeLibrariesForSelfExtract>true</IncludeNativeLibrariesForSelfExtract>");
        }
        sb.AppendLine("  </PropertyGroup>");

        if (isNativeAot)
        {
            // Serialized runtime, Echo, and built-in XEngine.* package types are preserved with
            // exact member masks via XEngine.Desktop.PlayerRoots.g.cs. Only non-engine user game
            // assemblies remain blanket-rooted so ILC can trim unused engine subsystems & packages.
            var aotRoots = new List<string>();
            if (userAssemblies != null)
            {
                for (int i = 0; i < userAssemblies.Count; i++)
                {
                    if (ManagedTrimRootPolicy.ShouldRootAssemblyForNativeAot(userAssemblies[i].Name))
                        aotRoots.Add(userAssemblies[i].Name);
                }
            }
            if (aotRoots.Count > 0)
            {
                sb.AppendLine("  <ItemGroup>");
                for (int i = 0; i < aotRoots.Count; i++)
                    sb.AppendLine($"    <TrimmerRootAssembly Include=\"{aotRoots[i]}\" />");
                sb.AppendLine("  </ItemGroup>");
            }
        }
        else if (desktopProfile.PublishTrimmed)
        {
            sb.AppendLine("  <PropertyGroup>");
            sb.AppendLine("    <PublishTrimmed>true</PublishTrimmed>");
            sb.AppendLine("    <TrimMode>partial</TrimMode>");
            sb.AppendLine("  </PropertyGroup>");
            sb.AppendLine("  <ItemGroup>");
            sb.AppendLine("    <TrimmerRootAssembly Include=\"XEngine.Runtime\" />");
            sb.AppendLine("    <TrimmerRootAssembly Include=\"Echo\" />");
            sb.AppendLine("  </ItemGroup>");
        }

        // Reference XEngine.Runtime Private=true forces fresh copy from HintPath
        sb.AppendLine("  <ItemGroup>");
        sb.AppendLine($"    <Reference Include=\"XEngine.Runtime\">");
        sb.AppendLine($"      <HintPath>{runtimeDll}</HintPath>");
        sb.AppendLine("      <Private>true</Private>");
        sb.AppendLine("      <SpecificVersion>false</SpecificVersion>");
        sb.AppendLine("    </Reference>");

        // Bare references do not carry XEngine.Runtime's NuGet dependencies. Include both
        // GLFW backends referenced by Window's explicit window and input registration.
        string[] silkDlls = Directory.GetFiles(runtimeDir, "Silk.NET.*.dll");
        if (silkDlls.Length == 0 && !string.Equals(runtimeDir, engineDir, StringComparison.OrdinalIgnoreCase))
            silkDlls = Directory.GetFiles(engineDir, "Silk.NET.*.dll");
        foreach (string silkDll in silkDlls)
        {
            string silkName = Path.GetFileNameWithoutExtension(silkDll);
            if (!ShouldReferenceSilkAssembly(silkName, targetBackends))
                continue;
            sb.AppendLine($"    <Reference Include=\"{silkName}\">");
            sb.AppendLine($"      <HintPath>{silkDll}</HintPath>");
            sb.AppendLine("      <Private>true</Private>");
            sb.AppendLine("      <SpecificVersion>false</SpecificVersion>");
            sb.AppendLine("    </Reference>");
        }

        if (isNativeAot && userAssemblies != null)
        {
            for (int i = 0; i < userAssemblies.Count; i++)
            {
                if (!File.Exists(userAssemblies[i].DllPath))
                    continue;
                sb.AppendLine($"    <Reference Include=\"{userAssemblies[i].Name}\">");
                sb.AppendLine($"      <HintPath>{userAssemblies[i].DllPath}</HintPath>");
                sb.AppendLine("      <Private>true</Private>");
                sb.AppendLine("      <SpecificVersion>false</SpecificVersion>");
                sb.AppendLine("    </Reference>");
            }
        }
        sb.AppendLine("  </ItemGroup>");

        ListDependencies(sb, runtimePayloadDirectory);

        // Strip unused optional/editor/compiler DLLs before SingleFile bundling or publish output
        // so they never get embedded into compressed self-contained executables.
        sb.AppendLine("  <Target Name=\"_XEnginePruneExcludedPublishFiles\" AfterTargets=\"ComputeFilesToPublish\">");
        sb.AppendLine("    <ItemGroup>");
        sb.AppendLine("      <ResolvedFileToPublish Remove=\"@(ResolvedFileToPublish)\" Condition=\"$([System.String]::Copy('%(Filename)').StartsWith('Magick.NET', System.StringComparison.OrdinalIgnoreCase))\" />");
        sb.AppendLine("      <ResolvedFileToPublish Remove=\"@(ResolvedFileToPublish)\" Condition=\"$([System.String]::Copy('%(Filename)').StartsWith('ImageMagick', System.StringComparison.OrdinalIgnoreCase))\" />");
        sb.AppendLine("      <ResolvedFileToPublish Remove=\"@(ResolvedFileToPublish)\" Condition=\"$([System.String]::Copy('%(Filename)').StartsWith('Silk.NET.OpenAL', System.StringComparison.OrdinalIgnoreCase))\" />");
        sb.AppendLine("      <ResolvedFileToPublish Remove=\"@(ResolvedFileToPublish)\" Condition=\"$([System.String]::Copy('%(Filename)').StartsWith('XEngine.Slang', System.StringComparison.OrdinalIgnoreCase))\" />");
        sb.AppendLine("      <ResolvedFileToPublish Remove=\"@(ResolvedFileToPublish)\" Condition=\"'%(Filename)' == 'Origami' Or '%(Filename)' == 'Photonic' Or '%(Filename)' == 'Rosetta'\" />");
        if (!includeVideoCodecs)
            sb.AppendLine("      <ResolvedFileToPublish Remove=\"@(ResolvedFileToPublish)\" Condition=\"'%(Filename)' == 'FFmpeg.AutoGen'\" />");
        bool includeD3D12 = targetBackends.HasFlag(DesktopGraphicsBackends.Direct3D12);
        bool includeD3D11 = targetBackends.HasFlag(DesktopGraphicsBackends.Direct3D11);
        if (!includeD3D12 && !includeD3D11)
        {
            sb.AppendLine("      <ResolvedFileToPublish Remove=\"@(ResolvedFileToPublish)\" Condition=\"$([System.String]::Copy('%(Filename)').StartsWith('Vortice.', System.StringComparison.OrdinalIgnoreCase))\" />");
            sb.AppendLine("      <ResolvedFileToPublish Remove=\"@(ResolvedFileToPublish)\" Condition=\"$([System.String]::Copy('%(Filename)').StartsWith('SharpGen.Runtime', System.StringComparison.OrdinalIgnoreCase))\" />");
        }
        else
        {
            if (!includeD3D12)
                sb.AppendLine("      <ResolvedFileToPublish Remove=\"@(ResolvedFileToPublish)\" Condition=\"$([System.String]::Copy('%(Filename)').StartsWith('Vortice.Direct3D12', System.StringComparison.OrdinalIgnoreCase))\" />");
            if (!includeD3D11)
                sb.AppendLine("      <ResolvedFileToPublish Remove=\"@(ResolvedFileToPublish)\" Condition=\"$([System.String]::Copy('%(Filename)').StartsWith('Vortice.Direct3D11', System.StringComparison.OrdinalIgnoreCase))\" />");
        }
        if (!targetBackends.HasFlag(DesktopGraphicsBackends.OpenGL))
            sb.AppendLine("      <ResolvedFileToPublish Remove=\"@(ResolvedFileToPublish)\" Condition=\"$([System.String]::Copy('%(Filename)').StartsWith('Silk.NET.OpenGL', System.StringComparison.OrdinalIgnoreCase))\" />");
        if (!targetBackends.HasFlag(DesktopGraphicsBackends.Vulkan))
            sb.AppendLine("      <ResolvedFileToPublish Remove=\"@(ResolvedFileToPublish)\" Condition=\"$([System.String]::Copy('%(Filename)').StartsWith('Silk.NET.Vulkan', System.StringComparison.OrdinalIgnoreCase))\" />");
        sb.AppendLine("    </ItemGroup>");
        sb.AppendLine("  </Target>");

        // User NuGet packages, project references, etc. are pulled from the project's
        // Directory.Build.props. This player csproj lives under Temp/ inside the project root, so
        // MSBuild auto-imports that file; packages in its default (non editor scoped) group are
        // restored and bundled by publish, matching the pre-compiled user assemblies.

        // Compress the raw RGBA window icon pack with Brotli (~350 KB -> ~35 KB) so self-contained
        // and NativeAOT executables do not embed raw pixels; Window.LoadEditorIcons decodes .rgba.br.
        string iconResourceFile = "xengine-icon.rgba";
        string rawIconPath = Path.Combine(outputDir, "xengine-icon.rgba");
        if (File.Exists(rawIconPath))
        {
            string compressedIconPath = Path.Combine(outputDir, "xengine-icon.rgba.br");
            byte[] rawIconBytes = File.ReadAllBytes(rawIconPath);
            using (var fs = new FileStream(compressedIconPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var brotli = new System.IO.Compression.BrotliStream(fs, System.IO.Compression.CompressionLevel.SmallestSize, leaveOpen: true))
                brotli.Write(rawIconBytes, 0, rawIconBytes.Length);
            iconResourceFile = "xengine-icon.rgba.br";
        }

        // Compile items: generated Program.cs (+ optional generated trimmer roots)
        sb.AppendLine("  <ItemGroup>");
        sb.AppendLine($"    <Compile Include=\"Program.cs\" />");
        if (includeGeneratedRoots)
            sb.AppendLine($"    <Compile Include=\"{ManagedTrimRootPolicy.DesktopRootsSourceFileName}\" />");
        sb.AppendLine($"    <EmbeddedResource Include=\"{iconResourceFile}\"><LogicalName>{iconResourceFile}</LogicalName></EmbeddedResource>");
        sb.AppendLine("  </ItemGroup>");

        // Embedded assets (for Embedded packaging mode)
        if (embeddedAssetPaths != null && embeddedAssetPaths.Count > 0)
        {
            sb.AppendLine("  <ItemGroup>");
            foreach (var assetPath in embeddedAssetPaths)
            {
                string rel = Path.GetRelativePath(outputDir, assetPath).Replace('\\', '/');
                // LogicalName determines the resource name used by Assembly.GetManifestResourceStream
                string logicalName = GetEmbeddedResourceLogicalName(outputDir, assetPath);

                sb.AppendLine($"    <EmbeddedResource Include=\"{rel}\">");
                sb.AppendLine($"      <LogicalName>{logicalName}</LogicalName>");
                sb.AppendLine("    </EmbeddedResource>");
            }
            sb.AppendLine("  </ItemGroup>");
        }

        sb.AppendLine("</Project>");

        File.WriteAllText(Path.Combine(outputDir, $"{project.Name}.Player.csproj"), sb.ToString());
    }

    /// <summary>
    /// The player icons come from the project's application icon (General settings) when one is
    /// configured, and otherwise from the engine defaults — the same choice as Android and HarmonyOS.
    /// </summary>
    private static void WriteBranding(GeneralSettings? general, Project project, string outputDirectory)
    {
        string? applicationIcon = general?.ResolveApplicationIconPath(project);
        if (applicationIcon == null)
        {
            DesktopBranding.WriteDefault(outputDirectory);
            return;
        }
        DesktopBranding.WriteFromPng(applicationIcon, outputDirectory);
        Runtime.Debug.Log($"[Build] Baked executable and window icons from '{general!.ApplicationIconPath}'.");
    }

    internal static string GetEmbeddedResourceLogicalName(string buildTempDirectory, string resourcePath)
    {
        string relativePath = Path.GetRelativePath(buildTempDirectory, resourcePath).Replace('\\', '/');
        if (string.Equals(relativePath, "Assets/asset_manifest.bin", StringComparison.OrdinalIgnoreCase))
            return "Assets._manifest.bin";
        if (relativePath.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) ||
            relativePath.StartsWith("Shaders/", StringComparison.OrdinalIgnoreCase))
        {
            return relativePath.Replace('/', '.');
        }
        throw new InvalidOperationException($"Embedded player resource is outside a supported package: {relativePath}");
    }

    public void ListDependencies(StringBuilder sb) => ListDependencies(sb, runtimePayloadDirectory: null);

    public void ListDependencies(StringBuilder sb, string? runtimePayloadDirectory)
    {
        bool usePayloadDir = !string.IsNullOrWhiteSpace(runtimePayloadDirectory) && Directory.Exists(runtimePayloadDirectory);
        string fallbackDir = Path.GetDirectoryName(typeof(XEngine.Runtime.EngineObject).Assembly.Location)!;
        sb.AppendLine("  <ItemGroup>");
        foreach (var asmName in GetVendoredDependencyNames())
        {
            string dllPath = Path.Combine(usePayloadDir ? runtimePayloadDirectory! : fallbackDir, asmName + ".dll");
            // Conditioned player runtimes intentionally omit editor-only vendored libraries such as Unwrapper.
            if (usePayloadDir && !File.Exists(dllPath))
                continue;
            // HintPath mirrors the XEngine.Runtime <Reference> above: an absolute path into the
            // runtime payload (or engine output) directory. Private=true forces a fresh copy.
            sb.AppendLine($"    <Reference Include=\"{asmName}\">");
            sb.AppendLine($"      <HintPath>{dllPath}</HintPath>");
            sb.AppendLine("      <Private>true</Private>");
            sb.AppendLine("      <SpecificVersion>false</SpecificVersion>");
            sb.AppendLine("    </Reference>");
        }
        sb.AppendLine("  </ItemGroup>");
    }

    /// <summary>
    /// Names of the vendored Anthology assemblies (Clay, Echo, Paper, Vector, ...) that the
    /// engine now consumes via ProjectReference to ThirdParty/. These compile alongside
    /// XEngine.Runtime and land as sibling DLLs in the engine output directory; the player
    /// build references each one explicitly so type resolution succeeds at runtime.
    /// </summary>
    private static IReadOnlyList<string> GetVendoredDependencyNames()
    {
        // Only runtime-consumed Anthology assemblies. Editor-only libraries (Origami, Photonic,
        // Rosetta) are deliberately excluded from shipped Desktop Players.
        return new[]
        {
            "Vector", "Scribe", "Quill", "Paper",
            "Echo",
            "Clay", "Unwrapper",
        };
    }

    internal static bool ShouldReferenceSilkAssembly(string assemblyName, DesktopGraphicsBackends backends)
    {
        if (assemblyName.StartsWith("Silk.NET.OpenAL", StringComparison.OrdinalIgnoreCase))
            return false;
        if (assemblyName.StartsWith("Silk.NET.OpenGL", StringComparison.OrdinalIgnoreCase))
            return backends.HasFlag(DesktopGraphicsBackends.OpenGL);
        if (assemblyName.StartsWith("Silk.NET.Vulkan", StringComparison.OrdinalIgnoreCase))
            return backends.HasFlag(DesktopGraphicsBackends.Vulkan);
        return assemblyName.Equals("Silk.NET.Core", StringComparison.OrdinalIgnoreCase) ||
            assemblyName.Equals("Silk.NET.Maths", StringComparison.OrdinalIgnoreCase) ||
            assemblyName.Equals("Silk.NET.GLFW", StringComparison.OrdinalIgnoreCase) ||
            assemblyName.Equals("Silk.NET.Windowing.Common", StringComparison.OrdinalIgnoreCase) ||
            assemblyName.Equals("Silk.NET.Windowing.Glfw", StringComparison.OrdinalIgnoreCase) ||
            assemblyName.Equals("Silk.NET.Input.Common", StringComparison.OrdinalIgnoreCase) ||
            assemblyName.Equals("Silk.NET.Input.Glfw", StringComparison.OrdinalIgnoreCase);
    }

    internal static int PruneExcludedPlayerFiles(
        string outputDirectory,
        DesktopGraphicsBackends backends,
        bool includeVideoCodecs,
        bool stripDebugSymbols)
    {
        if (!Directory.Exists(outputDirectory))
            return 0;

        int removed = 0;
        foreach (string path in Directory.GetFiles(outputDirectory, "*", SearchOption.AllDirectories))
        {
            string fileName = Path.GetFileName(path);
            string ext = Path.GetExtension(fileName);
            bool shouldRemove = false;

            if (stripDebugSymbols &&
                (ext.Equals(".pdb", StringComparison.OrdinalIgnoreCase) ||
                 ext.Equals(".xml", StringComparison.OrdinalIgnoreCase)))
            {
                string relative = Path.GetRelativePath(outputDirectory, path).Replace('\\', '/');
                if (!relative.StartsWith("Content/", StringComparison.OrdinalIgnoreCase))
                    shouldRemove = true;
            }
            else if (ext.Equals(".dll", StringComparison.OrdinalIgnoreCase))
            {
                string asmName = Path.GetFileNameWithoutExtension(fileName);
                if (asmName.StartsWith("Magick.NET", StringComparison.OrdinalIgnoreCase) ||
                    asmName.StartsWith("ImageMagick", StringComparison.OrdinalIgnoreCase) ||
                    asmName.StartsWith("Silk.NET.OpenAL", StringComparison.OrdinalIgnoreCase) ||
                    asmName.Equals("Origami", StringComparison.OrdinalIgnoreCase) ||
                    asmName.Equals("Photonic", StringComparison.OrdinalIgnoreCase) ||
                    asmName.Equals("Rosetta", StringComparison.OrdinalIgnoreCase))
                {
                    shouldRemove = true;
                }
                else if (!includeVideoCodecs && asmName.Equals("FFmpeg.AutoGen", StringComparison.OrdinalIgnoreCase))
                {
                    shouldRemove = true;
                }
                else if (!backends.HasFlag(DesktopGraphicsBackends.Direct3D12) &&
                    !backends.HasFlag(DesktopGraphicsBackends.Direct3D11) &&
                    (asmName.StartsWith("Vortice.", StringComparison.OrdinalIgnoreCase) ||
                     asmName.StartsWith("SharpGen.Runtime", StringComparison.OrdinalIgnoreCase)))
                {
                    shouldRemove = true;
                }
                else if (!backends.HasFlag(DesktopGraphicsBackends.Direct3D12) &&
                    asmName.StartsWith("Vortice.Direct3D12", StringComparison.OrdinalIgnoreCase))
                {
                    shouldRemove = true;
                }
                else if (!backends.HasFlag(DesktopGraphicsBackends.Direct3D11) &&
                    asmName.StartsWith("Vortice.Direct3D11", StringComparison.OrdinalIgnoreCase))
                {
                    shouldRemove = true;
                }
                else if (!backends.HasFlag(DesktopGraphicsBackends.OpenGL) &&
                    asmName.StartsWith("Silk.NET.OpenGL", StringComparison.OrdinalIgnoreCase))
                {
                    shouldRemove = true;
                }
                else if (!backends.HasFlag(DesktopGraphicsBackends.Vulkan) &&
                    asmName.StartsWith("Silk.NET.Vulkan", StringComparison.OrdinalIgnoreCase))
                {
                    shouldRemove = true;
                }
            }

            if (shouldRemove)
            {
                File.Delete(path);
                removed++;
            }
        }
        return removed;
    }

    private static bool? _metalCompilerAvailable;

    /// <summary>True when Xcode's Metal toolchain can compile and link a minimal library.</summary>
    internal static bool HasMetalShaderCompiler()
    {
        if (_metalCompilerAvailable.HasValue)
            return _metalCompilerAvailable.Value;
        bool available = MacMetalToolchain.TryPrepare(out string diagnostic);
        if (!available)
            Runtime.Debug.LogWarning(diagnostic);
        _metalCompilerAvailable = available;
        return available;
    }

    public override string GetExecutablePath(string outputPath, BuildSettings settings)
    {
        var profile = settings.GetProfile<DesktopBuildProfile>(GetType());
        var output = DesktopBuildOutput.ForProfile(outputPath, Project.Current!.Name, profile);
        return Path.Combine(outputPath, output.RelativeExecutablePath);
    }

    /// <summary>
    /// Builds publish individual artifacts into a new or existing directory.
    /// </summary>
    public static bool IsUsableOutputDirectory(string rawOutput, string resolvedOutput)
    {
        return !string.IsNullOrWhiteSpace(rawOutput) && !string.IsNullOrWhiteSpace(resolvedOutput) &&
            (!Path.Exists(resolvedOutput) || Directory.Exists(resolvedOutput));
    }

    /// <summary>
    /// Copies video source media for selected VideoClip assets into
    /// <c>Content/payload/{guid}{ext}</c>. Sources are addressed by GUID at runtime
    /// (never by absolute path); media bytes stay outside the cache assets and paks.
    /// </summary>
    private static int CopyVideoPayloads(HashSet<Guid> assets, string contentDir, BuildProgress? progress)
    {
        var db = EditorAssetBackend.Instance;
        if (db == null)
            return 0;

        string payloadDir = Path.Combine(contentDir, "payload");
        Directory.CreateDirectory(payloadDir);

        string[] videoExtensions = [".mp4", ".mov", ".m4v", ".webm", ".mkv"];
        string assetsRoot = Project.Current!.AssetsPath;
        int count = 0;
        foreach (Guid guid in assets)
        {
            AssetEntry? entry = db.GetEntry(guid);
            if (entry == null)
                continue;

            string extension = Path.GetExtension(entry.Path);
            bool isVideo = false;
            foreach (string candidate in videoExtensions)
            {
                if (string.Equals(extension, candidate, StringComparison.OrdinalIgnoreCase))
                {
                    isVideo = true;
                    break;
                }
            }

            if (!isVideo)
                continue;

            string sourcePath = Path.Combine(assetsRoot, entry.Path);
            if (!File.Exists(sourcePath))
            {
                progress?.Log($"[Video] Source payload missing for '{entry.Path}', skipping.");
                continue;
            }

            File.Copy(sourcePath, Path.Combine(payloadDir, guid.ToString("N") + extension), true);
            count++;
        }

        if (count > 0)
            progress?.Log($"Copied {count} video payload(s) to Content/payload.");
        return count;
    }

    /// <summary>Copy managed plugins to runtimes/ and compatible native plugins to runtimes/{rid}/native.</summary>
    private static void CopyPlugins(Project project, string outputDir, string platform, string targetRid, BuildProgress? progress)
    {
        string runtimesDir = Path.Combine(outputDir, "runtimes");
        int managed = 0, native = 0;
        var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var plugin in PluginScanner.ScanAll(project))
        {
            if (!plugin.AppliesToBuild(platform)) continue;

            string dest;
            (long Offset, long Length)? slice = null;
            if (plugin.IsManaged)
            {
                // The player's managed resolver probes runtimes/{assemblyName}.dll - the CLR identity
                // recorded in referencing assemblies, which is not necessarily the file name on disk.
                string asmName;
                try { asmName = AssemblyName.GetAssemblyName(plugin.AbsolutePath).Name ?? Path.GetFileNameWithoutExtension(plugin.FileName); }
                catch { asmName = Path.GetFileNameWithoutExtension(plugin.FileName); }

                Directory.CreateDirectory(runtimesDir);
                dest = Path.Combine(runtimesDir, asmName + ".dll");
                managed++;
            }
            else
            {
                string rid = plugin.RuntimeIdentifierFor(platform);
                // Plugin metadata defaults to x64 even for universal macOS binaries. The
                // player probes its own RID, so use the actual Mach-O slices when available.
                if (platform == BuildPlatforms.MacOS && SupportsMacTarget(plugin.AbsolutePath, targetRid, out slice) is bool supported)
                {
                    if (!supported)
                    {
                        progress?.Log($"Skipping native plugin '{plugin.FileName}' without a {targetRid} slice.");
                        continue;
                    }
                    rid = targetRid;
                }
                string nativeDir = Path.Combine(runtimesDir, rid, "native");
                Directory.CreateDirectory(nativeDir);
                dest = Path.Combine(nativeDir, plugin.FileName);
                native++;
            }

            if (!written.Add(dest))
                Runtime.Debug.LogWarning($"[Build] Plugin '{plugin.FileName}' overwrites '{Path.GetFileName(dest)}' (another plugin maps to the same destination).");
            if (slice is { } selected)
            {
                CopyMacSlice(plugin.AbsolutePath, dest, selected.Offset, selected.Length);
                progress?.Log($"Copied only the {targetRid} slice of '{plugin.FileName}' ({selected.Length} bytes).");
            }
            else
                File.Copy(plugin.AbsolutePath, dest, true);
        }

        if (managed + native > 0)
            progress?.Log($"Copied {managed} managed and {native} native plugin(s).");
    }

    // Read the header directly so cross-builds don't require Apple's lipo tool.
    // Return null for unrecognized formats to retain their existing metadata-based layout.
    private static bool? SupportsMacTarget(string path, string targetRid, out (long Offset, long Length)? slice)
    {
        slice = null;
        uint cpu = targetRid switch
        {
            "osx-arm64" => 0x0100000C,
            "osx-x64" => 0x01000007,
            _ => 0
        };
        if (cpu == 0) return null;

        using var file = File.OpenRead(path);
        Span<byte> header = stackalloc byte[8];
        if (file.Length < header.Length) return null;
        file.ReadExactly(header);
        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(header);
        // Plugins default to AnyPlatform. Managed DLLs have already been handled by CopyPlugins.
        if ((magic & 0xFFFF) == 0x5A4D || magic == 0x464C457F || magic == 0xFEEDFACE) // PE, ELF, 32-bit Mach-O
            return false;
        if (magic == 0xFEEDFACF) // MH_MAGIC_64
            return BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) == cpu;

        // Universal binaries store a big-endian fat_arch or fat_arch_64 table.
        int stride = BinaryPrimitives.ReadUInt32BigEndian(header) switch
        {
            0xCAFEBABE => 20,
            0xCAFEBABF => 32,
            _ => 0
        };
        uint count = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
        if (stride == 0 || count == 0 || count > (file.Length - header.Length) / stride) return null;

        Span<byte> entry = stackalloc byte[32];
        for (uint i = 0; i < count; i++)
        {
            file.ReadExactly(entry[..stride]);
            if (BinaryPrimitives.ReadUInt32BigEndian(entry) != cpu) continue;
            // Keep the universal file if dyld needs to select between CPU subtypes (e.g. arm64e).
            if (slice != null)
            {
                slice = null;
                return true;
            }
            long offset = stride == 20 ? BinaryPrimitives.ReadUInt32BigEndian(entry[8..]) : BinaryPrimitives.ReadInt64BigEndian(entry[8..]);
            long size = stride == 20 ? BinaryPrimitives.ReadUInt32BigEndian(entry[12..]) : BinaryPrimitives.ReadInt64BigEndian(entry[16..]);
            if (offset < header.Length + (long)count * stride || size < 32 || offset > file.Length - size)
                throw new InvalidDataException($"Invalid {targetRid} slice range in '{path}'.");
            slice = (offset, size);
        }
        if (slice == null) return false;
        file.Position = slice.Value.Offset;
        file.ReadExactly(header);
        if (BinaryPrimitives.ReadUInt32LittleEndian(header) != 0xFEEDFACF ||
            BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) != cpu)
            throw new InvalidDataException($"Invalid {targetRid} Mach-O header in '{path}'.");
        return true;
    }

    private static void CopyMacSlice(string source, string destination, long offset, long length)
    {
        using var input = File.OpenRead(source);
        input.Position = offset;
        using var output = File.Create(destination);
        byte[] buffer = new byte[64 * 1024];
        while (length > 0)
        {
            int bytes = (int)Math.Min(buffer.Length, length);
            input.ReadExactly(buffer, 0, bytes);
            output.Write(buffer, 0, bytes);
            length -= bytes;
        }
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(destination, File.GetUnixFileMode(source));
    }

    /// <summary>
    /// Copies shared runtime payload files and native libraries for one RID from the editor's
    /// runtime directory to a Player output. Handles both an editor rooted at <c>.../Contents/MacOS</c>
    /// and one whose executing assembly lives under <c>.../Contents/MacOS/runtimes</c>.
    /// </summary>
    internal static int CopyEngineRuntimeNativeLibraries(
        string engineAssemblyDirectory,
        string outputDirectory,
        string runtimeIdentifier,
        bool includeVideoCodecs = false,
        bool includeWebGpu = false,
        bool nativeAot = false,
        bool singleFile = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(engineAssemblyDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(runtimeIdentifier);

        string nestedRuntimesDirectory = Path.Combine(engineAssemblyDirectory, "runtimes");
        bool assemblyDirectoryIsRuntimes = string.Equals(
            Path.GetFileName(Path.TrimEndingDirectorySeparator(engineAssemblyDirectory)),
            "runtimes",
            StringComparison.OrdinalIgnoreCase);
        string engineRuntimesDirectory = Directory.Exists(nestedRuntimesDirectory)
            ? nestedRuntimesDirectory
            : assemblyDirectoryIsRuntimes && Directory.Exists(engineAssemblyDirectory)
                ? engineAssemblyDirectory
                : nestedRuntimesDirectory;

        string outputRuntimesDirectory = Path.Combine(outputDirectory, "runtimes");
        string engineRootDirectory = assemblyDirectoryIsRuntimes
            ? Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(engineAssemblyDirectory))!
            : engineAssemblyDirectory;
        int copied = CopyPublishedRuntimeNativeLibraries(engineRootDirectory, outputDirectory, runtimeIdentifier);
        if (!Directory.Exists(engineRuntimesDirectory))
            return copied;

        // Keep shared notices/readmes alongside the runtime payload. Managed assemblies are
        // already copied by publish/OrganizePublishOutput and should not be duplicated here.
        foreach (string file in Directory.EnumerateFiles(engineRuntimesDirectory, "*", SearchOption.TopDirectoryOnly))
        {
            string fileName = Path.GetFileName(file);
            if (string.Equals(Path.GetExtension(file), ".dll", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Path.GetExtension(file), ".pdb", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Path.GetExtension(file), ".xml", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!includeVideoCodecs && BuildFeatureDetector.IsVideoNativeLibrary(fileName))
                continue;

            string destination = Path.Combine(outputRuntimesDirectory, fileName);
            if (File.Exists(destination))
                continue;
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
            copied++;
        }

        string sourceNativeDirectory = Path.Combine(engineRuntimesDirectory, runtimeIdentifier, "native");
        if (!Directory.Exists(sourceNativeDirectory))
            return copied;

        // NativeAOT and Windows single-file Silk loaders probe beside the executable.
        // Leave multi-file builds and the engine's other native resolvers on their RID paths.
        bool adjacent = nativeAot || (singleFile && runtimeIdentifier.StartsWith("win-", StringComparison.Ordinal));
        string? adjacentGlfw = adjacent ? GlfwLibraryName(runtimeIdentifier) : null;
        foreach (string file in Directory.EnumerateFiles(sourceNativeDirectory, "*", SearchOption.AllDirectories))
        {
            string fileName = Path.GetFileName(file);
            if (BuildFeatureDetector.IsObsoleteOrEditorOnlyNativeLibrary(fileName))
                continue;
            if (!includeVideoCodecs && BuildFeatureDetector.IsVideoNativeLibrary(fileName))
                continue;
            if (!includeWebGpu && BuildFeatureDetector.IsWebGpuNativeLibrary(fileName))
                continue;

            string relative = Path.GetRelativePath(sourceNativeDirectory, file);
            string destination = relative == adjacentGlfw
                ? Path.Combine(outputDirectory, relative)
                : Path.Combine(outputRuntimesDirectory, runtimeIdentifier, "native", relative);
            if (File.Exists(destination))
                continue;
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
            copied++;
        }

        return copied;
    }

    private static string? GlfwLibraryName(string runtimeIdentifier) => runtimeIdentifier switch
    {
        "osx-arm64" or "osx-x64" => "libglfw.3.dylib",
        "linux-x64" or "linux-arm64" or "linux-arm" => "libglfw.so.3",
        "win-x64" or "win-arm64" or "win-x86" => "glfw3.dll",
        _ => null,
    };

    // RID-specific publish flattens GLFW into the editor root. Bare
    // assembly references in the generated Player do not propagate those native assets.
    // The deps runtime target proves which RID the flattened payload belongs to; cross-builds
    // must continue using runtimes/<target-rid>/native rather than borrowing the host libraries.
    private static int CopyPublishedRuntimeNativeLibraries(string engineRoot, string outputDirectory, string runtimeIdentifier)
    {
        string dependencies = Path.Combine(engineRoot, "XEngine.Editor.deps.json");
        if (!File.Exists(dependencies)) return 0;
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(dependencies));
        if (!document.RootElement.TryGetProperty("runtimeTarget", out var target)
            || !target.TryGetProperty("name", out var name)
            || !string.Equals(name.GetString()?.Split('/')[^1], runtimeIdentifier, StringComparison.Ordinal))
            return 0;

        string? library = GlfwLibraryName(runtimeIdentifier);
        if (library == null) return 0;
        string source = Path.Combine(engineRoot, library);
        string ridSource = Path.Combine(engineRoot, "runtimes", runtimeIdentifier, "native", library);
        string destination = Path.Combine(outputDirectory, library);
        string nestedDestination = Path.Combine(outputDirectory, "runtimes", runtimeIdentifier, "native", library);
        if (!File.Exists(source) || File.Exists(ridSource) || File.Exists(destination) || File.Exists(nestedDestination)) return 0;
        Directory.CreateDirectory(outputDirectory);
        File.Copy(source, destination);
        return 1;
    }

    /// <summary>
    /// Moves managed dependencies into runtimes/, keeping startup and game assemblies in the root.
    /// </summary>
    internal static void OrganizePublishOutput(string outputDir, string projectName, IEnumerable<string> userAssemblies)
    {
        string libsDir = Path.Combine(outputDir, "runtimes");
        Directory.CreateDirectory(libsDir);

        // Files that must remain in the root for the app to start
        var keepInRoot = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            $"{projectName}.dll",
            $"{projectName}.exe",
            $"{projectName}.pdb",
            "System.Private.CoreLib.dll",
            "System.Runtime.dll",
            "System.Runtime.InteropServices.dll",
            "System.Runtime.Loader.dll",
            "System.Runtime.dll",
            "XEngine.Runtime.dll",
            "XEngine.Runtime.pdb",
        };
        foreach (var name in userAssemblies)
            keepInRoot.Add(name);

        // A generated module initializer can run before the player's runtimes/ resolver.
        // Keep the entry assembly's direct references available to the default loader.
        string playerAssembly = Path.Combine(outputDir, projectName + ".dll");
        foreach (string name in PlayerAssemblyDependencyAudit.ReadAssemblyReferences(playerAssembly))
            keepInRoot.Add(name + ".dll");

        // Vendored Anthology libraries (Clay, Echo, ...) are referenced as bare <Reference>
        // items in the player csproj, so deps.json records them as "type: reference" with no
        // path. The .NET runtime resolves reference-type dependencies only from the app root,
        // so they must NOT be moved into runtimes/. (Package-style deps resolve from runtimes/.)
        foreach (var name in GetVendoredDependencyNames())
        {
            keepInRoot.Add(name + ".dll");
            keepInRoot.Add(name + ".pdb");
        }

        foreach (var file in Directory.GetFiles(outputDir, "*.dll"))
        {
            string fileName = Path.GetFileName(file);
            if (keepInRoot.Contains(fileName)) continue;

            // Skip native (unmanaged) DLLs - only move managed assemblies
            try { AssemblyName.GetAssemblyName(file); }
            catch (BadImageFormatException) { continue; }

            string dest = Path.Combine(libsDir, fileName);
            //Runtime.Debug.Log($"WillMove to: {dest}");
            File.Move(file, dest, true);

            // Also move corresponding PDB if present
            string pdbPath = Path.ChangeExtension(file, ".pdb");
            if (File.Exists(pdbPath))
            {
                string pdbDest = Path.Combine(libsDir, Path.GetFileName(pdbPath));
                File.Move(pdbPath, pdbDest, true);
            }
        }
    }

    internal static int RemoveRuntimeShaderCompilerFiles(string outputDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        if (!Directory.Exists(outputDirectory))
            return 0;

        int removed = 0;
        foreach (string path in Directory.GetFiles(outputDirectory, "*", SearchOption.AllDirectories))
        {
            if (!IsRuntimeShaderCompilerFile(Path.GetFileName(path)))
                continue;
            File.Delete(path);
            removed++;
        }
        return removed;
    }

    internal static bool IsRuntimeShaderCompilerFile(string fileName) =>
        fileName.StartsWith("XEngine.Slang.", StringComparison.OrdinalIgnoreCase) ||
        fileName.StartsWith("slang-", StringComparison.OrdinalIgnoreCase) ||
        fileName.StartsWith("libslang", StringComparison.OrdinalIgnoreCase) ||
        fileName.Equals("slang.dll", StringComparison.OrdinalIgnoreCase) ||
        fileName.StartsWith("dxcompiler.", StringComparison.OrdinalIgnoreCase) ||
        fileName.StartsWith("dxil.", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Wraps a finished publish output into the configured .app bundle: everything moves under
    /// Contents/MacOS unchanged (so relative lookups like "Content/Settings" keep working), plus a
    /// minimal Contents/Info.plist. On macOS the finished bundle is signed ad hoc.
    /// </summary>
    private static void BundleMacApp(DesktopBuildOutput output, GeneralSettings general)
    {
        // Snapshot BEFORE creating the bundle folder so it never sweeps up itself.
        var existingEntries = Directory.GetFileSystemEntries(output.Folder);

        string appDir = output.PlayerPath;
        string macOsDir = Path.Combine(appDir, "Contents", "MacOS");
        Directory.CreateDirectory(macOsDir);

        foreach (var entry in existingEntries)
        {
            string dest = Path.Combine(macOsDir, Path.GetFileName(entry));
            if (Directory.Exists(entry))
                Directory.Move(entry, dest);
            else
                File.Move(entry, dest);
        }

        // Windows can't hold POSIX exec bits - a .app built there will need `chmod +x` once it
        // actually reaches a Mac.
        string exePath = Path.Combine(macOsDir, output.Executable);
        if (!OperatingSystem.IsWindows() && File.Exists(exePath))
        {
            try
            {
                UnixFileMode mode = File.GetUnixFileMode(exePath);
                File.SetUnixFileMode(exePath, mode | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
            }
            catch { /* best-effort */ }
        }

        string plist = CreateMacInfoPlist(output.Executable, general.ProductName, general.CompanyName, general.Version);
        File.WriteAllText(Path.Combine(appDir, "Contents", "Info.plist"), plist);

        // Sign only after the bundle metadata and payload are final. Writing Info.plist after
        // codesign invalidates the resource seal and leaves an app that cannot pass verification.
        // Ad-hoc signing supports local Apple Silicon launches without a Developer ID; notarization
        // remains a separate distribution step.
        if (OperatingSystem.IsMacOS())
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "/usr/bin/codesign",
                ArgumentList = { "--force", "--deep", "--sign", "-", appDir },
                UseShellExecute = false,
            };
            using var process = System.Diagnostics.Process.Start(psi)
                ?? throw new InvalidOperationException("Failed to start codesign for the macOS Player bundle.");
            if (!process.WaitForExit(60_000))
            {
                process.Kill(entireProcessTree: true);
                throw new TimeoutException("codesign timed out while signing the macOS Player bundle.");
            }
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"codesign failed for the macOS Player bundle (exit code {process.ExitCode}).");
        }
    }

    internal static string CreateMacInfoPlist(string executableName, string productName, string companyName, string version)
    {
        string bundleId = $"com.{SanitizeBundleIdSegment(companyName)}.{SanitizeBundleIdSegment(productName)}";
        string displayName = System.Security.SecurityElement.Escape(productName)!;
        string executable = System.Security.SecurityElement.Escape(executableName)!;
        string buildVersion = System.Security.SecurityElement.Escape(version)!;
        return $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
                <key>CFBundleName</key><string>{displayName}</string>
                <key>CFBundleDisplayName</key><string>{displayName}</string>
                <key>CFBundleExecutable</key><string>{executable}</string>
                <key>CFBundleIdentifier</key><string>{bundleId}</string>
                <key>CFBundlePackageType</key><string>APPL</string>
                <key>CFBundleInfoDictionaryVersion</key><string>6.0</string>
                <key>CFBundleVersion</key><string>{buildVersion}</string>
                <key>CFBundleShortVersionString</key><string>{buildVersion}</string>
                <key>NSHighResolutionCapable</key><true/>
            </dict>
            </plist>
            """;
    }

    // Apple bundle IDs allow ASCII alphanumerics, dots and hyphens. Unicode display names
    // retain a stable digest in the ID so different names do not collapse to the same fallback.
    private static string SanitizeBundleIdSegment(string s)
    {
        var characters = new StringBuilder(s.Length);
        bool nonAscii = false;
        foreach (char c in s)
        {
            if (char.IsAsciiLetterOrDigit(c) || c is '-' or '.') characters.Append(c);
            if (c > 127) nonAscii = true;
        }
        string cleaned = characters.Length > 0 ? characters.ToString() : "xenginegame";
        if (!nonAscii) return cleaned;
        byte[] digest = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(s));
        return cleaned + "-" + Convert.ToHexString(digest.AsSpan(0, 6)).ToLowerInvariant();
    }
}
