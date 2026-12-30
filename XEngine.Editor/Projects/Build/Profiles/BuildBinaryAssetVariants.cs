// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

using XEngine.Echo;
using XEngine.Editor.Projects;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Build.Profiles;

/// <summary>
/// Sparse replacements for project .bytes files, e.g. precomputed geometry for a
/// lower memory budget. Preserve the GUID, Resources address and bundle assignment.
/// Read variants at packaging time so they never contaminate the editor cache.
/// </summary>
internal static class BuildBinaryAssetVariants
{
    internal static void Merge(Project project, BuildProfile? profile,
        IReadOnlyCollection<Guid> assets, Dictionary<Guid, byte[]> overrides, BuildProgress? progress)
    {
        if (profile?.AssetImportOverrides is not { Enabled: true } settings ||
            string.IsNullOrWhiteSpace(settings.BinaryVariant)) return;

        MergeNamed(project, settings.BinaryVariant, assets, overrides, progress);
    }

    internal static void MergeNamed(Project project, string variantName,
        IReadOnlyCollection<Guid> assets, Dictionary<Guid, byte[]> overrides, BuildProgress? progress)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(variantName);
        string name = variantName.Trim();
        foreach (char c in name)
            if (!char.IsLetterOrDigit(c) && c != '_' && c != '-')
                throw new InvalidOperationException($"Invalid binary asset variant '{name}'. Use a folder name, not a path.");

        string root = Path.Combine(project.RootPath, "BuildVariants", name);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Missing binary asset variant: {root}");

        var database = EditorAssetBackend.Instance ?? throw new InvalidOperationException("Asset database not initialized.");
        int count = 0;
        long bytes = 0;
        foreach (Guid guid in assets)
        {
            AssetEntry? entry = database.GetEntry(guid);
            if (entry == null || !entry.Path.EndsWith(".bytes", StringComparison.OrdinalIgnoreCase)) continue;
            if (entry.Path.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase)) continue;
            string variant = Path.GetFullPath(Path.Combine(root, entry.Path));
            if (!variant.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                !File.Exists(variant)) continue;
            if (entry.MainAssetType != typeof(TextAsset))
                throw new InvalidDataException($"Binary variant targets a non-TextAsset: {entry.Path}");

            var data = File.ReadAllBytes(variant);
            overrides.Add(guid, Serialize(data, Path.GetFileNameWithoutExtension(entry.Path)));
            bytes += data.Length;
            count++;
        }

        progress?.Log($"[BuildVariants] {name}: {count} binary assets, {bytes} bytes.");
    }

    internal static byte[] Serialize(byte[] data, string name)
    {
        using var asset = new TextAsset(data, name);
        using var output = new MemoryStream();
        using (var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true))
            Serializer.Serialize(typeof(object), asset).WriteToBinary(writer);
        return output.ToArray();
    }
}
