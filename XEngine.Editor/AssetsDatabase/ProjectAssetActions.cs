using System;
using System.Collections.Generic;
using System.IO;

using XEngine.Echo;
using XEngine.Editor.Importers;
using XEngine.Editor.Projects;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor;

/// <summary>
/// Project-window actions that need to update both an asset file and its importer settings.
/// Keeping extraction here prevents ProjectPanel from owning model-import serialization details.
/// </summary>
internal static class ProjectAssetActions
{
    internal readonly record struct ExtractedMaterial(Guid SourceGuid, Guid ExternalGuid, string Path);

    internal static bool HasExtractableMaterials(EditorAssetBackend db, Guid sourceGuid)
    {
        AssetEntry? entry = db.GetEntry(sourceGuid);
        if (entry?.SubAssets == null) return false;
        for (int i = 0; i < entry.SubAssets.Length; i++)
            if (IsMaterialSubAsset(entry.SubAssets[i])) return true;
        return false;
    }

    /// <summary>
    /// Extracts every embedded Material sub-asset from the selected model files. The generated
    /// assets live next to the model using Unity's stable <c>ModelName_MaterialName.mat</c> naming;
    /// collisions receive a numeric suffix. The source model is remapped to those new GUIDs and
    /// reimported once after all files are written.
    /// </summary>
    internal static List<ExtractedMaterial> ExtractMaterials(EditorAssetBackend db,
        IReadOnlyList<Guid> sourceGuids, string? destinationFolder = null)
    {
        var extracted = new List<ExtractedMaterial>();
        if (sourceGuids == null || sourceGuids.Count == 0) return extracted;

        var seenSources = new HashSet<Guid>();
        for (int sourceIndex = 0; sourceIndex < sourceGuids.Count; sourceIndex++)
        {
            Guid sourceGuid = sourceGuids[sourceIndex];
            if (sourceGuid == Guid.Empty || !seenSources.Add(sourceGuid)) continue;
            AssetEntry? entry = db.GetEntry(sourceGuid);
            if (entry?.SubAssets == null || entry.SubAssets.Length == 0) continue;

            string sourceDir = NormalizePath(Path.GetDirectoryName(entry.Path) ?? "");
            string sourceStem = Path.GetFileNameWithoutExtension(entry.Path);
            string folder = NormalizePath(destinationFolder ?? sourceDir);
            var remaps = new List<(Guid Source, Guid External)>();

            for (int subIndex = 0; subIndex < entry.SubAssets.Length; subIndex++)
            {
                SubAssetEntry sub = entry.SubAssets[subIndex];
                if (!IsMaterialSubAsset(sub)) continue;
                if (AssetDatabase.Get(sub.Guid) is not Material sourceMaterial || sourceMaterial.IsDisposed) continue;

                Material copy = sourceMaterial.Clone();
                copy.Name = string.IsNullOrWhiteSpace(sub.Name) ? $"Material_{subIndex}" : sub.Name;
                string fileName = BuildMaterialFileName(sourceStem, copy.Name);
                string relativePath = NextAvailablePath(db, folder, fileName);
                db.CreateAsset(copy, relativePath);
                if (copy.AssetID == Guid.Empty) continue;

                remaps.Add((sub.Guid, copy.AssetID));
                extracted.Add(new ExtractedMaterial(sub.Guid, copy.AssetID, relativePath));
            }

            if (remaps.Count == 0) continue;
            WriteMaterialRemaps(entry, remaps);
            db.Reimport(entry.Guid);
        }

        return extracted;
    }

    internal static string BuildMaterialFileName(string sourceStem, string materialName)
    {
        string stem = string.IsNullOrWhiteSpace(sourceStem) ? "Model" : sourceStem.Trim();
        string name = string.IsNullOrWhiteSpace(materialName) ? "Material" : materialName.Trim();
        Span<char> buffer = stackalloc char[stem.Length + 1 + name.Length];
        int cursor = 0;
        AppendSafe(buffer, ref cursor, stem);
        buffer[cursor++] = '_';
        AppendSafe(buffer, ref cursor, name);
        return new string(buffer[..cursor]) + ".mat";
    }

    private static void AppendSafe(Span<char> target, ref int cursor, string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            target[cursor++] = char.IsLetterOrDigit(c) || c is '_' or '-' or '.' ? c : '_';
        }
    }

    private static string NextAvailablePath(EditorAssetBackend db, string folder, string fileName)
    {
        string path = JoinPath(folder, fileName);
        int suffix = 1;
        while (db.GetEntry(path) != null || File.Exists(Path.Combine(Project.Current!.AssetsPath, path)))
        {
            string stem = Path.GetFileNameWithoutExtension(fileName);
            path = JoinPath(folder, $"{stem} ({suffix++}).mat");
        }
        return path;
    }

    private static void WriteMaterialRemaps(AssetEntry entry, IReadOnlyList<(Guid Source, Guid External)> remaps)
    {
        if (Project.Current == null) return;
        string absolute = Path.Combine(Project.Current.AssetsPath, entry.Path);
        string metaPath = MetaFile.GetMetaPath(absolute);
        if (!File.Exists(metaPath)) return;

        MetaFileData meta = MetaFile.Read(metaPath);
        EchoObject settings = meta.Settings?.Clone() ?? EchoObject.NewCompound();
        EchoObject materialRemaps = settings.TryGet(ModelMaterialRemapping.SettingsKey, out EchoObject? stored)
            && stored.TagType == EchoType.Compound ? stored.Clone() : EchoObject.NewCompound();
        for (int i = 0; i < remaps.Count; i++)
            materialRemaps[remaps[i].Source.ToString()] = new EchoObject(remaps[i].External.ToString());
        settings[ModelMaterialRemapping.SettingsKey] = materialRemaps;
        meta.Settings = settings;
        MetaFile.Write(metaPath, meta);
    }

    internal static bool IsMaterialSubAsset(SubAssetEntry sub)
        => sub.Type != null && typeof(Material).IsAssignableFrom(sub.Type);

    private static string JoinPath(string folder, string fileName)
        => string.IsNullOrEmpty(folder) ? fileName : $"{folder.TrimEnd('/')}/{fileName}";

    private static string NormalizePath(string path) => path.Replace('\\', '/').Trim('/');
}
