using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using XEngine.Ai.Gateway;
using XEngine.Ai.Protocol;
using XEngine.Data.Provenance;
using XEngine.Echo;
using ChangeProvenance = XEngine.Data.Provenance.ChangeProvenance;

namespace XEngine.Ai.Host;

/// <summary>
/// High-level game brief and acceptance artifacts. The service deliberately keeps the brief
/// filesystem based so the same manifest can be consumed by CLI, MCP and declarative workflows.
/// </summary>
internal sealed class GamePipelineService
{
    private const int CurrentSchemaVersion = 1;
    private readonly ProjectDescriptor _project;
    private readonly GenService _generation;
    private readonly ScriptWriter _scripts;
    private readonly ChangeJournal _journal;

    private sealed record StandaloneDependencies(GenService Generation, ScriptWriter Scripts, ChangeJournal Journal);

    public GamePipelineService(ProjectDescriptor project)
        : this(project, CreateStandaloneDependencies(project))
    {
    }

    private GamePipelineService(ProjectDescriptor project, StandaloneDependencies dependencies)
        : this(project, dependencies.Generation, dependencies.Scripts, dependencies.Journal)
    {
    }
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public GamePipelineService(ProjectDescriptor project, GenService generation, ScriptWriter scripts, ChangeJournal journal)
    {
        _project = project;
        _generation = generation;
        _scripts = scripts;
        _journal = journal;
    }

    private static StandaloneDependencies CreateStandaloneDependencies(ProjectDescriptor project)
    {
        var journal = new ChangeJournal(Path.Combine(project.ProjectRoot, ".xengine", "journal"), project.ProjectId);
        var assetWriter = new AssetWriter(journal);
        var registry = GenProviderRegistry.CreateDefault(project.ProjectRoot);
        var store = new GenTaskStore(project.ProjectRoot);
        return new StandaloneDependencies(new GenService(project, registry, store, assetWriter), new ScriptWriter(journal), journal);
    }

    public GameManifestResult Init(
        string brief,
        string? dimension,
        string? name,
        string? entryScene,
        string? controlsJson,
        string? assetsJson,
        string? idempotencyKey,
        string? inputScriptPath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(brief);
        string normalizedDimension = NormalizeDimension(dimension);
        string normalizedName = string.IsNullOrWhiteSpace(name)
            ? Path.GetFileName(_project.ProjectRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            : name.Trim();
        string normalizedScene = string.IsNullOrWhiteSpace(entryScene) ? "Scenes/SampleScene.scene" : entryScene.Trim();

        IReadOnlyList<GameControlBinding> controls = ParseControls(controlsJson, normalizedDimension);
        IReadOnlyList<GameAssetRequest> assets = ParseAssets(assetsJson);
        string manifestPath = Path.Combine(_project.ProjectRoot, ".xengine", "game.json");
        if (File.Exists(manifestPath))
        {
            GameBriefManifest existing = Load(manifestPath);
            assets = PreserveGeneratedAssetPaths(assets, existing.Assets);
            inputScriptPath ??= existing.Capture.InputScriptPath;
        }
        var document = new GameManifestDocument(
            CurrentSchemaVersion,
            normalizedName,
            normalizedDimension,
            brief.Trim(),
            normalizedScene,
            controls,
            assets,
            new GameBuildSettings(),
            new GameCaptureSettings(InputScriptPath: inputScriptPath),
            DefaultsFor(normalizedDimension));

        string hash = ComputeHash(document);
        string root = Path.Combine(_project.ProjectRoot, ".xengine");
        string path = Path.Combine(root, "game.json");
        Directory.CreateDirectory(root);

        if (File.Exists(path))
        {
            GameBriefManifest existing = Load(path);
            if (string.Equals(existing.ManifestHash, hash, StringComparison.Ordinal))
                return new GameManifestResult(true, path, existing, false, null);
        }

        GameBriefManifest manifest = Materialize(document, hash);
        File.WriteAllText(path, JsonSerializer.Serialize(manifest, JsonOptions), Encoding.UTF8);
        return new GameManifestResult(true, path, manifest, true, null);
    }

    public GameBriefManifest Inspect()
    {
        string path = ManifestPath();
        if (!File.Exists(path))
            throw new FileNotFoundException("Game brief manifest not found. Run game-init first.", path);
        return Load(path);
    }

    public GameAssemblyResult Assemble()
    {
        GameBriefManifest manifest = Inspect();
        int journalStart = JournalReader.Query(_project.ProjectRoot, new JournalReadQuery(Limit: 1)).TotalAvailable;
        var planned = new List<string>(manifest.Assets.Count);
        var missing = new List<string>();
        var warnings = new List<string>();
        var materializedAssets = manifest.Assets.ToArray();

        string generatedFolder = "Assets/Generated/Game/" + Slugify(manifest.Name);
        Directory.CreateDirectory(Path.Combine(_project.ProjectRoot, generatedFolder.Replace('/', Path.DirectorySeparatorChar)));
        for (int assetIndex = 0; assetIndex < manifest.Assets.Count; assetIndex++)
        {
            GameAssetRequest asset = manifest.Assets[assetIndex];
            if (string.IsNullOrWhiteSpace(asset.AssetPath))
            {
                try
                {
                    string idempotency = $"game-assemble:{manifest.ManifestHash}:{asset.Id}";
                    GenSubmitToolResult submitted = _generation.SubmitAsync(
                        asset.Provider, asset.Kind, asset.Prompt, asset.Model, asset.Seed, null, null,
                        dryRun: false, CancellationToken.None).GetAwaiter().GetResult();
                    GenFetchToolResult fetched = _generation.FetchAsync(
                        submitted.TaskId, generatedFolder, asset.Id, overwrite: true,
                        $"assemble game asset {asset.Id}", idempotency, CancellationToken.None)
                        .GetAwaiter().GetResult();
                    string? importedPath = fetched.Assets.FirstOrDefault()?.AssetPath;
                    if (string.IsNullOrWhiteSpace(importedPath))
                        throw new InvalidOperationException($"Provider '{asset.Provider}' returned no imported asset for '{asset.Id}'.");
                    materializedAssets[assetIndex] = asset with
                    {
                        AssetPath = importedPath,
                        Source = asset.Source ?? asset.Provider,
                        Cost = asset.Cost ?? submitted.EstimatedCredits,
                    };
                    planned.Add(importedPath);
                }
                catch (Exception ex)
                {
                    if (asset.Required) missing.Add(asset.Id);
                    warnings.Add($"Asset '{asset.Id}' generation failed: {ex.Message}");
                }
                continue;
            }

            string absolute = Path.IsPathRooted(asset.AssetPath)
                ? asset.AssetPath
                : Path.Combine(_project.ProjectRoot, asset.AssetPath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(absolute)) planned.Add(asset.AssetPath);
            else if (asset.Required) missing.Add(asset.AssetPath);
            else planned.Add(asset.AssetPath);
        }

        if (manifest.Assets.Any(static a => a.Provider is not ("mock" or "comfyui")))
            warnings.Add("Manifest contains provider-backed assets. Provider availability is checked during generation.");
        string? inputScript = EnsureInputScript(manifest, warnings);
        EnsureSampleScaffold(manifest, materializedAssets, warnings);
        EnsureBuildEntryScene(manifest, warnings);
        int journalEnd = JournalReader.Query(_project.ProjectRoot, new JournalReadQuery(Limit: 1)).TotalAvailable;
        if (!string.Equals(inputScript, manifest.Capture.InputScriptPath, StringComparison.Ordinal)
            || !materializedAssets.Select(static a => a.AssetPath).SequenceEqual(manifest.Assets.Select(static a => a.AssetPath), StringComparer.Ordinal))
        {
            manifest = manifest with
            {
                Assets = materializedAssets,
                Capture = manifest.Capture with { InputScriptPath = inputScript },
                JournalStart = journalStart,
                JournalEnd = journalEnd,
            };
            PersistManifest(manifest);
        }
        else if (manifest.JournalStart != journalStart || manifest.JournalEnd != journalEnd)
        {
            manifest = manifest with { JournalStart = journalStart, JournalEnd = journalEnd };
            PersistManifest(manifest);
        }

        // Optional provider-backed voice/music failures are reported as warnings but do not block
        // the offline/mock-first acceptance path; required assets remain hard failures above.
        bool succeeded = missing.Count == 0;
        return new GameAssemblyResult(succeeded, manifest, planned, missing, warnings,
            succeeded ? null : "Required manifest assets are missing.");
    }

    public async Task<GameAcceptanceReport> VerifyAsync(
        string? runId = null,
        string? evidenceDirectory = null,
        string? editorExe = null,
        string? playerExe = null,
        string? buildOutputDirectory = null,
        bool runCapture = false,
        CancellationToken cancellationToken = default)
    {
        GameBriefManifest manifest = Inspect();
        string id = string.IsNullOrWhiteSpace(runId)
            ? DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmssfff")
            : runId.Trim();
        string evidence = evidenceDirectory is null
            ? Path.Combine(_project.ProjectRoot, ".xengine", "evidence", id)
            : ResolveProjectPath(evidenceDirectory);
        Directory.CreateDirectory(evidence);

        GameAssemblyResult assembly = Assemble();
        manifest = assembly.Manifest;
        string telemetryPath = Path.Combine(evidence, "telemetry.json");
        string inputScriptPath = ResolveProjectPath(manifest.Capture.InputScriptPath);
        var runtimeLogs = new Dictionary<string, string>(StringComparer.Ordinal);
        var assetHashes = CollectAssetHashes(manifest);
        int journalEntries = JournalReader.Query(_project.ProjectRoot, new JournalReadQuery(Limit: 200)).TotalAvailable;
        var gates = new List<GameAcceptanceGate>
        {
            new("manifest", true, manifest.ManifestHash, manifest.ManifestHash),
            new("required-assets", assembly.Succeeded, assembly.MissingAssets.Count == 0 ? "present" : string.Join(",", assembly.MissingAssets), "present"),
            new("journal", !manifest.Acceptance.RequireJournal || journalEntries > 0,
                $"{journalEntries} entries", manifest.Acceptance.RequireJournal ? ">=1 entries" : "optional"),
        };
        ProcessRunResult? build = null;
        ProcessRunResult? headless = null;
        CaptureResult? capture = null;
        if (!string.IsNullOrWhiteSpace(editorExe))
        {
            string output = buildOutputDirectory ?? manifest.Build.OutputDirectory
                ?? Path.Combine(_project.ProjectRoot, ".xengine", "build", id);
            if (!Path.IsPathRooted(output))
                output = Path.Combine(_project.ProjectRoot, output.Replace('/', Path.DirectorySeparatorChar));
            build = await BuildRunner.BuildAsync(editorExe, _project.ProjectRoot, output,
                manifest.Build.Profile, manifest.Build.Platform, cancellationToken).ConfigureAwait(false);
            gates.Add(new GameAcceptanceGate("build", build.Succeeded,
                build.Succeeded ? "succeeded" : $"exit={build.ExitCode}", "succeeded", build.Succeeded ? null : build.OutputTail));
            runtimeLogs["build"] = build.OutputTail;
        }
        if (!string.IsNullOrWhiteSpace(playerExe))
        {
            int smokeFrames = Math.Max(1, Math.Min(manifest.Capture.Frames, 300));
            double fixedDelta = manifest.Capture.Fps > 0 ? 1d / manifest.Capture.Fps : 1d / 30d;
            headless = await BuildRunner.RunHeadlessAsync(playerExe, manifest.EntryScene, smokeFrames, 0,
                fixedDelta, inputScriptPath, seed: manifest.Capture.Seed, stopOnError: true, telemetryPath: telemetryPath,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            gates.Add(new GameAcceptanceGate("headless", headless.Succeeded,
                headless.Succeeded ? "succeeded" : $"exit={headless.ExitCode}", "succeeded", headless.Succeeded ? null : headless.OutputTail));
            runtimeLogs["headless"] = headless.OutputTail;
            if (runCapture)
            {
                string captureDirectory = manifest.Capture.OutputDirectory is null
                    ? Path.Combine(evidence, "capture")
                    : ResolveProjectPath(manifest.Capture.OutputDirectory);
                capture = await BuildRunner.CaptureAsync(playerExe, captureDirectory,
                    manifest.Capture.Frames, manifest.Capture.Fps, manifest.Capture.Width, manifest.Capture.Height,
                    inputScriptPath, manifest.Capture.EncodeVideo, manifest.Capture.RequireVideo,
                    seed: manifest.Capture.Seed,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                gates.Add(new GameAcceptanceGate("capture", capture.Succeeded,
                    $"frames={capture.CapturedFrames}", $"frames={capture.RequestedFrames}", capture.Succeeded ? null : capture.Error));
            }
        }

        string combinedLogs = string.Join("\n", runtimeLogs.Values);
        if (manifest.Acceptance.RequiredLogMarkers is { Count: > 0 } markers)
        {
            bool markerPass = markers.All(marker => combinedLogs.Contains(marker, StringComparison.Ordinal));
            gates.Add(new GameAcceptanceGate("required-log-markers", markerPass,
                string.Join(",", markers.Where(marker => combinedLogs.Contains(marker, StringComparison.Ordinal))),
                string.Join(",", markers), markerPass ? null : "One or more required runtime log markers were not observed."));
        }
        if (manifest.Acceptance.ForbiddenLogPatterns is { Count: > 0 } forbidden)
        {
            string[] hits = forbidden.Where(pattern => combinedLogs.Contains(pattern, StringComparison.OrdinalIgnoreCase)).ToArray();
            gates.Add(new GameAcceptanceGate("forbidden-log-patterns", hits.Length == 0,
                hits.Length == 0 ? "none" : string.Join(",", hits), "none",
                hits.Length == 0 ? null : "Forbidden log patterns were observed."));
        }
        if (manifest.Acceptance.RequiredAssertions is { Count: > 0 } assertions)
        {
            bool assertionPass = assertions.All(assertion => combinedLogs.Contains(assertion, StringComparison.Ordinal));
            gates.Add(new GameAcceptanceGate("required-assertions", assertionPass,
                string.Join(",", assertions.Where(assertion => combinedLogs.Contains(assertion, StringComparison.Ordinal))),
                string.Join(",", assertions),
                assertionPass ? null : "One or more required gameplay assertions were not observed."));
        }

        if (!string.IsNullOrWhiteSpace(manifest.Capture.InputScriptPath))
        {
            bool replayValid = TryReadInputScript(inputScriptPath, out int replayEvents, out string? replayError);
            gates.Add(new GameAcceptanceGate("input-replay", replayValid,
                replayValid ? $"events={replayEvents}" : "invalid", "valid JSON events", replayError));
        }

        GamePerformanceMetrics? metrics = ReadTelemetry(telemetryPath, manifest.Capture.Width, manifest.Capture.Height);
        if (metrics is not null)
        {
            gates.Add(new GameAcceptanceGate("frame-time", metrics.CpuFrameTimeP95Ms <= manifest.Acceptance.MaxFrameTimeP95Ms,
                $"{metrics.CpuFrameTimeP95Ms:F3} ms", $"<={manifest.Acceptance.MaxFrameTimeP95Ms:F3} ms"));
            gates.Add(new GameAcceptanceGate("draw-calls", manifest.Acceptance.MaxDrawCalls <= 0 || metrics.DrawCalls <= manifest.Acceptance.MaxDrawCalls,
                metrics.DrawCalls.ToString(), $"<={manifest.Acceptance.MaxDrawCalls}"));
            gates.Add(new GameAcceptanceGate("triangles", manifest.Acceptance.MaxTriangles <= 0 || metrics.Triangles <= manifest.Acceptance.MaxTriangles,
                metrics.Triangles.ToString(), $"<={manifest.Acceptance.MaxTriangles}"));
            if (manifest.Acceptance.MaxManagedMemoryBytes > 0)
                gates.Add(new GameAcceptanceGate("managed-memory", metrics.ManagedMemoryBytes <= manifest.Acceptance.MaxManagedMemoryBytes,
                    metrics.ManagedMemoryBytes.ToString(), $"<={manifest.Acceptance.MaxManagedMemoryBytes}"));
        }

        bool succeeded = gates.All(static gate => gate.Passed);
        var report = new GameAcceptanceReport(id, succeeded, manifest.ManifestHash, evidence, gates,
            BuildArtifacts(evidence, build, headless, capture), DateTimeOffset.UtcNow,
            succeeded ? null : "One or more game acceptance gates failed.", build, headless, capture,
            runtimeLogs, assetHashes, metrics, journalEntries);
        File.WriteAllText(Path.Combine(evidence, "manifest.json"), JsonSerializer.Serialize(manifest, JsonOptions), Encoding.UTF8);
        File.WriteAllText(Path.Combine(evidence, "report.json"), JsonSerializer.Serialize(report, JsonOptions), Encoding.UTF8);
        if (build is not null) File.WriteAllText(Path.Combine(evidence, "build.json"), JsonSerializer.Serialize(build, JsonOptions), Encoding.UTF8);
        if (headless is not null) File.WriteAllText(Path.Combine(evidence, "run.json"), JsonSerializer.Serialize(headless, JsonOptions), Encoding.UTF8);
        if (capture is not null) File.WriteAllText(Path.Combine(evidence, "capture.json"), JsonSerializer.Serialize(capture, JsonOptions), Encoding.UTF8);
        string telemetryDestination = Path.Combine(evidence, "telemetry.json");
        if (File.Exists(telemetryPath)
            && !string.Equals(Path.GetFullPath(telemetryPath), Path.GetFullPath(telemetryDestination), StringComparison.OrdinalIgnoreCase))
            File.Copy(telemetryPath, telemetryDestination, overwrite: true);
        return report;
    }

    public GameAcceptanceReport Verify(string? runId = null, string? evidenceDirectory = null)
        => VerifyAsync(runId, evidenceDirectory).GetAwaiter().GetResult();

    private static IReadOnlyList<string> BuildArtifacts(string evidence, ProcessRunResult? build,
        ProcessRunResult? headless, CaptureResult? capture)
    {
        var artifacts = new List<string> { Path.Combine(evidence, "manifest.json"), Path.Combine(evidence, "report.json") };
        if (build is not null) artifacts.Add(Path.Combine(evidence, "build.json"));
        if (headless is not null) artifacts.Add(Path.Combine(evidence, "run.json"));
        if (capture is not null) artifacts.Add(Path.Combine(evidence, "capture.json"));
        if (headless is not null && File.Exists(Path.Combine(evidence, "telemetry.json")))
            artifacts.Add(Path.Combine(evidence, "telemetry.json"));
        return artifacts;
    }

    private string ResolveProjectPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        return Path.IsPathRooted(path)
            ? path
            : Path.Combine(_project.ProjectRoot, path.Replace('/', Path.DirectorySeparatorChar));
    }

    private Dictionary<string, string> CollectAssetHashes(GameBriefManifest manifest)
    {
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        void Add(string key, string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            string absolute = ResolveProjectPath(path);
            hashes[key] = File.Exists(absolute)
                ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(absolute))).ToLowerInvariant()
                : "missing";
        }

        Add("entryScene", manifest.EntryScene.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)
            ? manifest.EntryScene : "Assets/" + manifest.EntryScene.TrimStart('/'));
        Add("inputScript", manifest.Capture.InputScriptPath);
        foreach (GameAssetRequest asset in manifest.Assets)
            Add("asset:" + asset.Id, asset.AssetPath);
        string scripts = Path.Combine(_project.ProjectRoot, "Assets", "Scripts", "GamePipeline");
        if (Directory.Exists(scripts))
            foreach (string file in Directory.GetFiles(scripts, "*.cs"))
                Add("script:" + Path.GetRelativePath(_project.ProjectRoot, file).Replace('\\', '/'), file);
        return hashes;
    }

    private static bool TryReadInputScript(string path, out int eventCount, out string? error)
    {
        eventCount = 0;
        error = null;
        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
            JsonElement root = document.RootElement;
            JsonElement events = root.ValueKind == JsonValueKind.Array
                ? root
                : root.TryGetProperty("events", out JsonElement value) ? value : default;
            if (events.ValueKind != JsonValueKind.Array)
            {
                error = "Input script must contain an events array.";
                return false;
            }
            long previousFrame = -1;
            foreach (JsonElement item in events.EnumerateArray())
            {
                if (!item.TryGetProperty("frame", out JsonElement frame) || !frame.TryGetInt64(out long current) || current < 0 || current < previousFrame)
                {
                    error = "Input events must have non-negative, non-decreasing frame numbers.";
                    return false;
                }
                if (!item.TryGetProperty("action", out JsonElement action) || action.ValueKind != JsonValueKind.String)
                {
                    error = "Every input event requires an action.";
                    return false;
                }
                previousFrame = current;
                eventCount++;
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            error = ex.Message;
            return false;
        }
    }

    private static GamePerformanceMetrics? ReadTelemetry(string path, int width, int height)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
            JsonElement root = document.RootElement;
            double Number(string name) => root.TryGetProperty(name, out JsonElement value) && value.TryGetDouble(out double number) ? number : 0;
            long Long(string name) => root.TryGetProperty(name, out JsonElement value) && value.TryGetInt64(out long number) ? number : 0;
            string backend = root.TryGetProperty("backend", out JsonElement backendValue) && backendValue.ValueKind == JsonValueKind.String
                ? backendValue.GetString() ?? "unknown" : "unknown";
            return new GamePerformanceMetrics(Number("cpuFrameTimeP95Ms"), (int)Long("drawCalls"), Long("triangles"),
                Long("managedMemoryBytes"), Long("processPrivateMemoryBytes"), Number("gpuFrameTimeMs"), backend,
                width, height, Sampled: true);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public GamePackageResult Package(string outputPath, string? evidenceDirectory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        GameBriefManifest manifest = Inspect();
        string target = Path.GetFullPath(outputPath);
        string? parent = Path.GetDirectoryName(target);
        if (parent is not null) Directory.CreateDirectory(parent);
        if (File.Exists(target)) File.Delete(target);

        string evidence = evidenceDirectory is null
            ? Path.Combine(_project.ProjectRoot, ".xengine", "evidence")
            : ResolveProjectPath(evidenceDirectory);
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        AddPackageFile(files, ManifestPath(), ".xengine/game.json");
        AddPackageDirectory(files, Path.Combine(_project.ProjectRoot, ".xengine", "replays"), ".xengine/replays");
        AddPackageDirectory(files, Path.Combine(_project.ProjectRoot, "Assets", "Generated", "Game"), "Assets/Generated/Game");
        string entrySource = ResolveProjectPath(manifest.EntryScene.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)
            ? manifest.EntryScene : "Assets/" + manifest.EntryScene.TrimStart('/'));
        string entryName = NormalizeAssetEntry(manifest.EntryScene);
        AddPackageFile(files, entrySource, entryName);
        AddPackageFile(files, entrySource + ".meta", entryName + ".meta");
        AddPackageDirectory(files, Path.Combine(_project.ProjectRoot, "Assets", "Scripts", "GamePipeline"), "Assets/Scripts/GamePipeline");
        if (Directory.Exists(evidence))
        {
            foreach (string file in Directory.EnumerateFiles(evidence, "*", SearchOption.AllDirectories))
            {
                // Package outputs may live beside the acceptance report. Never package a prior
                // distribution archive into the next archive, otherwise retries change the input
                // set and break deterministic packaging.
                if (string.Equals(Path.GetExtension(file), ".zip", StringComparison.OrdinalIgnoreCase))
                    continue;
                string relative = Path.GetRelativePath(_project.ProjectRoot, file).Replace('\\', '/');
                if (relative.StartsWith("../", StringComparison.Ordinal) || relative == "..")
                    relative = "evidence/" + Path.GetFileName(file);
                AddPackageFile(files, file, relative);
            }
        }

        var included = new List<string>(files.Count + 1);
        using (ZipArchive archive = ZipFile.Open(target, ZipArchiveMode.Create))
        {
            foreach ((string entry, string source) in files)
            {
                ZipArchiveEntry packageEntry = archive.CreateEntry(entry, CompressionLevel.Optimal);
                packageEntry.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using (FileStream input = File.OpenRead(source))
                using (Stream output = packageEntry.Open())
                    input.CopyTo(output);
                included.Add(entry);
            }
            ZipArchiveEntry metadata = archive.CreateEntry(".xengine/package.json", CompressionLevel.Optimal);
            metadata.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
            using StreamWriter writer = new(metadata.Open(), Encoding.UTF8, leaveOpen: false);
            writer.Write(JsonSerializer.Serialize(new
            {
                manifestHash = manifest.ManifestHash,
                version = manifest.Version,
                engineVersion = typeof(GamePipelineService).Assembly.GetName().Version?.ToString(),
                files = included,
            }, JsonOptions));
            included.Add(".xengine/package.json");
        }

        return new GamePackageResult(true, target, manifest.ManifestHash, included);
    }

    private string ManifestPath() => Path.Combine(_project.ProjectRoot, ".xengine", "game.json");

    private static void AddPackageFile(IDictionary<string, string> files, string source, string entry)
    {
        if (File.Exists(source)) files[entry.Replace('\\', '/')] = source;
    }

    private static void AddPackageDirectory(IDictionary<string, string> files, string directory, string entryRoot)
    {
        if (!Directory.Exists(directory)) return;
        foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(directory, file).Replace('\\', '/');
            files[$"{entryRoot.TrimEnd('/')}/{relative}"] = file;
        }
    }

    private static string NormalizeAssetEntry(string path)
    {
        string normalized = path.Replace('\\', '/').TrimStart('/');
        return normalized.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)
            ? normalized : "Assets/" + normalized;
    }

    private void PersistManifest(GameBriefManifest manifest)
    {
        string path = ManifestPath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(manifest, JsonOptions), Encoding.UTF8);
    }

    private string? EnsureInputScript(GameBriefManifest manifest, List<string> warnings)
    {
        string relative = manifest.Capture.InputScriptPath
            ?? $".xengine/replays/{Slugify(manifest.Name)}.json";
        string absolute = Path.IsPathRooted(relative)
            ? relative
            : Path.Combine(_project.ProjectRoot, relative.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(absolute)) return relative;

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(absolute)!);
            object[] events = manifest.Dimension == "2d"
                ? [
                    new { frame = 0, action = "press", key = "D" },
                    new { frame = 18, action = "release", key = "D" },
                    new { frame = 20, action = "tap", key = "Space" },
                    new { frame = 30, action = "tap", key = "Space" },
                    new { frame = 40, action = "tap", key = "Space" },
                ]
                : [
                    new { frame = 0, action = "press", key = "W" },
                    new { frame = 20, action = "release", key = "W" },
                    new { frame = 24, action = "mouse", x = 640, y = 360 },
                    new { frame = 30, action = "press", mouseButton = 0 },
                    new { frame = 31, action = "release", mouseButton = 0 },
                ];
            File.WriteAllText(absolute, JsonSerializer.Serialize(new { version = 1, events }, JsonOptions), Encoding.UTF8);
            return relative;
        }
        catch (Exception ex)
        {
            warnings.Add($"Input replay script could not be created: {ex.Message}");
            return manifest.Capture.InputScriptPath;
        }
    }

    private void EnsureSampleScaffold(GameBriefManifest manifest, IReadOnlyList<GameAssetRequest> assets, List<string> warnings)
    {
        string sceneRelative = manifest.EntryScene.Replace('\\', '/');
        if (!sceneRelative.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            sceneRelative = "Assets/" + sceneRelative.TrimStart('/');
        string sceneAbsolute = Path.Combine(_project.ProjectRoot, sceneRelative.Replace('/', Path.DirectorySeparatorChar));
        string slug = Slugify(manifest.Name);
        string scriptRelative = $"Assets/Scripts/GamePipeline/{slug}.cs";
        string scriptAbsolute = Path.Combine(_project.ProjectRoot, scriptRelative.Replace('/', Path.DirectorySeparatorChar));
        string typeName = manifest.Dimension == "2d"
            ? "GamePipelineSamples.CrystalRunController"
            : "GamePipelineSamples.ArenaInteractionController";
        string script = manifest.Dimension == "2d"
            ? TwoDimensionalSampleScript
            : ThreeDimensionalSampleScript;

        try
        {
            if (!File.Exists(scriptAbsolute))
            {
                _scripts.CreateAsync(scriptAbsolute, scriptRelative, script,
                    ChangeProvenance.ForTool("xengine-cli.game-assemble", "create AI vertical-slice controller", $"game-assemble:{manifest.ManifestHash}:script"),
                    CancellationToken.None).GetAwaiter().GetResult();
            }
            else if (!string.Equals(File.ReadAllText(scriptAbsolute), script, StringComparison.Ordinal))
            {
                warnings.Add($"Existing sample script retained: {scriptRelative}");
            }

            if (!File.Exists(sceneAbsolute))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(sceneAbsolute)!);
                string scene = BuildSampleScene(manifest, typeName);
                File.WriteAllText(sceneAbsolute, scene, Encoding.UTF8);
                string metaPath = sceneAbsolute + ".meta";
                if (!File.Exists(metaPath))
                    File.WriteAllText(metaPath, $"{{\n  \"guid\": \"{StableGuid(manifest.ManifestHash + sceneRelative):D}\",\n  \"importer\": \"SceneImporter\",\n  \"importerVersion\": 3\n}}\n", Encoding.UTF8);

                EchoObject delta = EchoObject.NewCompound();
                delta["operation"] = new EchoObject("game-scaffold");
                delta["dimension"] = new EchoObject(manifest.Dimension);
                string afterHash = ProvenancedDelta.ContentHash(EchoObject.ReadFromString(scene));
                _journal.AppendAsync(sceneRelative, delta,
                    ChangeProvenance.ForTool("xengine-cli.game-assemble", "create AI vertical-slice scene", $"game-assemble:{manifest.ManifestHash}:scene"),
                    "", afterHash, CancellationToken.None).GetAwaiter().GetResult();
            }
            else if (!File.ReadAllText(sceneAbsolute).Contains(typeName, StringComparison.Ordinal))
            {
                warnings.Add($"Existing entry scene retained without sample controller: {sceneRelative}");
            }
        }
        catch (Exception ex)
        {
            warnings.Add($"Sample scaffold creation failed: {ex.Message}");
        }
        string generatedMeta = sceneAbsolute + ".meta";
        TryNormalizeGeneratedSceneMeta(generatedMeta);
    }

    private static void TryNormalizeGeneratedSceneMeta(string metaPath)
    {
        if (!File.Exists(metaPath)) return;
        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(metaPath));
            JsonElement root = document.RootElement;
            if (!root.TryGetProperty("guid", out JsonElement guidElement)
                || !Guid.TryParse(guidElement.GetString(), out Guid guid)) return;
            if (!root.TryGetProperty("importer", out JsonElement importer)
                || !string.Equals(importer.GetString(), "SceneImporter", StringComparison.Ordinal)) return;
            bool canonical = string.Equals(guid.ToString("D"), guidElement.GetString(), StringComparison.OrdinalIgnoreCase)
                && root.TryGetProperty("importerVersion", out _);
            if (canonical) return;
            File.WriteAllText(metaPath, $"{{\n  \"guid\": \"{guid:D}\",\n  \"importer\": \"SceneImporter\",\n  \"importerVersion\": 3\n}}\n", Encoding.UTF8);
        }
        catch (JsonException)
        {
            // Preserve user-authored malformed metadata. The editor will surface its importer error.
        }
    }

    private void EnsureBuildEntryScene(GameBriefManifest manifest, List<string> warnings)
    {
        string buildSettingsPath = Path.Combine(_project.ProjectRoot, "ProjectSettings", "Build.yaml");

        string sceneRelative = manifest.EntryScene.Replace('\\', '/').TrimStart('/');
        if (sceneRelative.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            sceneRelative = sceneRelative["Assets/".Length..];
        string sceneAbsolute = Path.Combine(_project.ProjectRoot, "Assets", sceneRelative.Replace('/', Path.DirectorySeparatorChar));
        string metaPath = sceneAbsolute + ".meta";
        if (!File.Exists(metaPath))
        {
            warnings.Add($"Entry scene has no meta GUID, so build scene settings were not updated: {sceneRelative}");
            return;
        }

        string? guid = null;
        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(metaPath));
            if (document.RootElement.TryGetProperty("guid", out JsonElement guidElement))
                guid = guidElement.GetString();
        }
        catch (JsonException) { }
        if (string.IsNullOrWhiteSpace(guid))
        {
            warnings.Add($"Entry scene meta has no GUID, so build scene settings were not updated: {sceneRelative}");
            return;
        }

        if (File.Exists(buildSettingsPath))
        {
            string before = File.ReadAllText(buildSettingsPath);
            string after = ReplaceSceneEntryGuid(before, sceneRelative, guid);
            if (!string.Equals(before, after, StringComparison.Ordinal))
            {
                File.WriteAllText(buildSettingsPath, after, Encoding.UTF8);
                AppendBuildSceneJournal("ProjectSettings/Build.yaml", sceneRelative, manifest.ManifestHash, before, after);
            }
        }

        string profileDirectory = Path.Combine(_project.ProjectRoot, "Assets", "Settings", "BuildProfiles");
        if (!Directory.Exists(profileDirectory)) return;
        foreach (string profilePath in Directory.EnumerateFiles(profileDirectory, "*.buildprofile", SearchOption.TopDirectoryOnly))
        {
            string before = File.ReadAllText(profilePath);
            string after = ReplaceSceneEntryGuid(before, sceneRelative, guid);
            if (string.Equals(before, after, StringComparison.Ordinal)) continue;
            File.WriteAllText(profilePath, after, Encoding.UTF8);
            string relativeProfile = Path.GetRelativePath(_project.ProjectRoot, profilePath).Replace('\\', '/');
            AppendBuildSceneJournal(relativeProfile, sceneRelative, manifest.ManifestHash, before, after);
        }
    }

    private static string ReplaceSceneEntryGuid(string text, string sceneRelative, string guid)
    {
        string[] candidates = [sceneRelative, "Assets/" + sceneRelative];
        int pathIndex = -1;
        string pathToken = "Path: \"";
        foreach (string candidate in candidates)
        {
            pathIndex = text.IndexOf($"Path: \"{candidate}\"", StringComparison.Ordinal);
            pathToken = "Path: \"";
            if (pathIndex < 0)
            {
                pathIndex = text.IndexOf($"\"Path\": \"{candidate}\"", StringComparison.Ordinal);
                pathToken = "\"Path\": \"";
            }
            if (pathIndex >= 0) break;
        }
        if (pathIndex < 0)
        {
            pathIndex = text.IndexOf("Path: \"", StringComparison.Ordinal);
            pathToken = "Path: \"";
            if (pathIndex < 0)
            {
                pathIndex = text.IndexOf("\"Path\": \"", StringComparison.Ordinal);
                pathToken = "\"Path\": \"";
            }
        }
        if (pathIndex < 0) return text;

        int pathValueStart = pathIndex + pathToken.Length;
        int pathValueEnd = text.IndexOf('"', pathValueStart);
        if (pathValueEnd <= pathValueStart) return text;
        string updated = text[..pathValueStart] + sceneRelative + text[pathValueEnd..];

        string guidToken = "SceneGuid: \"";
        int guidIndex = updated.IndexOf(guidToken, pathValueStart + sceneRelative.Length, StringComparison.Ordinal);
        if (guidIndex < 0)
        {
            guidToken = "\"SceneGuid\": \"";
            guidIndex = updated.IndexOf(guidToken, pathValueStart + sceneRelative.Length, StringComparison.Ordinal);
        }
        int nextPath = updated.IndexOf("\"Path\"", pathValueStart + sceneRelative.Length, StringComparison.Ordinal);
        int legacyNextPath = updated.IndexOf("Path:", pathValueStart + sceneRelative.Length, StringComparison.Ordinal);
        if (nextPath < 0 || (legacyNextPath >= 0 && legacyNextPath < nextPath))
            nextPath = legacyNextPath;
        if (guidIndex < 0 || (nextPath >= 0 && guidIndex > nextPath)) return updated;
        int guidValueStart = guidIndex + guidToken.Length;
        int guidValueEnd = updated.IndexOf('"', guidValueStart);
        return guidValueEnd > guidValueStart
            ? updated[..guidValueStart] + guid + updated[guidValueEnd..]
            : updated;
    }

    private void AppendBuildSceneJournal(string target, string sceneRelative, string manifestHash, string before, string after)
    {
        EchoObject delta = EchoObject.NewCompound();
        delta["operation"] = new EchoObject("game-entry-scene");
        delta["scene"] = new EchoObject(sceneRelative);
        _journal.AppendAsync(target, delta,
            ChangeProvenance.ForTool("xengine-cli.game-assemble", "set build entry scene", $"game-assemble:{manifestHash}:build-scene:{target}"),
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(before))).ToLowerInvariant(),
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(after))).ToLowerInvariant(),
            CancellationToken.None).GetAwaiter().GetResult();
    }

    private string BuildSampleScene(GameBriefManifest manifest, string controllerType)
    {
        // The player compiler uses <project>.Game for user scripts.
        string qualifiedType = $"{controllerType}, {ProjectAssemblyName()}.Game, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null";
        string cameraId = StableGuid(manifest.ManifestHash + ":camera").ToString();
        string rootId = StableGuid(manifest.ManifestHash + ":root").ToString();
        string playerId = StableGuid(manifest.ManifestHash + ":player").ToString();
        string targetId = StableGuid(manifest.ManifestHash + ":target").ToString();
        string[] extras = manifest.Dimension == "2d" ? ["CrystalA", "CrystalB", "CrystalC"] : ["ArenaTarget"];
        var body = new StringBuilder();
        body.Append("{\n  \"$id\": 1,\n  \"$type\": \"XEngine.Runtime.Resources.Scene, XEngine.Runtime, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null\",\n  \"serializeObj\": {\n    \"$id\": 2,\n    \"array\": [\n");
        body.Append(SceneGameObject("Main Camera", cameraId, "0F, 0F, -10F", CameraComponent(manifest.Dimension, StableGuid(manifest.ManifestHash + ":camera-component"))));
        body.Append(",\n");
        body.Append(SceneGameObject("GameRoot", rootId, "0F, 0F, 0F", CustomComponent(qualifiedType, StableGuid(manifest.ManifestHash + ":controller"))));
        body.Append(",\n");
        body.Append(SceneGameObject("Player", playerId, "0F, 0F, 0F", null));
        foreach (string extra in extras)
        {
            body.Append(",\n");
            body.Append(SceneGameObject(extra, StableGuid(manifest.ManifestHash + ":" + extra).ToString(), manifest.Dimension == "2d" ? "2F, 0F, 0F" : "0F, 0F, 3F", null));
        }
        body.Append("\n    ]\n  }\n}\n");
        return body.ToString();
    }

    private static string SceneGameObject(string name, string id, string position, string? component)
    {
        string[] p = position.Split(", ", StringSplitOptions.None);
        string components = component is null ? "[]" : "[" + component + "]";
        return $"      {{\n        \"$type\": \"XEngine.Runtime.GameObject, XEngine.Runtime, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null\",\n        \"Name\": \"{name}\",\n        \"AssetPath\": \"\",\n        \"Identifier\": \"{id}\",\n        \"Static\": 0B,\n        \"Enabled\": 1,\n        \"EnabledInHierarchy\": 1,\n        \"TagIndex\": 0,\n        \"LayerIndex\": 0,\n        \"HideFlags\": 0,\n        \"Transform\": {{\"_localPosition\": {{\"X\": {p[0]}, \"Y\": {p[1]}, \"Z\": {p[2]}}}, \"_localScale\": {{\"X\": 1F, \"Y\": 1F, \"Z\": 1F}}, \"_localRotation\": {{\"X\": 0F, \"Y\": 0F, \"Z\": 0F, \"W\": 1F}}}},\n        \"Components\": {components},\n        \"Children\": []\n      }}";
    }

    private static string CameraComponent(string dimension, Guid id)
    {
        long projection = dimension == "2d" ? 1 : 0;
        return $"{{\"$type\": \"XEngine.Runtime.Camera, XEngine.Runtime, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null\", \"_identifier\": {{\"$t\": \"g\", \"$v\": \"{id}\"}}, \"_enabled\": true, \"_enabledInHierarchy\": true, \"HideFlags\": 0, \"AssetPath\": \"\", \"AssetID\": {{\"$t\": \"g\", \"$v\": \"00000000-0000-0000-0000-000000000000\"}}, \"Name\": \"MainCamera\", \"ProjectionMode\": {projection}L, \"OrthographicSize\": 6F, \"FieldOfView\": 60F, \"NearClipPlane\": 0.1F, \"FarClipPlane\": 100F}}";
    }

    private static string CustomComponent(string type, Guid id)
        => $"{{\"$type\": \"{type}\", \"_identifier\": {{\"$t\": \"g\", \"$v\": \"{id}\"}}, \"_enabled\": true, \"_enabledInHierarchy\": true, \"HideFlags\": 0, \"AssetPath\": \"\", \"AssetID\": {{\"$t\": \"g\", \"$v\": \"00000000-0000-0000-0000-000000000000\"}}, \"Name\": \"\"}}";

    private static Guid StableGuid(string value)
    {
        byte[] hash = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(value));
        Span<byte> bytes = stackalloc byte[16];
        hash.AsSpan(0, 16).CopyTo(bytes);
        return new Guid(bytes);
    }

    private static string Slugify(string value)
    {
        var builder = new StringBuilder();
        foreach (char c in value)
            if (char.IsAsciiLetterOrDigit(c)) builder.Append(char.ToLowerInvariant(c));
            else if (builder.Length > 0 && builder[^1] != '-') builder.Append('-');
        return builder.ToString().Trim('-');
    }

    private static IReadOnlyList<GameAssetRequest> PreserveGeneratedAssetPaths(
        IReadOnlyList<GameAssetRequest> requested, IReadOnlyList<GameAssetRequest> existing)
    {
        if (existing.Count == 0) return requested;
        var result = new GameAssetRequest[requested.Count];
        for (int i = 0; i < requested.Count; i++)
        {
            GameAssetRequest value = requested[i];
            GameAssetRequest? previous = existing.FirstOrDefault(a => string.Equals(a.Id, value.Id, StringComparison.Ordinal));
            result[i] = value with
            {
                AssetPath = value.AssetPath ?? previous?.AssetPath,
                Source = value.Source ?? previous?.Source,
                Cost = value.Cost ?? previous?.Cost,
            };
        }
        return result;
    }

    private string ProjectAssemblyName()
    {
        string? file = Directory.Exists(_project.ProjectRoot)
            ? Directory.GetFiles(_project.ProjectRoot, "*.xengine").FirstOrDefault()
            : null;
        if (file is not null)
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(file));
                if (doc.RootElement.TryGetProperty("name", out JsonElement name)
                    && name.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(name.GetString()))
                    return name.GetString()!;
            }
            catch (JsonException) { }
        }
        return Path.GetFileName(_project.ProjectRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
    }

    private const string TwoDimensionalSampleScript = """
using XEngine.Runtime;
using XEngine.Vector;

namespace GamePipelineSamples;

public sealed class CrystalRunController : MonoBehaviour
{
    private GameObject? _player;
    private int _collected;

    public override void Start()
    {
        _player = GameObject.Find("Player");
        Debug.Log("CRYSTAL_RUN_READY");
    }

    public override void Update()
    {
        if (_player is null) return;
        Float2 move = Float2.Zero;
        if (Input.GetKey(KeyCode.W)) move += Float2.UnitY;
        if (Input.GetKey(KeyCode.S)) move -= Float2.UnitY;
        if (Input.GetKey(KeyCode.A)) move -= Float2.UnitX;
        if (Input.GetKey(KeyCode.D)) move += Float2.UnitX;
        _player.Transform.Position += new Float3(move.X, move.Y, 0F) * (4F * Time.DeltaTime);
        if (Input.GetKeyDown(KeyCode.Space))
        {
            _collected++;
            Debug.Log($"CRYSTAL_COLLECTED {_collected}");
            if (_collected >= 3) Debug.Log("CRYSTAL_RUN_COMPLETE");
        }
    }
}
""";

    private const string ThreeDimensionalSampleScript = """
using XEngine.Runtime;
using XEngine.Vector;

namespace GamePipelineSamples;

public sealed class ArenaInteractionController : MonoBehaviour
{
    private GameObject? _player;
    private bool _activated;

    public override void Start()
    {
        _player = GameObject.Find("Player");
        Debug.Log("ARENA_INTERACTION_READY");
    }

    public override void Update()
    {
        if (_player is null) return;
        Float3 move = Float3.Zero;
        if (Input.GetKey(KeyCode.W)) move += Float3.UnitZ;
        if (Input.GetKey(KeyCode.S)) move -= Float3.UnitZ;
        if (Input.GetKey(KeyCode.A)) move -= Float3.UnitX;
        if (Input.GetKey(KeyCode.D)) move += Float3.UnitX;
        _player.Transform.Position += move * (3F * Time.DeltaTime);
        if (Input.GetMouseButtonDown(0) && !_activated)
        {
            _activated = true;
            Debug.Log("ARENA_TARGET_ACTIVATED");
        }
    }
}
""";

    private static GameBriefManifest Load(string path)
    {
        GameBriefManifest? manifest = JsonSerializer.Deserialize<GameBriefManifest>(File.ReadAllText(path), JsonOptions);
        return manifest ?? throw new InvalidDataException($"Invalid game manifest: {path}");
    }

    private static GameBriefManifest Materialize(GameManifestDocument document, string hash)
    {
        GameBriefManifest manifest = new(document.SchemaVersion, document.Name, document.Dimension,
            document.Brief, document.EntryScene, document.Controls ?? [], document.Assets ?? [],
            document.Build ?? new GameBuildSettings(), document.Capture ?? new GameCaptureSettings(),
            document.Acceptance ?? DefaultsFor(document.Dimension), hash, DateTimeOffset.UtcNow);
        return manifest with { GameplayGoal = document.Brief };
    }

    private static string ComputeHash(GameManifestDocument document)
    {
        // Generated paths, provider bookkeeping and replay locations are materialized outputs;
        // exclude them from the contract hash so game_init remains idempotent after game_assemble.
        var canonical = document with
        {
            Assets = document.Assets?.Select(static asset => asset with { AssetPath = null, Source = null, Cost = null }).ToArray(),
            Capture = document.Capture is null ? null : document.Capture with { InputScriptPath = null, OutputDirectory = null },
        };
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(canonical, JsonOptions);
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    private static string NormalizeDimension(string? dimension)
    {
        string value = string.IsNullOrWhiteSpace(dimension) ? "2d" : dimension.Trim().ToLowerInvariant();
        return value switch
        {
            "2d" => value,
            "3d" => value,
            _ => throw new ArgumentException("dimension must be '2d' or '3d'.", nameof(dimension)),
        };
    }

    private static IReadOnlyList<GameControlBinding> ParseControls(string? json, string dimension)
    {
        if (string.IsNullOrWhiteSpace(json))
            return dimension == "2d"
                ? [new("move", "keyboard", "WASD", "move"), new("action", "keyboard", "Space", "action")]
                : [new("move", "keyboard", "WASD", "move"), new("look", "mouse", "delta", "look"), new("action", "mouse", "Left", "action")];
        return JsonSerializer.Deserialize<GameControlBinding[]>(json, JsonOptions)
            ?? throw new ArgumentException("controls must be a JSON array.", nameof(json));
    }

    private static IReadOnlyList<GameAssetRequest> ParseAssets(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        return JsonSerializer.Deserialize<GameAssetRequest[]>(json, JsonOptions)
            ?? throw new ArgumentException("assets must be a JSON array.", nameof(json));
    }

    private static GameAcceptanceSettings DefaultsFor(string dimension) => dimension == "2d"
        ? new(16.7, 500, 100000, 0, [], ["Error", "Exception"], true)
        : new(33, 1500, 500000, 0, [], ["Error", "Exception"], true);
}
