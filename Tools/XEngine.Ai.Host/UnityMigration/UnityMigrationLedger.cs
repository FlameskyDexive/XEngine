using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using XEngine.Ai.Protocol;
using XEngine.UnityImporter.Editor;

namespace XEngine.Ai.Host.UnityMigration;

/// <summary>
/// Shared storage and helper utilities for <c>.xengine/migration/</c> state ledgers, Unity
/// <c>.meta</c> GUID reading, glob filtering, and legacy FBX header detection.
/// </summary>
internal static partial class UnityMigrationLedger
{
    public const string MigrationDirName = "migration";
    public const string GuidMapFileName = "unity-guid-map.json";
    public const string AnimEventsFileName = "unity-anim-events.json";
    public const string PlanFileName = "plan.json";
    public const string PackageMapFileName = "package-map.json";
    public const string ShaderMapDraftFileName = "shader-map.draft.json";
    public const string UnmappedShadersFileName = "unmapped-shaders.json";
    public const string PipelineReportFileName = "pipeline-report.json";
    public const string ModelPrefabRecipesFileName = "model-prefab-recipes.json";
    public const string SceneScriptBindingsFileName = "scene-script-bindings.json";
    public const string ScriptableObjectsFileName = "scriptable-objects.json";
    public const string VerifyReportFileName = "verify-report.json";

    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    [GeneratedRegex(@"^guid:\s*([0-9a-fA-F]{32})", RegexOptions.Multiline)]
    private static partial Regex UnityGuidRegex();

    public static string EnsureMigrationDir(string projectRoot)
    {
        string dir = Path.Combine(projectRoot, ".xengine", MigrationDirName);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string MigrationFilePath(string projectRoot, string fileName) =>
        Path.Combine(projectRoot, ".xengine", MigrationDirName, fileName);

    /// <summary>Validates that <paramref name="unityProjectRoot"/> is an opened Unity project (has Assets/).</summary>
    public static string RequireUnityProjectRoot(string unityProjectRoot)
    {
        if (string.IsNullOrWhiteSpace(unityProjectRoot))
            throw new ArgumentException("--unity-project is required.");
        string full = Path.GetFullPath(unityProjectRoot);
        if (!Directory.Exists(full))
            throw new DirectoryNotFoundException($"Unity project directory not found: '{full}'.");
        string assetsDir = Path.Combine(full, "Assets");
        if (!Directory.Exists(assetsDir))
            throw new ArgumentException($"'{full}' does not look like an opened Unity project (missing Assets/ folder).");
        return full;
    }

    /// <summary>Reads the 32-hex GUID from line 2 of a Unity <c>.meta</c> file, or null if absent.</summary>
    public static string? ReadUnityMetaGuid(string metaPath)
    {
        if (!File.Exists(metaPath)) return null;
        try
        {
            using var stream = new FileStream(metaPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            byte[] buffer = new byte[512];
            int read = stream.Read(buffer, 0, buffer.Length);
            string head = Encoding.ASCII.GetString(buffer, 0, read);
            Match m = UnityGuidRegex().Match(head);
            return m.Success ? m.Groups[1].Value.ToLowerInvariant() : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Builds a Unity-GUID → source-Assets-relative-path index by scanning all <c>.meta</c> files.</summary>
    public static Dictionary<string, string> IndexUnitySourceGuids(string unityAssetsRoot)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(unityAssetsRoot)) return map;

        foreach (string meta in Directory.EnumerateFiles(unityAssetsRoot, "*.meta", SearchOption.AllDirectories))
        {
            string? guid = ReadUnityMetaGuid(meta);
            if (guid is null) continue;
            string assetPath = meta[..^".meta".Length];
            if (!File.Exists(assetPath) && !Directory.Exists(assetPath)) continue;
            string rel = Path.GetRelativePath(unityAssetsRoot, assetPath).Replace('\\', '/');
            map[guid] = rel;
        }
        return map;
    }

    public static Dictionary<string, UnityGuidMapEntry> LoadGuidMap(string projectRoot)
    {
        string path = MigrationFilePath(projectRoot, GuidMapFileName);
        if (!File.Exists(path))
            return new Dictionary<string, UnityGuidMapEntry>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var dict = JsonSerializer.Deserialize<Dictionary<string, UnityGuidMapEntry>>(
                File.ReadAllText(path), JsonOptions);
            return dict is not null
                ? new Dictionary<string, UnityGuidMapEntry>(dict, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, UnityGuidMapEntry>(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, UnityGuidMapEntry>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public static void SaveGuidMap(string projectRoot, Dictionary<string, UnityGuidMapEntry> map)
    {
        EnsureMigrationDir(projectRoot);
        string path = MigrationFilePath(projectRoot, GuidMapFileName);
        WriteJsonAtomic(path, map);
    }

    public static void WriteJsonAtomic(string path, object payload)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(payload, JsonOptions));
        File.Move(tmp, path, overwrite: true);
    }

    public static string NormalizeRelPath(string path) => path.Replace('\\', '/').TrimStart('/');

    /// <summary>Matches a relative path against optional comma-separated include/exclude wildcard globs.</summary>
    public static bool MatchesFilters(string relPath, string? includeGlobs, string? excludeGlobs)
    {
        string norm = NormalizeRelPath(relPath);
        if (!string.IsNullOrWhiteSpace(includeGlobs))
        {
            bool matched = false;
            foreach (string pattern in SplitGlobs(includeGlobs))
            {
                if (GlobMatches(norm, pattern)) { matched = true; break; }
            }
            if (!matched) return false;
        }

        if (!string.IsNullOrWhiteSpace(excludeGlobs))
        {
            foreach (string pattern in SplitGlobs(excludeGlobs))
            {
                if (GlobMatches(norm, pattern)) return false;
            }
        }

        return true;
    }

    public static string ApplyPathMap(string sourceRelPath, IReadOnlyDictionary<string, string>? pathMap)
    {
        string norm = NormalizeRelPath(sourceRelPath);
        if (pathMap is null || pathMap.Count == 0) return norm;
        foreach (KeyValuePair<string, string> kv in pathMap)
        {
            string from = NormalizeRelPath(kv.Key).TrimEnd('/');
            string to = NormalizeRelPath(kv.Value).TrimEnd('/');
            if (string.Equals(norm, from, StringComparison.OrdinalIgnoreCase))
                return to;
            if (norm.StartsWith(from + "/", StringComparison.OrdinalIgnoreCase))
                return to + norm[from.Length..];
        }
        return norm;
    }

    public static Dictionary<string, string>? ParsePathMapJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        string content = json.Trim().StartsWith('@') && File.Exists(json.Trim()[1..])
            ? File.ReadAllText(json.Trim()[1..])
            : json;
        return JsonSerializer.Deserialize<Dictionary<string, string>>(content, JsonOptions);
    }

    /// <summary>Detects legacy FBX files (binary version &lt; 7100 or ASCII version 6xxx) that Clay rejects.</summary>
    public static UnityLegacyFbxEntry? DetectLegacyFbx(string absolutePath, string relPath)
    {
        try
        {
            using var fs = new FileStream(absolutePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            byte[] header = new byte[Math.Min(4096, fs.Length)];
            int read = fs.Read(header, 0, header.Length);
            if (read >= 27)
            {
                // Binary FBX magic: "Kaydara FBX Binary  \0\x1a\0" (23 bytes) + uint32 little-endian version.
                string magic = Encoding.ASCII.GetString(header, 0, 20);
                if (magic == "Kaydara FBX Binary  ")
                {
                    int version = BitConverter.ToInt32(header, 23);
                    if (version < 7100)
                    {
                        return new UnityLegacyFbxEntry(
                            relPath, "binary", version,
                            "Re-export or upgrade to binary FBX 7400 (or glTF/GLB) before importing into XEngine.");
                    }
                    return null;
                }
            }

            // ASCII FBX: inspect header for FBXVersion.
            string text = Encoding.ASCII.GetString(header, 0, read);
            Match m = Regex.Match(text, @"FBXVersion:\s*(\d+)");
            if (m.Success && int.TryParse(m.Groups[1].Value, out int asciiVer))
            {
                if (asciiVer < 7100)
                {
                    return new UnityLegacyFbxEntry(
                        relPath, "ascii", asciiVer,
                        "ASCII legacy FBX detected; convert to binary FBX 7400 or glTF/GLB.");
                }
            }
            return null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Collects all 32-hex <c>guid</c> references inside a parsed Unity YAML node tree.</summary>
    public static void CollectUnityGuids(UnityYamlNode? node, HashSet<string> sink)
    {
        if (node is null) return;
        if (node.Map is not null)
        {
            if (node.Map.TryGetValue("guid", out UnityYamlNode? g)
                && g.Scalar is { Length: 32 } hex
                && IsHex32(hex))
            {
                sink.Add(hex.ToLowerInvariant());
            }
            foreach (UnityYamlNode child in node.Map.Values)
                CollectUnityGuids(child, sink);
        }
        else if (node.List is not null)
        {
            foreach (UnityYamlNode item in node.List)
                CollectUnityGuids(item, sink);
        }
    }

    public static bool IsHex32(string s)
    {
        if (s.Length != 32) return false;
        for (int i = 0; i < 32; i++)
        {
            char c = s[i];
            bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!ok) return false;
        }
        return true;
    }

    private static IEnumerable<string> SplitGlobs(string raw) =>
        raw.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static bool GlobMatches(string path, string glob)
    {
        string pattern = "^" + Regex.Escape(NormalizeRelPath(glob))
            .Replace(@"\*\*", ".*")
            .Replace(@"\*", "[^/]*")
            .Replace(@"\?", ".") + "$";
        return Regex.IsMatch(path, pattern, RegexOptions.IgnoreCase);
    }
}
