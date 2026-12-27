// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

using XEngine.Echo;
using XEngine.Editor.Projects.Settings;
using XEngine.Runtime.Rendering;

namespace XEngine.Editor.Packaging;

public readonly record struct ExportableSettingsFile(
    string Name,
    string FileName,
    string AbsolutePath,
    PackageSettingsMergeMode DefaultMergeMode);

/// <summary>
/// Allowlist/denylist filter and smart additive merger for <c>ProjectSettings/*.yaml</c> files.
/// Blocks machine/workspace/version-specific files (ProjectVersion.txt, Editor.yaml, Build.yaml,
/// Packages.yaml, AssetBundles.yaml) and merges <c>Tags &amp; Layers.yaml</c> additively by default
/// so importing a package never wipes the target project's existing tags or user layers.
/// </summary>
public static class ProjectSettingsMerger
{
    private static readonly HashSet<string> s_blockedFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "ProjectVersion.txt",
        "Editor.yaml",
        "Build.yaml",
        "Packages.yaml",
        "AssetBundles.yaml"
    };

    private const int FirstUserLayerIndex = 8;

    public static bool IsBlockedSettingsFile(string fileName)
        => string.IsNullOrWhiteSpace(fileName) || s_blockedFileNames.Contains(Path.GetFileName(fileName));

    public static PackageSettingsMergeMode GetDefaultMergeMode(string fileName)
        => string.Equals(Path.GetFileName(fileName), "Tags & Layers.yaml", StringComparison.OrdinalIgnoreCase)
            ? PackageSettingsMergeMode.MergeAdditive
            : PackageSettingsMergeMode.Overwrite;

    /// <summary>Lists all shareable <c>ProjectSettings/*.yaml</c> files present in a project.</summary>
    public static List<ExportableSettingsFile> EnumerateExportableSettings(string projectSettingsPath)
    {
        var results = new List<ExportableSettingsFile>();
        if (string.IsNullOrWhiteSpace(projectSettingsPath) || !Directory.Exists(projectSettingsPath))
            return results;

        foreach (string file in Directory.EnumerateFiles(projectSettingsPath, "*.yaml", SearchOption.TopDirectoryOnly))
        {
            string fileName = Path.GetFileName(file);
            if (IsBlockedSettingsFile(fileName)) continue;
            string name = Path.GetFileNameWithoutExtension(fileName);
            results.Add(new ExportableSettingsFile(name, fileName, file, GetDefaultMergeMode(fileName)));
        }

        results.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return results;
    }

    /// <summary>
    /// Applies one incoming ProjectSettings YAML stream to <paramref name="targetFilePath"/>,
    /// either merging additively (for <c>Tags &amp; Layers.yaml</c>) or writing atomically.
    /// </summary>
    public static void ApplySettingsFile(
        string targetFilePath,
        Stream incomingYamlStream,
        PackageSettingsMergeMode mergeMode,
        IList<string> notes)
    {
        ArgumentNullException.ThrowIfNull(incomingYamlStream);
        ArgumentNullException.ThrowIfNull(notes);

        string fileName = Path.GetFileName(targetFilePath);
        if (IsBlockedSettingsFile(fileName))
        {
            notes.Add($"Skipped blocked workspace settings file '{fileName}'.");
            return;
        }

        string? dir = Path.GetDirectoryName(targetFilePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string incomingYaml;
        using (var sr = new StreamReader(incomingYamlStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true))
            incomingYaml = sr.ReadToEnd();

        if (mergeMode == PackageSettingsMergeMode.MergeAdditive
            && string.Equals(fileName, "Tags & Layers.yaml", StringComparison.OrdinalIgnoreCase)
            && File.Exists(targetFilePath))
        {
            string mergedYaml = MergeTagsAndLayersYaml(File.ReadAllText(targetFilePath), incomingYaml, notes);
            WriteAtomicText(targetFilePath, mergedYaml);
            return;
        }

        WriteAtomicText(targetFilePath, incomingYaml);
        notes.Add($"Imported settings file '{fileName}' ({mergeMode}).");
    }

    internal static string MergeTagsAndLayersYaml(string existingYaml, string incomingYaml, IList<string> notes)
    {
        var existingEcho = EchoObject.ReadFromYaml(existingYaml);
        var incomingEcho = EchoObject.ReadFromYaml(incomingYaml);

        var target = (TagsAndLayersSettings?)Serializer.Deserialize(existingEcho, typeof(TagsAndLayersSettings))
            ?? new TagsAndLayersSettings();
        var incoming = (TagsAndLayersSettings?)Serializer.Deserialize(incomingEcho, typeof(TagsAndLayersSettings))
            ?? new TagsAndLayersSettings();

        // 1. Merge Tags (append any missing tags, preserve target ordering)
        target.Tags ??= new List<string>();
        var existingTags = new HashSet<string>(target.Tags, StringComparer.Ordinal);
        if (incoming.Tags != null)
        {
            for (int i = 0; i < incoming.Tags.Count; i++)
            {
                string tag = incoming.Tags[i];
                if (!string.IsNullOrWhiteSpace(tag) && existingTags.Add(tag))
                {
                    target.Tags.Add(tag);
                    notes.Add($"[Tags & Layers] Added tag '{tag}'.");
                }
            }
        }

        // 2. Merge User Layers (slots 8..31 only; never mutate built-in slots 0..7)
        target.Layers ??= new string[32];
        if (incoming.Layers != null)
        {
            int count = Math.Min(target.Layers.Length, incoming.Layers.Length);
            for (int slot = FirstUserLayerIndex; slot < count; slot++)
            {
                string incLayer = incoming.Layers[slot] ?? "";
                if (string.IsNullOrWhiteSpace(incLayer)) continue;

                string curLayer = target.Layers[slot] ?? "";
                if (string.IsNullOrWhiteSpace(curLayer))
                {
                    target.Layers[slot] = incLayer;
                    notes.Add($"[Tags & Layers] Assigned user layer {slot} = '{incLayer}'.");
                }
                else if (!string.Equals(curLayer, incLayer, StringComparison.Ordinal))
                {
                    notes.Add($"[Tags & Layers] Layer slot {slot} conflict: kept local '{curLayer}' (package had '{incLayer}').");
                }
            }
        }

        // 3. Merge SortingLayers (append any sorting layer name not yet in target)
        target.SortingLayers ??= new List<SortingLayerEntry>();
        var existingSortNames = new HashSet<string>(StringComparer.Ordinal);
        var existingSortIds = new HashSet<int>();
        int maxOrder = -1;
        for (int i = 0; i < target.SortingLayers.Count; i++)
        {
            var sl = target.SortingLayers[i];
            existingSortNames.Add(sl.Name ?? "");
            existingSortIds.Add(sl.Id);
            if (sl.Order > maxOrder) maxOrder = sl.Order;
        }

        if (incoming.SortingLayers != null)
        {
            for (int i = 0; i < incoming.SortingLayers.Count; i++)
            {
                var incSl = incoming.SortingLayers[i];
                if (string.IsNullOrWhiteSpace(incSl.Name) || !existingSortNames.Add(incSl.Name))
                    continue;

                int id = incSl.Id;
                while (id == 0 || !existingSortIds.Add(id))
                    id = unchecked(id * 31 + 17 + existingSortIds.Count);

                maxOrder++;
                target.SortingLayers.Add(new SortingLayerEntry(id, incSl.Name, maxOrder));
                notes.Add($"[Tags & Layers] Added sorting layer '{incSl.Name}'.");
            }
        }

        EchoObject serialized = Serializer.Serialize(target, TypeMode.Auto);
        return serialized.WriteToYaml();
    }

    private static void WriteAtomicText(string targetPath, string content)
    {
        string tmp = targetPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(tmp, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(tmp, targetPath, overwrite: true);
    }
}
