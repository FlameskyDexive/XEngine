using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using XEngine.Ai.Protocol;
using XEngine.Data.Provenance;
using XEngine.Echo;
using ChangeProvenance = XEngine.Data.Provenance.ChangeProvenance;

namespace XEngine.Ai.Host;

/// <summary>Result of inspecting a <c>ProjectSettings/*.yaml</c> file offline.</summary>
public sealed record ProjectSettingDetail(
    string SettingName,
    string RelativePath,
    string TypeName,
    IReadOnlyList<AssetFieldEntry> Fields,
    string ContentHash);

/// <summary>
/// Offline inspection and journaled patching of XEngine <c>ProjectSettings/*.yaml</c> files
/// (Echo YAML format: Tags &amp; Layers, Physics, Time, Build, Player, Graphics, Audio, Quality, ...).
/// </summary>
public sealed class ProjectSettingsService
{
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["tags"] = "Tags & Layers.yaml",
        ["layers"] = "Tags & Layers.yaml",
        ["tagsandlayers"] = "Tags & Layers.yaml",
        ["tags & layers"] = "Tags & Layers.yaml",
        ["physics"] = "Physics.yaml",
        ["time"] = "Time.yaml",
        ["build"] = "Build.yaml",
        ["player"] = "Player.yaml",
        ["graphics"] = "Graphics.yaml",
        ["audio"] = "Audio.yaml",
        ["quality"] = "Quality.yaml",
        ["editor"] = "Editor.yaml",
        ["general"] = "General.yaml",
        ["assets"] = "Assets.yaml",
        ["assetbundles"] = "AssetBundles.yaml",
        ["packages"] = "Packages.yaml",
    };

    private readonly ChangeJournal _journal;

    public ProjectSettingsService(ChangeJournal journal) => _journal = journal;

    public static string ResolveSettingFile(string projectRoot, string settingName, out string relativePath)
    {
        if (string.IsNullOrWhiteSpace(settingName))
            throw new ArgumentException("Setting name is required (e.g. physics, graphics, tags, time, build, player).");

        string trimmed = settingName.Trim();
        string fileName = Aliases.TryGetValue(trimmed, out string? mapped)
            ? mapped
            : (trimmed.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) ? trimmed : trimmed + ".yaml");

        // Reject path traversal outside ProjectSettings/.
        if (fileName.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(fileName))
            throw new ArgumentException($"Invalid setting name: '{settingName}'.");

        string settingsRoot = Path.GetFullPath(Path.Combine(projectRoot, "ProjectSettings"));
        string full = Path.GetFullPath(Path.Combine(settingsRoot, fileName));
        if (!full.StartsWith(settingsRoot, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Setting path escapes ProjectSettings/: '{settingName}'.");

        relativePath = $"ProjectSettings/{fileName}";
        return full;
    }

    public static ProjectSettingDetail Inspect(string projectRoot, string settingName)
    {
        string abs = ResolveSettingFile(projectRoot, settingName, out string rel);
        if (!File.Exists(abs))
            throw new FileNotFoundException($"Project setting file not found: {rel}");

        EchoObject root = EchoObject.ReadFromYaml(File.ReadAllText(abs));
        string typeName = root.TryGet("$type", out EchoObject? t) && t!.TagType == EchoType.String ? t.StringValue : "";
        var fields = new List<AssetFieldEntry>();
        Flatten(root, "", fields, maxDepth: 4);

        return new ProjectSettingDetail(
            Path.GetFileNameWithoutExtension(rel),
            rel,
            typeName,
            fields,
            ProvenancedDelta.ContentHash(root));
    }

    public async Task<SceneWriteResult> PatchAsync(
        string projectRoot,
        string settingName,
        IReadOnlyList<SceneFieldPatch> patches,
        ChangeProvenance provenance,
        bool dryRun,
        string? expectedBeforeHash = null,
        CancellationToken cancellationToken = default)
    {
        string abs = ResolveSettingFile(projectRoot, settingName, out string rel);
        if (!File.Exists(abs))
            throw new FileNotFoundException($"Project setting file not found: {rel}");

        if (!dryRun
            && !string.IsNullOrEmpty(provenance.IdempotencyKey)
            && _journal.FindExisting(provenance.IdempotencyKey, provenance.Source) is { } existing)
        {
            return new SceneWriteResult(existing.ChangeId, rel, existing.BeforeHash, existing.AfterHash,
                false, "Replayed (idempotent).");
        }

        EchoObject before = EchoObject.ReadFromYaml(File.ReadAllText(abs));
        string beforeHash = ProvenancedDelta.ContentHash(before);
        if (!string.IsNullOrEmpty(expectedBeforeHash)
            && !string.Equals(beforeHash, expectedBeforeHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"conflict: expectedBeforeHash '{expectedBeforeHash}' does not match current '{beforeHash}'.");
        }

        EchoObject after = before.Clone();
        foreach (SceneFieldPatch patch in patches)
            EchoFacade.SetPathValue(after, patch.Path, patch.Value);

        string afterHash = ProvenancedDelta.ContentHash(after);
        if (beforeHash == afterHash)
            return new SceneWriteResult("", rel, beforeHash, afterHash, dryRun, "No change.");

        EchoObject delta = ProvenancedDelta.Create(before, after, provenance);
        string changeId = ProvenancedDelta.GetChangeId(delta) ?? Guid.NewGuid().ToString("N");
        if (!dryRun)
        {
            string tmp = abs + ".tmp";
            File.WriteAllText(tmp, after.WriteToYaml());
            File.Move(tmp, abs, overwrite: true);
            await _journal.AppendAsync(rel, delta, provenance, beforeHash, afterHash, cancellationToken);
        }

        return new SceneWriteResult(changeId, rel, beforeHash, afterHash, dryRun,
            $"Patched {patches.Count} field(s) in {rel}.");
    }

    /// <summary>Mutates a ProjectSettings Echo tree directly with a caller callback (journaled).</summary>
    public async Task<SceneWriteResult> MutateAsync(
        string projectRoot,
        string settingName,
        Func<EchoObject> defaultFactory,
        Action<EchoObject> mutator,
        string summary,
        ChangeProvenance provenance,
        bool dryRun,
        CancellationToken cancellationToken = default)
    {
        string abs = ResolveSettingFile(projectRoot, settingName, out string rel);
        EchoObject before = File.Exists(abs)
            ? EchoObject.ReadFromYaml(File.ReadAllText(abs))
            : defaultFactory();
        string beforeHash = ProvenancedDelta.ContentHash(before);

        EchoObject after = before.Clone();
        mutator(after);
        string afterHash = ProvenancedDelta.ContentHash(after);

        if (File.Exists(abs) && beforeHash == afterHash)
            return new SceneWriteResult("", rel, beforeHash, afterHash, dryRun, "No change.");

        EchoObject delta = ProvenancedDelta.Create(before, after, provenance);
        string changeId = ProvenancedDelta.GetChangeId(delta) ?? Guid.NewGuid().ToString("N");
        if (!dryRun)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(abs)!);
            string tmp = abs + ".tmp";
            File.WriteAllText(tmp, after.WriteToYaml());
            File.Move(tmp, abs, overwrite: true);
            await _journal.AppendAsync(rel, delta, provenance, beforeHash, afterHash, cancellationToken);
        }

        return new SceneWriteResult(changeId, rel, beforeHash, afterHash, dryRun, summary);
    }

    private static void Flatten(EchoObject node, string prefix, List<AssetFieldEntry> fields, int maxDepth, int depth = 0)
    {
        if (depth > maxDepth) return;
        foreach (string key in node.GetNames())
        {
            if (key is "$id" or "$type") continue;
            if (!node.TryGet(key, out EchoObject? child) || child is null) continue;
            string path = string.IsNullOrEmpty(prefix) ? key : $"{prefix}/{key}";
            if (child.TagType == EchoType.Compound)
                Flatten(child, path, fields, maxDepth, depth + 1);
            else if (child.TagType == EchoType.List)
                fields.Add(new AssetFieldEntry(path, "List", $"[{child.List.Count} items]"));
            else
                fields.Add(new AssetFieldEntry(path, child.TagType.ToString(), FormatLeaf(child)));
        }
    }

    private static string FormatLeaf(EchoObject leaf) => leaf.TagType switch
    {
        EchoType.Bool => leaf.BoolValue ? "true" : "false",
        EchoType.Int => leaf.IntValue.ToString(System.Globalization.CultureInfo.InvariantCulture),
        EchoType.Long => leaf.LongValue.ToString(System.Globalization.CultureInfo.InvariantCulture),
        EchoType.Float => leaf.FloatValue.ToString(System.Globalization.CultureInfo.InvariantCulture),
        EchoType.Double => leaf.DoubleValue.ToString(System.Globalization.CultureInfo.InvariantCulture),
        EchoType.String => leaf.StringValue,
        _ => leaf.WriteToString(),
    };
}
