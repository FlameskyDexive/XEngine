using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.Json;
using XEngine.Ai.Protocol;

namespace XEngine.Ai.Harness;

/// <summary>Outcome of one <see cref="HarnessInstaller.Install"/> run.</summary>
public sealed record HarnessInstallResult(
    bool Success,
    string? EngineRoot,
    string Edition,
    IReadOnlyList<string> Skills,
    IReadOnlyList<string> Files,
    IReadOnlyList<string> Warnings,
    string? Error)
{
    public static HarnessInstallResult Failure(string error) =>
        new(false, null, AiEditionNames.ToWireName(AiEdition.User), [], [], [], error);
}

/// <summary>Current harness state of a project (harness status verb / editor diagnostics).</summary>
public sealed record HarnessStatus(
    bool Installed,
    string? HarnessVersion,
    string? Edition,
    string? EngineRoot,
    bool UpToDate,
    IReadOnlyList<string> MissingFiles,
    IReadOnlyList<string> MissingSkills,
    IReadOnlyList<string>? EnabledPacks = null);

/// <summary>
/// Seeds the user-edition agent harness (三件套 + 技能包) into a game project:
/// <c>.mcp.json</c> (offline CLI + live editor wiring), <c>AGENTS.md</c> (agent guide, from the
/// embedded template), and the curated skills copied to <c>.xengine/harness/skills/</c>; stamped
/// by <c>.xengine/harness.json</c> for later <c>status</c>/<c>upgrade</c>. Idempotent: re-running
/// preserves user guides, skills and unrelated MCP servers.
/// </summary>
public static class HarnessInstaller
{
    public const string HarnessVersion = "0.2.0";
    public const string AgentsTemplateResource = "XEngine.Ai.Harness.Templates.AGENTS.md.tmpl";
    public const string ManifestResource = "XEngine.Ai.Harness.Templates.skills.manifest";

    private const string AgentsFileName = "AGENTS.md";
    private const string McpFileName = ".mcp.json";
    private const string StampFileName = "harness.json";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static HarnessInstallResult Install(string projectRoot, string? engineRoot = null)
    {
        string root = Path.GetFullPath(projectRoot);
        if (!Directory.Exists(root))
        {
            return HarnessInstallResult.Failure($"Project root does not exist: '{root}'.");
        }

        EngineLayout? layout = EngineLocator.LocateFromProject(root, engineRoot);
        if (layout is null)
        {
            return HarnessInstallResult.Failure(
                "Could not locate the engine installation (looked up-walk for the engine repo " +
                "layout 'XEngine.sln + Tools/', then for a shipped 'harness/skills/' install). " +
                "Pass the engine root explicitly.");
        }

        var plan = Preview(root, layout);
        if (plan.Conflict != null) return HarnessInstallResult.Failure(plan.Conflict);
        foreach (string dest in new[] { ".xengine", ".xengine/harness", ".xengine/harness/skills",
            ".xengine/ipc.enabled", ".xengine/harness.json", AgentsFileName, McpFileName })
            if (new FileInfo(Path.Combine(root, dest)).LinkTarget != null)
                return HarnessInstallResult.Failure($"Refusing a linked harness path: {dest}");
        if (!plan.Changed && Status(root).UpToDate)
            return new(true, layout.EngineRoot, "user", ReadManifest(), [], [], null);
        var warnings = new List<string>();
        var files = new List<string>();

        // 1. Skills: copy every manifest-listed skill folder into the project.
        List<string> skills = ReadManifest();
        string skillsDest = Path.Combine(root, ".xengine", "harness", "skills");
        Directory.CreateDirectory(skillsDest);
        foreach (string skill in skills)
        {
            string source = Path.Combine(layout.SkillsSource, skill);
            if (!Directory.Exists(source))
            {
                warnings.Add($"skill '{skill}' not found in '{layout.SkillsSource}' — skipped.");
                continue;
            }
            CopyDirectory(source, Path.Combine(skillsDest, skill));
        }
        if (Directory.Exists(skillsDest))
        {
            files.Add(Path.Combine(".xengine", "harness", "skills"));
        }

        if (plan.Json.Length > 0)
        {
            string path = Path.Combine(root, McpFileName);
            if (File.Exists(path))
            {
                string backup = path + "." + DateTime.UtcNow.ToString("yyyyMMddHHmmssfffffff") + ".bak";
                File.Copy(path, backup);
                warnings.Add($"Restore previous settings by copying '{backup}' to '{path}'.");
            }
            string tmp = path + "." + Guid.NewGuid().ToString("N");
            File.WriteAllText(tmp, plan.Json);
            File.Move(tmp, path, true);
        }
        string enabled = Path.Combine(".xengine", "ipc.enabled");
        if (!File.Exists(Path.Combine(root, enabled))) File.WriteAllText(Path.Combine(root, enabled), "");
        files.Add(enabled);
        files.Add(McpFileName);

        // 3. AGENTS.md — the agent guide, placeholders resolved.
        string agentsPath = Path.Combine(root, AgentsFileName);
        string template = ReadEmbeddedResource(AgentsTemplateResource);
        if (!File.Exists(agentsPath)) File.WriteAllText(agentsPath, template
            .Replace("{{PROJECT_NAME}}", Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar)))
            .Replace("{{ENGINE_ROOT}}", layout.EngineRoot)
            .Replace("{{HARNESS_VERSION}}", HarnessVersion));
        files.Add(AgentsFileName);

        // 4. Stamp for status/upgrade (preserve enabled Workflow Packs across reinstall/upgrade).
        HashSet<string> existingPacks = WorkflowPackCatalog.ReadEnabledPacks(root);
        Dictionary<string, List<string>> existingPackSkills = WorkflowPackCatalog.ReadPackSkillLedger(root);
        string stampPath = Path.Combine(root, ".xengine", StampFileName);
        File.WriteAllText(stampPath, JsonSerializer.Serialize(new
        {
            harnessVersion = HarnessVersion,
            edition = AiEditionNames.ToWireName(AiEdition.User),
            engineRoot = layout.EngineRoot,
            installedAtUtc = DateTimeOffset.UtcNow,
            files,
            skills = skills.Where(s => !warnings.Any(w => w.StartsWith($"skill '{s}' "))).ToArray(),
            enabledPacks = existingPacks.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray(),
            packSkills = existingPackSkills,
        }, JsonOptions));
        files.Add(Path.Combine(".xengine", StampFileName));

        if (existingPacks.Count > 0)
            warnings.AddRange(WorkflowPackCatalog.RefreshEnabledPacks(root, layout.EngineRoot));

        return new HarnessInstallResult(true, layout.EngineRoot,
            AiEditionNames.ToWireName(AiEdition.User), skills, files, warnings, null);
    }

    public static HarnessStatus Status(string projectRoot)
    {
        string root = Path.GetFullPath(projectRoot);
        string stampPath = Path.Combine(root, ".xengine", StampFileName);
        if (!File.Exists(stampPath))
        {
            return new HarnessStatus(false, null, null, null, false, [], []);
        }

        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(stampPath));
        JsonElement stamp = doc.RootElement;
        string version = stamp.GetProperty("harnessVersion").GetString() ?? "";
        string edition = stamp.GetProperty("edition").GetString() ?? "";
        string engineRoot = stamp.GetProperty("engineRoot").GetString() ?? "";

        var missingFiles = new List<string>();
        foreach (JsonElement f in stamp.GetProperty("files").EnumerateArray())
        {
            string rel = f.GetString() ?? "";
            if (rel.EndsWith("skills", StringComparison.Ordinal) ? !Directory.Exists(Path.Combine(root, rel))
                : !File.Exists(Path.Combine(root, rel)))
            {
                missingFiles.Add(rel);
            }
        }

        var missingSkills = new List<string>();
        string skillsDest = Path.Combine(root, ".xengine", "harness", "skills");
        foreach (JsonElement s in stamp.GetProperty("skills").EnumerateArray())
        {
            string skill = s.GetString() ?? "";
            if (!File.Exists(Path.Combine(skillsDest, skill, "SKILL.md"))) missingSkills.Add(skill);
        }

        string[] enabledPacks = WorkflowPackCatalog.ReadEnabledPacks(root)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new HarnessStatus(true, version, edition, engineRoot,
            UpToDate: version == HarnessVersion && missingFiles.Count == 0 && missingSkills.Count == 0,
            missingFiles, missingSkills, enabledPacks);
    }

    // ---- helpers ----

    private static Dictionary<string, object> Server(string command, string[] args) => new()
    {
        ["command"] = command,
        ["args"] = args,
    };

    private static List<string> ReadManifest()
    {
        return ReadEmbeddedResource(ManifestResource)
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 && !line.StartsWith('#'))
            .ToList();
    }

    private static string ReadEmbeddedResource(string name)
    {
        using Stream stream = typeof(HarnessInstaller).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Embedded harness resource '{name}' missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public sealed record Migration(bool Changed, string? Conflict, JsonNode? Before, JsonNode? After,
        [property: System.Text.Json.Serialization.JsonIgnore] string Json);

    public static Migration Preview(string root, EngineLayout layout)
    {
        string path = Path.Combine(root, McpFileName);
        JsonObject document = File.Exists(path)
            ? JsonNode.Parse(File.ReadAllText(path))?.AsObject() ?? throw new JsonException("Empty .mcp.json")
            : new();
        string original = document.ToJsonString();
        document["mcpServers"] ??= new JsonObject();
        var servers = document["mcpServers"]!.AsObject();
        // Previews must not echo environment variables or custom credentials.
        JsonNode? before = null;
        var target = JsonSerializer.SerializeToNode(Server(layout.Cli.Command, layout.Cli.ServeArgs(root)))!.AsObject();
        if (servers["xengine"] is JsonObject existing)
        {
            string? command = existing["command"]?.GetValue<string>();
            var args = existing["args"]?.AsArray().Select(a => a!.GetValue<string>()).ToArray() ?? [];
            before = new JsonObject { ["command"] = command, ["args"] = existing["args"]?.DeepClone() };
            int offset = Path.GetFileNameWithoutExtension(command) == "dotnet" && args.Length > 0 &&
                Path.GetFileName(args[0]) == "xengine-cli.dll" ? 1 : 0;
            string? oldEngine = Status(root).EngineRoot;
            bool knownCli = offset == 1
                ? args[0] == layout.Cli.BaseArgs.FirstOrDefault() || oldEngine != null &&
                    (args[0] == Path.Combine(oldEngine, "Tools", "XEngine.Ai.Host", "bin", "Debug", "net11.0", "xengine-cli.dll") ||
                     args[0] == Path.Combine(oldEngine, "Tools", "XEngine.Ai.Host", "bin", "Debug", "net10.0", "xengine-cli.dll"))
                : command == layout.Cli.Command && layout.Cli.BaseArgs.Length == 0 || oldEngine != null &&
                    command == Path.Combine(oldEngine, "tools", OperatingSystem.IsWindows() ? "xengine-cli.exe" : "xengine-cli");
            if (!knownCli ||
                args.Length < offset + 3 || args[offset] != "serve" || args[offset + 1] != "--project" ||
                !args.Skip(offset + 3).SequenceEqual(layout.Cli.ServeArgs(root).Skip(layout.Cli.BaseArgs.Length + 3)) &&
                args.Length != offset + 3)
                return new(false, "Custom xengine command or arguments. Merge manually.", null, target, "");
            existing["command"] = layout.Cli.Command;
            existing["args"] = target["args"]!.DeepClone();
        }
        else if (servers.ContainsKey("xengine"))
            return new(false, "Invalid xengine entry. Merge manually.", before, target, "");
        else servers["xengine"] = target.DeepClone();
        if (servers.ContainsKey("xengine-live") && servers["xengine-live"] is not JsonObject)
            return new(false, "Invalid xengine-live entry. Merge manually.", before, target, "");
        if (servers["xengine-live"] is JsonObject live)
        {
            if (live.Count != 2 || live["command"]?.GetValue<string>() != EngineLocator.FindEditor(layout.EngineRoot)
                || !JsonNode.DeepEquals(live["args"], new JsonArray("--serve", "--project", root)))
                return new(false, "Custom xengine-live entry. Stop the previous launcher and merge manually.", before, target, "");
            before = new JsonObject { ["xengine"] = before, ["xengine-live"] = live.DeepClone() };
            servers.Remove("xengine-live");
        }
        bool changed = original != document.ToJsonString();
        return new(changed || !Status(root).UpToDate || !File.Exists(Path.Combine(root, ".xengine", "ipc.enabled")),
            null, before, target, changed ? document.ToJsonString(JsonOptions) : "");
    }

    private static void CopyDirectory(string sourceDir, string destDir)
    {
        if (new DirectoryInfo(destDir).LinkTarget != null) throw new IOException($"Refusing linked directory: {destDir}");
        Directory.CreateDirectory(destDir);
        foreach (string file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.TopDirectoryOnly))
        {
            string target = Path.Combine(destDir, Path.GetFileName(file));
            if (!File.Exists(target)) File.Copy(file, target);
        }
        foreach (string sub in Directory.EnumerateDirectories(sourceDir))
        {
            CopyDirectory(sub, Path.Combine(destDir, Path.GetFileName(sub)));
        }
    }
}
