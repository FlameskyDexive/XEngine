using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace XEngine.Ai.Harness;

/// <summary>Metadata declared by a Workflow Pack's <c>pack.json</c>.</summary>
public sealed record WorkflowPackManifest(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("category")] string Category,
    [property: JsonPropertyName("workflows")] IReadOnlyList<string> Workflows,
    [property: JsonPropertyName("skills")] IReadOnlyList<string> Skills);

/// <summary>One discovered game-development Workflow Pack and its activation state in the project.</summary>
public sealed record WorkflowPackDescriptor(
    string Id,
    string Name,
    string Version,
    string Description,
    string Category,
    string Source,
    string SourcePath,
    bool Enabled,
    IReadOnlyList<string> Workflows,
    IReadOnlyList<string> Skills);

/// <summary>Result of listing Workflow Packs.</summary>
public sealed record WorkflowPackListResult(
    IReadOnlyList<WorkflowPackDescriptor> Packs,
    string? EngineRoot);

/// <summary>Result of enabling or disabling a Workflow Pack in a game project.</summary>
public sealed record WorkflowPackToggleResult(
    bool Success,
    string PackId,
    string Action,
    bool DryRun,
    string? Source,
    IReadOnlyList<string> Workflows,
    IReadOnlyList<string> Skills,
    IReadOnlyList<string> Warnings,
    string? Error);

/// <summary>
/// Discovers, enables, and disables game-development Workflow Packs across the 3-tier hierarchy:
/// <list type="number">
/// <item>Built-in packs shipped with the editor (<c>cli/packs/</c> in dev, <c>harness/packs/</c> when installed).</item>
/// <item>Package-contributed packs from installed XEngine packages (<c>Packages/*/AiWorkflow~/</c> and <c>Library/PackageCache/*/AiWorkflow~/</c>).</item>
/// <item>Project-local custom packs (<c>.xengine/packs/*/</c>).</item>
/// </list>
/// Blank game projects stay lean; packs are mounted on demand via <c>xengine harness pack enable &lt;id&gt;</c>
/// and cleanly removed when disabled.
/// </summary>
public static class WorkflowPackCatalog
{
    public const string PackFileName = "pack.json";
    public const string PackageWorkflowFolderName = "AiWorkflow~";
    public const string PacksManifestResource = "XEngine.Ai.Harness.Templates.packs.manifest";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Lists all packs declared in the embedded <c>packs.manifest</c> (for tests and release staging).</summary>
    public static IReadOnlyList<string> ReadBuiltinManifest()
    {
        using Stream? stream = typeof(WorkflowPackCatalog).Assembly.GetManifestResourceStream(PacksManifestResource);
        if (stream is null) return [];
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd()
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 && !line.StartsWith('#'))
            .ToArray();
    }

    /// <summary>Discovers all available Workflow Packs visible to <paramref name="projectRoot"/>.</summary>
    public static WorkflowPackListResult List(string? projectRoot, string? explicitEngineRoot = null)
    {
        EngineLayout? layout = projectRoot is not null
            ? EngineLocator.LocateFromProject(projectRoot, explicitEngineRoot)
            : (explicitEngineRoot is not null ? EngineLocator.Describe(explicitEngineRoot) : EngineLocator.Locate(AppContext.BaseDirectory));

        HashSet<string> enabled = projectRoot is not null
            ? ReadEnabledPacks(projectRoot)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var byId = new Dictionary<string, WorkflowPackDescriptor>(StringComparer.OrdinalIgnoreCase);

        // 1. Built-in packs shipped with the editor (lowest priority; overridden by package or project packs).
        if (layout?.PacksSource is { Length: > 0 } builtinDir && Directory.Exists(builtinDir))
        {
            foreach (string dir in Directory.EnumerateDirectories(builtinDir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                if (TryReadPack(dir, "builtin", enabled, out WorkflowPackDescriptor? desc))
                    byId[desc!.Id] = desc;
            }
        }

        // 2. Package-contributed packs (Library/PackageCache then Packages so local/embedded packages win).
        if (projectRoot is not null && Directory.Exists(projectRoot))
        {
            foreach (string pkgDir in EnumeratePackageWorkflowDirs(projectRoot))
            {
                if (TryReadPack(pkgDir, "package", enabled, out WorkflowPackDescriptor? desc))
                    byId[desc!.Id] = desc;
            }

            // 3. Project-local custom packs (.xengine/packs/<id>/).
            string projectPacksDir = Path.Combine(projectRoot, ".xengine", "packs");
            if (Directory.Exists(projectPacksDir))
            {
                foreach (string dir in Directory.EnumerateDirectories(projectPacksDir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
                {
                    if (TryReadPack(dir, "project", enabled, out WorkflowPackDescriptor? desc))
                        byId[desc!.Id] = desc;
                }
            }
        }

        WorkflowPackDescriptor[] ordered = byId.Values
            .OrderBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return new WorkflowPackListResult(ordered, layout?.EngineRoot);
    }

    /// <summary>
    /// Returns workflow directories in ascending precedence order (later directories override earlier ones):
    /// built-in packs → enabled harness packs → package-contributed packs → project <c>.xengine/workflows</c>.
    /// </summary>
    public static IReadOnlyList<string> ResolveWorkflowDirectories(string projectRoot, string? explicitEngineRoot = null)
    {
        var dirs = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddIfExists(string path)
        {
            if (!Directory.Exists(path)) return;
            string full = Path.GetFullPath(path);
            if (seen.Add(full)) dirs.Add(full);
        }

        EngineLayout? layout = EngineLocator.LocateFromProject(projectRoot, explicitEngineRoot);
        if (layout?.PacksSource is { Length: > 0 } builtinDir && Directory.Exists(builtinDir))
        {
            foreach (string packDir in Directory.EnumerateDirectories(builtinDir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
                AddIfExists(Path.Combine(packDir, "workflows"));
        }

        string enabledPacksDir = Path.Combine(projectRoot, ".xengine", "harness", "packs");
        if (Directory.Exists(enabledPacksDir))
        {
            foreach (string packDir in Directory.EnumerateDirectories(enabledPacksDir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
                AddIfExists(Path.Combine(packDir, "workflows"));
        }

        foreach (string pkgPackDir in EnumeratePackageWorkflowDirs(projectRoot))
            AddIfExists(Path.Combine(pkgPackDir, "workflows"));

        string projectPacksDir = Path.Combine(projectRoot, ".xengine", "packs");
        if (Directory.Exists(projectPacksDir))
        {
            foreach (string packDir in Directory.EnumerateDirectories(projectPacksDir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
                AddIfExists(Path.Combine(packDir, "workflows"));
        }

        AddIfExists(Path.Combine(projectRoot, ".xengine", "workflows"));
        return dirs;
    }

    /// <summary>Mounts a Workflow Pack's workflows and skills into the project's <c>.xengine/harness/</c>.</summary>
    public static WorkflowPackToggleResult Enable(
        string projectRoot,
        string packId,
        string? explicitEngineRoot = null,
        bool dryRun = false)
    {
        string root = Path.GetFullPath(projectRoot);
        if (!Directory.Exists(root))
            return Fail(packId, "enable", dryRun, $"Project root does not exist: '{root}'.");
        if (string.IsNullOrWhiteSpace(packId))
            return Fail(packId, "enable", dryRun, "Pack id is required.");

        WorkflowPackListResult discovered = List(root, explicitEngineRoot);
        WorkflowPackDescriptor? pack = discovered.Packs.FirstOrDefault(
            p => string.Equals(p.Id, packId, StringComparison.OrdinalIgnoreCase));
        if (pack is null)
        {
            string available = discovered.Packs.Count == 0
                ? "(none)"
                : string.Join(", ", discovered.Packs.Select(p => p.Id));
            return Fail(packId, "enable", dryRun, $"Workflow pack '{packId}' not found. Available: {available}.");
        }

        var warnings = new List<string>();
        if (dryRun)
        {
            return new WorkflowPackToggleResult(
                true, pack.Id, "enable", true, pack.Source, pack.Workflows, pack.Skills, warnings, null);
        }

        string destPackDir = Path.Combine(root, ".xengine", "harness", "packs", pack.Id);
        if (new DirectoryInfo(destPackDir).LinkTarget != null)
            return Fail(pack.Id, "enable", false, $"Refusing linked pack path: '{destPackDir}'.");

        if (Directory.Exists(destPackDir))
            Directory.Delete(destPackDir, recursive: true);
        Directory.CreateDirectory(destPackDir);

        string srcManifest = Path.Combine(pack.SourcePath, PackFileName);
        if (File.Exists(srcManifest))
            File.Copy(srcManifest, Path.Combine(destPackDir, PackFileName), overwrite: true);

        string srcWorkflows = Path.Combine(pack.SourcePath, "workflows");
        if (Directory.Exists(srcWorkflows))
            CopyDirectoryOverwrite(srcWorkflows, Path.Combine(destPackDir, "workflows"));

        string srcSkills = Path.Combine(pack.SourcePath, "skills");
        var installedSkills = new List<string>();
        if (Directory.Exists(srcSkills))
        {
            CopyDirectoryOverwrite(srcSkills, Path.Combine(destPackDir, "skills"));
            string projectSkillsRoot = Path.Combine(root, ".xengine", "harness", "skills");
            Directory.CreateDirectory(projectSkillsRoot);
            foreach (string skillDir in Directory.EnumerateDirectories(srcSkills).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                string skillName = Path.GetFileName(skillDir);
                string targetSkillDir = Path.Combine(projectSkillsRoot, skillName);
                if (new DirectoryInfo(targetSkillDir).LinkTarget != null)
                {
                    warnings.Add($"Skipped linked skill directory '{skillName}'.");
                    continue;
                }
                CopyDirectoryOverwrite(skillDir, targetSkillDir);
                installedSkills.Add(skillName);
            }
        }

        UpdateStampEnabledPacks(root, pack.Id, installedSkills, enable: true);
        return new WorkflowPackToggleResult(
            true, pack.Id, "enable", false, pack.Source, pack.Workflows, installedSkills, warnings, null);
    }

    /// <summary>Cleanly removes a previously enabled Workflow Pack from <c>.xengine/harness/</c>.</summary>
    public static WorkflowPackToggleResult Disable(
        string projectRoot,
        string packId,
        bool dryRun = false)
    {
        string root = Path.GetFullPath(projectRoot);
        if (!Directory.Exists(root))
            return Fail(packId, "disable", dryRun, $"Project root does not exist: '{root}'.");
        if (string.IsNullOrWhiteSpace(packId))
            return Fail(packId, "disable", dryRun, "Pack id is required.");

        string destPackDir = Path.Combine(root, ".xengine", "harness", "packs", packId);
        List<string> trackedSkills = ReadPackOwnedSkills(root, packId);
        List<string> trackedWorkflows = Directory.Exists(Path.Combine(destPackDir, "workflows"))
            ? Directory.EnumerateFiles(Path.Combine(destPackDir, "workflows"), "*.json")
                .Select(f => Path.GetFileNameWithoutExtension(f)!)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList()
            : [];

        bool wasEnabled = Directory.Exists(destPackDir) || ReadEnabledPacks(root).Contains(packId);
        var warnings = new List<string>();
        if (!wasEnabled)
        {
            warnings.Add($"Workflow pack '{packId}' was not enabled in this project.");
            return new WorkflowPackToggleResult(true, packId, "disable", dryRun, null, [], [], warnings, null);
        }

        if (dryRun)
        {
            return new WorkflowPackToggleResult(
                true, packId, "disable", true, null, trackedWorkflows, trackedSkills, warnings, null);
        }

        if (Directory.Exists(destPackDir))
            Directory.Delete(destPackDir, recursive: true);

        // Remove only skills owned by this pack (never delete core harness skills).
        HashSet<string> coreSkills = ReadCoreSkillNames();
        string projectSkillsRoot = Path.Combine(root, ".xengine", "harness", "skills");
        foreach (string skill in trackedSkills)
        {
            if (coreSkills.Contains(skill)) continue;
            string dir = Path.Combine(projectSkillsRoot, skill);
            if (Directory.Exists(dir) && new DirectoryInfo(dir).LinkTarget == null)
                Directory.Delete(dir, recursive: true);
        }

        UpdateStampEnabledPacks(root, packId, [], enable: false);
        return new WorkflowPackToggleResult(
            true, packId, "disable", false, null, trackedWorkflows, trackedSkills, warnings, null);
    }

    /// <summary>Re-synchronizes all currently enabled packs during <c>harness upgrade</c>.</summary>
    public static IReadOnlyList<string> RefreshEnabledPacks(string projectRoot, string? explicitEngineRoot = null)
    {
        var warnings = new List<string>();
        foreach (string packId in ReadEnabledPacks(projectRoot).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            WorkflowPackToggleResult res = Enable(projectRoot, packId, explicitEngineRoot, dryRun: false);
            if (!res.Success && res.Error is not null)
                warnings.Add($"Could not refresh enabled pack '{packId}': {res.Error}");
        }
        return warnings;
    }

    /// <summary>Reads enabled pack IDs recorded in <c>.xengine/harness.json</c> (plus on-disk pack dirs).</summary>
    public static HashSet<string> ReadEnabledPacks(string projectRoot)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string packsDir = Path.Combine(projectRoot, ".xengine", "harness", "packs");
        if (Directory.Exists(packsDir))
        {
            foreach (string dir in Directory.EnumerateDirectories(packsDir))
                set.Add(Path.GetFileName(dir));
        }

        string stampPath = Path.Combine(projectRoot, ".xengine", "harness.json");
        if (!File.Exists(stampPath)) return set;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(stampPath));
            if (doc.RootElement.TryGetProperty("enabledPacks", out JsonElement el) && el.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in el.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                        set.Add(item.GetString()!);
                }
            }
        }
        catch { /* ignore malformed stamp */ }
        return set;
    }

    internal static Dictionary<string, List<string>> ReadPackSkillLedger(string projectRoot)
    {
        var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        string stampPath = Path.Combine(projectRoot, ".xengine", "harness.json");
        if (!File.Exists(stampPath)) return map;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(stampPath));
            if (doc.RootElement.TryGetProperty("packSkills", out JsonElement obj) && obj.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty prop in obj.EnumerateObject())
                {
                    if (prop.Value.ValueKind != JsonValueKind.Array) continue;
                    map[prop.Name] = prop.Value.EnumerateArray()
                        .Where(x => x.ValueKind == JsonValueKind.String)
                        .Select(x => x.GetString()!)
                        .Where(s => !string.IsNullOrWhiteSpace(s))
                        .ToList();
                }
            }
        }
        catch { /* ignore malformed stamp */ }
        return map;
    }

    private static List<string> ReadPackOwnedSkills(string projectRoot, string packId)
    {
        Dictionary<string, List<string>> ledger = ReadPackSkillLedger(projectRoot);
        if (ledger.TryGetValue(packId, out List<string>? recorded) && recorded.Count > 0)
            return recorded;

        string packSkillsDir = Path.Combine(projectRoot, ".xengine", "harness", "packs", packId, "skills");
        if (!Directory.Exists(packSkillsDir)) return [];
        return Directory.EnumerateDirectories(packSkillsDir)
            .Select(Path.GetFileName)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => n!)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static void UpdateStampEnabledPacks(
        string projectRoot, string packId, IReadOnlyList<string> installedSkills, bool enable)
    {
        string xengineDir = Path.Combine(projectRoot, ".xengine");
        Directory.CreateDirectory(xengineDir);
        string stampPath = Path.Combine(xengineDir, "harness.json");

        JsonObject root = File.Exists(stampPath)
            ? (JsonNode.Parse(File.ReadAllText(stampPath))?.AsObject() ?? new JsonObject())
            : new JsonObject();

        HashSet<string> enabled = ReadEnabledPacks(projectRoot);
        if (enable) enabled.Add(packId);
        else enabled.Remove(packId);

        var enabledArr = new JsonArray();
        foreach (string id in enabled.OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
            enabledArr.Add(id);
        root["enabledPacks"] = enabledArr;

        Dictionary<string, List<string>> ledger = ReadPackSkillLedger(projectRoot);
        if (enable) ledger[packId] = installedSkills.ToList();
        else ledger.Remove(packId);

        var ledgerObj = new JsonObject();
        foreach (var kv in ledger.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            var arr = new JsonArray();
            foreach (string s in kv.Value) arr.Add(s);
            ledgerObj[kv.Key] = arr;
        }
        root["packSkills"] = ledgerObj;

        string tmp = stampPath + "." + Guid.NewGuid().ToString("N");
        File.WriteAllText(tmp, root.ToJsonString(JsonOptions));
        File.Move(tmp, stampPath, overwrite: true);
    }

    private static IEnumerable<string> EnumeratePackageWorkflowDirs(string projectRoot)
    {
        foreach (string container in new[]
        {
            Path.Combine(projectRoot, "Library", "PackageCache"),
            Path.Combine(projectRoot, "Packages"),
        })
        {
            if (!Directory.Exists(container)) continue;
            foreach (string pkgDir in Directory.EnumerateDirectories(container).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                string aiDir = Path.Combine(pkgDir, PackageWorkflowFolderName);
                if (Directory.Exists(aiDir))
                    yield return aiDir;
            }
        }
    }

    private static bool TryReadPack(
        string dir, string source, HashSet<string> enabled, out WorkflowPackDescriptor? descriptor)
    {
        descriptor = null;
        string manifestPath = Path.Combine(dir, PackFileName);
        if (!File.Exists(manifestPath)) return false;

        try
        {
            WorkflowPackManifest? manifest = JsonSerializer.Deserialize<WorkflowPackManifest>(
                File.ReadAllText(manifestPath), JsonOptions);
            if (manifest is null || string.IsNullOrWhiteSpace(manifest.Id)) return false;

            IReadOnlyList<string> workflows = manifest.Workflows is { Count: > 0 }
                ? manifest.Workflows
                : DiscoverWorkflowNames(Path.Combine(dir, "workflows"));
            IReadOnlyList<string> skills = manifest.Skills is { Count: > 0 }
                ? manifest.Skills
                : DiscoverSkillNames(Path.Combine(dir, "skills"));

            descriptor = new WorkflowPackDescriptor(
                manifest.Id,
                string.IsNullOrWhiteSpace(manifest.Name) ? manifest.Id : manifest.Name,
                string.IsNullOrWhiteSpace(manifest.Version) ? "0.1.0" : manifest.Version,
                manifest.Description ?? "",
                string.IsNullOrWhiteSpace(manifest.Category) ? "game-dev" : manifest.Category,
                source,
                Path.GetFullPath(dir),
                enabled.Contains(manifest.Id),
                workflows,
                skills);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static IReadOnlyList<string> DiscoverWorkflowNames(string workflowsDir)
    {
        if (!Directory.Exists(workflowsDir)) return [];
        return Directory.EnumerateFiles(workflowsDir, "*.json")
            .Select(f => Path.GetFileNameWithoutExtension(f)!)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static IReadOnlyList<string> DiscoverSkillNames(string skillsDir)
    {
        if (!Directory.Exists(skillsDir)) return [];
        return Directory.EnumerateDirectories(skillsDir)
            .Where(d => File.Exists(Path.Combine(d, "SKILL.md")))
            .Select(Path.GetFileName)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => n!)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static HashSet<string> ReadCoreSkillNames()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using Stream? stream = typeof(HarnessInstaller).Assembly.GetManifestResourceStream(HarnessInstaller.ManifestResource);
        if (stream is null) return set;
        using var reader = new StreamReader(stream);
        foreach (string raw in reader.ReadToEnd().Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length > 0 && !line.StartsWith('#'))
                set.Add(line);
        }
        return set;
    }

    private static void CopyDirectoryOverwrite(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (string file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.TopDirectoryOnly))
            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), overwrite: true);
        foreach (string sub in Directory.EnumerateDirectories(sourceDir))
            CopyDirectoryOverwrite(sub, Path.Combine(destDir, Path.GetFileName(sub)));
    }

    private static WorkflowPackToggleResult Fail(string packId, string action, bool dryRun, string error) =>
        new(false, packId, action, dryRun, null, [], [], [], error);
}
