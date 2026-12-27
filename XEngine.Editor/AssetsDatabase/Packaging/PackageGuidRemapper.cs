// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;

using XEngine.Echo;
using XEngine.Editor.Utils;

namespace XEngine.Editor.Packaging;

/// <summary>
/// Deterministic, collision-free GUID remapping table built for <see cref="PackageConflictResolution.ImportAsCopy"/>
/// and <see cref="PackageConflictResolution.OverwriteKeepTargetGuid"/> imports.
/// </summary>
public sealed class PackageGuidRemapTable
{
    private readonly Dictionary<Guid, Guid> _map;

    public IReadOnlyDictionary<Guid, Guid> Mappings => _map;
    public int Count => _map.Count;
    public bool IsEmpty => _map.Count == 0;

    internal PackageGuidRemapTable(Dictionary<Guid, Guid> map) => _map = map;

    public bool TryMap(Guid oldGuid, out Guid newGuid) => _map.TryGetValue(oldGuid, out newGuid);

    public Guid MapOrKeep(Guid guid) => _map.TryGetValue(guid, out Guid mapped) ? mapped : guid;
}

/// <summary>
/// Mints collision-free replacement GUIDs for copied/remapped package entries (including deterministic
/// sub-asset GUIDs via <see cref="AssetEntry.DeriveSubAssetGuid"/>) and rewrites staged <c>.meta</c>
/// and native Echo text assets so all internal package cross-references stay intact while external
/// references (engine built-ins, UPM packages, unchanged project assets) remain untouched.
/// </summary>
public static class PackageGuidRemapper
{
    private static readonly HashSet<string> s_echoAssetExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".prefab", ".scene", ".mat", ".asset", ".controller", ".overridecontroller",
        ".anim", ".motion", ".mask", ".avatar", ".transition", ".transitionlibrary",
        ".timeline", ".pipeline", ".renderer", ".volumeprofile", ".postprofile",
        ".shadergraph", ".vfx", ".nodeplay", ".buildprofile", ".navmesh",
        ".physicmaterial", ".physicmaterial2d", ".spriteatlas", ".preset"
    };

    /// <summary>
    /// Builds a remap table for all items in <paramref name="plan"/> whose resolution requires
    /// GUID remapping (<see cref="PackageConflictResolution.ImportAsCopy"/> or
    /// <see cref="PackageConflictResolution.OverwriteKeepTargetGuid"/>).
    /// </summary>
    public static PackageGuidRemapTable BuildRemapTable(PackageImportPlan plan, EditorAssetBackend? db)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var occupied = new HashSet<Guid>();
        if (db != null)
        {
            foreach (AssetEntry existing in db.GetAllEntries())
            {
                occupied.Add(existing.Guid);
                if (existing.SubAssets != null)
                {
                    for (int s = 0; s < existing.SubAssets.Length; s++)
                        occupied.Add(existing.SubAssets[s].Guid);
                }
            }
        }

        // Also reserve all source GUIDs from the package itself so new GUIDs cannot alias any source.
        for (int i = 0; i < plan.Items.Count; i++)
        {
            var entry = plan.Items[i].Entry;
            if (EditorUtils.TryParseNonEmptyGuid(entry.Guid, out Guid srcGuid))
                occupied.Add(srcGuid);
            for (int s = 0; s < entry.SubAssets.Count; s++)
                if (EditorUtils.TryParseNonEmptyGuid(entry.SubAssets[s].Guid, out Guid subGuid))
                    occupied.Add(subGuid);
        }

        var map = new Dictionary<Guid, Guid>();

        Guid MintUniqueGuid()
        {
            Guid candidate;
            do { candidate = Guid.NewGuid(); }
            while (candidate == Guid.Empty || !occupied.Add(candidate));
            return candidate;
        }

        for (int i = 0; i < plan.Items.Count; i++)
        {
            var item = plan.Items[i];
            if (!item.Enabled) continue;
            if (!EditorUtils.TryParseNonEmptyGuid(item.Entry.Guid, out Guid oldMainGuid)) continue;

            if (item.Resolution == PackageConflictResolution.ImportAsCopy)
            {
                Guid newMainGuid = MintUniqueGuid();
                map[oldMainGuid] = newMainGuid;

                for (int s = 0; s < item.Entry.SubAssets.Count; s++)
                {
                    var sub = item.Entry.SubAssets[s];
                    if (!EditorUtils.TryParseNonEmptyGuid(sub.Guid, out Guid oldSubGuid)) continue;

                    Guid newSubGuid = !string.IsNullOrWhiteSpace(sub.StableSourceId)
                        ? AssetEntry.DeriveSubAssetGuid(newMainGuid, sub.StableSourceId)
                        : MintUniqueGuid();
                    occupied.Add(newSubGuid);
                    map[oldSubGuid] = newSubGuid;
                }
            }
            else if (item.Resolution == PackageConflictResolution.OverwriteKeepTargetGuid
                && item.ExistingGuidAtTargetPath is { } targetGuid
                && targetGuid != Guid.Empty
                && targetGuid != oldMainGuid)
            {
                map[oldMainGuid] = targetGuid;
                for (int s = 0; s < item.Entry.SubAssets.Count; s++)
                {
                    var sub = item.Entry.SubAssets[s];
                    if (!EditorUtils.TryParseNonEmptyGuid(sub.Guid, out Guid oldSubGuid)) continue;
                    if (!string.IsNullOrWhiteSpace(sub.StableSourceId))
                        map[oldSubGuid] = AssetEntry.DeriveSubAssetGuid(targetGuid, sub.StableSourceId);
                }
            }
        }

        return new PackageGuidRemapTable(map);
    }

    /// <summary>Rewrites the staged <c>.meta</c> Echo file in place using <paramref name="table"/>.</summary>
    public static bool RewriteStagedMeta(string stagedMetaPath, PackageGuidRemapTable table)
    {
        if (table.IsEmpty || string.IsNullOrEmpty(stagedMetaPath) || !File.Exists(stagedMetaPath))
            return false;

        string text = File.ReadAllText(stagedMetaPath);
        EchoObject root = EchoObject.ReadFromString(text);
        if (root.TagType != EchoType.Compound) return false;

        bool changed = false;
        if (root.TryGet("guid", out EchoObject? guidTag))
            changed |= TryRewriteGuidTag(guidTag, table);

        if (root.TryGet("settings", out EchoObject? settingsTag) && settingsTag.TagType == EchoType.Compound)
            changed |= RewriteEchoNode(settingsTag, table, skipGameObjectIdentifier: false);

        if (changed)
            File.WriteAllText(stagedMetaPath, root.WriteToString());
        return changed;
    }

    /// <summary>
    /// Rewrites GUID references inside a staged native Echo text asset (e.g. .prefab, .scene, .mat, .asset, .controller).
    /// Skips GameObject local <c>Identifier</c> fields and leaves external GUIDs untouched.
    /// </summary>
    public static bool RewriteStagedEchoAsset(string stagedAssetPath, string logicalAssetPath, PackageGuidRemapTable table)
    {
        if (table.IsEmpty || string.IsNullOrEmpty(stagedAssetPath) || !File.Exists(stagedAssetPath))
            return false;

        string ext = Path.GetExtension(logicalAssetPath);
        if (!s_echoAssetExtensions.Contains(ext))
            return false;

        string text = File.ReadAllText(stagedAssetPath);
        EchoObject root;
        try { root = EchoObject.ReadFromString(text); }
        catch { return false; }

        bool changed = RewriteEchoNode(root, table, skipGameObjectIdentifier: true);
        if (changed)
            File.WriteAllText(stagedAssetPath, root.WriteToString());
        return changed;
    }

    private static bool RewriteEchoNode(EchoObject node, PackageGuidRemapTable table, bool skipGameObjectIdentifier)
    {
        if (node == null) return false;

        if (node.TagType == EchoType.String)
            return TryRewriteGuidTag(node, table);

        if (node.TagType == EchoType.List && node.List != null)
        {
            bool listChanged = false;
            for (int i = 0; i < node.List.Count; i++)
                listChanged |= RewriteEchoNode(node.List[i], table, skipGameObjectIdentifier);
            return listChanged;
        }

        if (node.TagType != EchoType.Compound)
            return false;

        // Compact Echo Guid wrapper: { "$t": "g", "$v": "<guid>" }
        if (node.Tags.Count == 2
            && node.TryGet("$t", out EchoObject? tTag) && tTag.TagType == EchoType.String && tTag.StringValue == "g"
            && node.TryGet("$v", out EchoObject? vTag))
        {
            return TryRewriteGuidTag(vTag, table);
        }

        bool changed = false;
        List<(string OldKey, string NewKey)>? keysToRename = null;

        foreach (var pair in node.Tags)
        {
            // Never rewrite GameObject scene-local Identifiers.
            if (skipGameObjectIdentifier && string.Equals(pair.Key, "Identifier", StringComparison.Ordinal))
                continue;

            // Remap GUID dictionary keys (e.g. materialRemaps).
            if (Guid.TryParse(pair.Key, out Guid keyGuid) && table.TryMap(keyGuid, out Guid newKeyGuid))
            {
                string formatted = newKeyGuid.ToString(pair.Key.Length == 32 ? "N" : "D");
                keysToRename ??= new List<(string, string)>();
                keysToRename.Add((pair.Key, formatted));
            }

            changed |= RewriteEchoNode(pair.Value, table, skipGameObjectIdentifier);
        }

        if (keysToRename != null)
        {
            for (int i = 0; i < keysToRename.Count; i++)
            {
                node.Rename(keysToRename[i].OldKey, keysToRename[i].NewKey);
                changed = true;
            }
        }

        return changed;
    }

    private static bool TryRewriteGuidTag(EchoObject tag, PackageGuidRemapTable table)
    {
        if (tag == null) return false;

        if (tag.TagType == EchoType.Compound
            && tag.Tags.Count == 2
            && tag.TryGet("$t", out EchoObject? tTag) && tTag.TagType == EchoType.String && tTag.StringValue == "g"
            && tag.TryGet("$v", out EchoObject? vTag))
        {
            tag = vTag;
        }

        if (tag.TagType != EchoType.String || string.IsNullOrEmpty(tag.StringValue))
            return false;

        // Quick length gate before Guid.TryParse (D=36, N=32, B/P=38).
        int len = tag.StringValue.Length;
        if (len is not (32 or 36 or 38))
            return false;

        if (!Guid.TryParse(tag.StringValue, out Guid parsed) || parsed == Guid.Empty)
            return false;

        if (!table.TryMap(parsed, out Guid mapped))
            return false;

        tag.StringValue = mapped.ToString(len == 32 ? "N" : "D");
        return true;
    }
}
