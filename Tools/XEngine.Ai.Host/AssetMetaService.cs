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

/// <summary>One flattened setting/field entry with its Echo tag type and human-readable value.</summary>
public sealed record AssetFieldEntry(string Path, string Type, string Value);

/// <summary>Result of inspecting an asset's <c>.meta</c> sidecar offline.</summary>
public sealed record AssetMetaDetail(
    string AssetPath,
    string MetaPath,
    string Guid,
    string Importer,
    int ImporterVersion,
    IReadOnlyList<AssetFieldEntry> Settings,
    string ContentHash);

/// <summary>
/// Offline inspection and journaled patching of an asset's <c>.meta</c> sidecar settings
/// (<c>unitScale</c>, <c>animationType</c>, <c>sRGB</c>, <c>textureType</c>, <c>wrapMode</c>, etc.).
/// </summary>
public sealed class AssetMetaService
{
    private readonly ChangeJournal _journal;

    public AssetMetaService(ChangeJournal journal) => _journal = journal;

    public static AssetMetaDetail Inspect(string assetAbsolutePath, string targetAsset)
    {
        string metaPath = assetAbsolutePath.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)
            ? assetAbsolutePath
            : assetAbsolutePath + ".meta";
        if (!File.Exists(metaPath))
            throw new FileNotFoundException($"Meta sidecar not found for '{targetAsset}': {metaPath}");

        EchoObject root = EchoObject.ReadFromString(File.ReadAllText(metaPath));
        string guid = root.TryGet("guid", out EchoObject? g) && g!.TagType == EchoType.String ? g.StringValue : "";
        string importer = root.TryGet("importer", out EchoObject? imp) && imp!.TagType == EchoType.String ? imp.StringValue : "";
        int version = root.TryGet("importerVersion", out EchoObject? v) && v!.TagType == EchoType.Int ? v.IntValue : 1;

        var fields = new List<AssetFieldEntry>();
        if (root.TryGet("settings", out EchoObject? settings) && settings!.TagType == EchoType.Compound)
            FlattenCompound(settings, "", fields);

        return new AssetMetaDetail(
            targetAsset,
            metaPath,
            guid,
            importer,
            version,
            fields,
            ProvenancedDelta.ContentHash(root));
    }

    public async Task<SceneWriteResult> PatchAsync(
        string assetAbsolutePath,
        string targetAsset,
        IReadOnlyList<SceneFieldPatch> patches,
        ChangeProvenance provenance,
        bool dryRun,
        string? expectedBeforeHash = null,
        CancellationToken cancellationToken = default)
    {
        string metaPath = assetAbsolutePath.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)
            ? assetAbsolutePath
            : assetAbsolutePath + ".meta";
        if (!File.Exists(metaPath))
            throw new FileNotFoundException($"Meta sidecar not found for '{targetAsset}': {metaPath}");

        if (!dryRun
            && !string.IsNullOrEmpty(provenance.IdempotencyKey)
            && _journal.FindExisting(provenance.IdempotencyKey, provenance.Source) is { } existing)
        {
            return new SceneWriteResult(existing.ChangeId, targetAsset, existing.BeforeHash, existing.AfterHash,
                false, "Replayed (idempotent).");
        }

        EchoObject before = EchoObject.ReadFromString(File.ReadAllText(metaPath));
        string beforeHash = ProvenancedDelta.ContentHash(before);
        if (!string.IsNullOrEmpty(expectedBeforeHash)
            && !string.Equals(beforeHash, expectedBeforeHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"conflict: expectedBeforeHash '{expectedBeforeHash}' does not match current '{beforeHash}'.");
        }

        EchoObject after = before.Clone();
        if (!after.TryGet("settings", out EchoObject? settings) || settings!.TagType != EchoType.Compound)
        {
            settings = EchoObject.NewCompound();
            after["settings"] = settings;
        }

        foreach (SceneFieldPatch patch in patches)
        {
            string rawPath = patch.Path.Trim().TrimStart('/');
            if (rawPath.StartsWith("settings/", StringComparison.Ordinal))
            {
                EchoFacade.SetPathValue(after, rawPath, patch.Value);
            }
            else if (rawPath is "importer" or "importerVersion")
            {
                EchoFacade.SetPathValue(after, rawPath, patch.Value);
            }
            else if (string.Equals(rawPath, "guid", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Patching 'guid' directly is refused to preserve asset identity.");
            }
            else
            {
                SetSettingPath(settings, rawPath, patch.Value);
            }
        }

        string afterHash = ProvenancedDelta.ContentHash(after);
        if (beforeHash == afterHash)
            return new SceneWriteResult("", targetAsset, beforeHash, afterHash, dryRun, "No change.");

        EchoObject delta = ProvenancedDelta.Create(before, after, provenance);
        string changeId = ProvenancedDelta.GetChangeId(delta) ?? Guid.NewGuid().ToString("N");
        if (!dryRun)
        {
            string tmp = metaPath + ".tmp";
            File.WriteAllText(tmp, after.WriteToString());
            File.Move(tmp, metaPath, overwrite: true);
            await _journal.AppendAsync(targetAsset + ".meta", delta, provenance, beforeHash, afterHash, cancellationToken);
        }

        return new SceneWriteResult(changeId, targetAsset, beforeHash, afterHash, dryRun,
            $"Patched {patches.Count} setting(s) on {targetAsset}.meta.");
    }

    internal static void SetSettingPath(EchoObject container, string path, string rawValue)
    {
        string[] segs = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segs.Length == 0) throw new ArgumentException("Empty patch path.");

        EchoObject cur = container;
        for (int i = 0; i < segs.Length - 1; i++)
        {
            if (!cur.TryGet(segs[i], out EchoObject? next) || next!.TagType != EchoType.Compound)
            {
                next = EchoObject.NewCompound();
                cur[segs[i]] = next;
            }
            cur = next!;
        }

        string leaf = segs[^1];
        if (cur.TryGet(leaf, out EchoObject? existing) && existing is not null)
        {
            EchoFacade.SetPathValue(cur, leaf, rawValue);
            return;
        }

        cur[leaf] = ParseScalar(rawValue);
    }

    private static EchoObject ParseScalar(string raw)
    {
        if (bool.TryParse(raw, out bool b)) return new EchoObject(b);
        if (int.TryParse(raw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int i))
            return new EchoObject(i);
        if (float.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float f))
            return new EchoObject(f);
        return new EchoObject(raw);
    }

    private static void FlattenCompound(EchoObject node, string prefix, List<AssetFieldEntry> fields)
    {
        foreach (string key in node.GetNames())
        {
            if (!node.TryGet(key, out EchoObject? child) || child is null) continue;
            string path = string.IsNullOrEmpty(prefix) ? key : $"{prefix}/{key}";
            if (child.TagType == EchoType.Compound)
                FlattenCompound(child, path, fields);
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
