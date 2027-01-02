// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using PaintDotNet.Data.PhotoshopFileType;
using PDNWrapper;
using XEngine.Echo;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.Importers;
using XEngine.Runtime;

namespace XEngine.Editor.TwoD.PsdImporter;

public sealed partial class PsdLayerImporter
{
    private const string LayerIdsKey = "useLayerIds";
    private const string OriginalKeys = "originalLayerKeys";
    private const string PreserveMenu = "Tools/2D/PSD/Preserve Layer IDs";

    private static bool UsesLayerIds(EchoObject? settings)
        => settings?.Get(LayerIdsKey) is { TagType: EchoType.Bool, BoolValue: true };

    private static HashSet<int> DuplicateIds(List<(string Path, BitmapLayer Layer)> layers)
    {
        var ids = new HashSet<int>();
        var duplicate = new HashSet<int>();
        foreach (var (_, layer) in layers)
            if (layer.LayerID > 0 && !ids.Add(layer.LayerID)) duplicate.Add(layer.LayerID);
        return duplicate;
    }

    private static string[] GetLayerKeys(ImportContext ctx, List<(string Path, BitmapLayer Layer)> layers)
    {
        var keys = new string[layers.Count];
        bool persistent = UsesLayerIds(ctx.Settings);
        var duplicate = DuplicateIds(layers);
        var aliases = ctx.Settings?.Get(OriginalKeys);
        var reserved = new HashSet<string>(StringComparer.Ordinal);
        if (aliases != null)
        {
            if (aliases.TagType != EchoType.Compound)
                throw new InvalidDataException("Invalid PSD layer key mapping in .meta.");
            foreach (var pair in aliases.Tags)
                if (pair.Value.TagType != EchoType.String ||
                    !pair.Value.StringValue.StartsWith("layer:", StringComparison.Ordinal) ||
                    !reserved.Add(pair.Value.StringValue))
                    throw new InvalidDataException("Invalid or duplicate original PSD layer key in .meta.");
        }

        int fallbackCount = 0;
        for (int i = 0; i < layers.Count; i++)
        {
            var (path, layer) = layers[i];
            string id = layer.LayerID.ToString(CultureInfo.InvariantCulture);
            if (persistent && layer.LayerID > 0 && !duplicate.Contains(layer.LayerID))
            {
                keys[i] = aliases?.Get(id)?.StringValue ?? "layer-id:" + id;
                continue;
            }
            keys[i] = "layer:" + path;
            if (reserved.Contains(keys[i]) || aliases?.Get(id) != null)
                throw new InvalidDataException($"Layer '{path}' has a missing or duplicate Photoshop ID that " +
                    "conflicts with a preserved Sprite. Restore unique layer IDs before reimporting.");
            if (layer.LayerID <= 0 || duplicate.Contains(layer.LayerID)) fallbackCount++;
        }

        if (fallbackCount > 0)
            Debug.LogWarning($"PSD '{ctx.AbsolutePath}': {fallbackCount} layers have missing or duplicate Photoshop IDs. " +
                "They use path keys. Renaming, moving or reordering same-name layers may change Sprite references.");
        if (!persistent && fallbackCount < layers.Count)
            Debug.LogWarning($"PSD '{ctx.AbsolutePath}' uses legacy path keys. Select the file and run " +
                $"{PreserveMenu} before renaming or moving layers to preserve Sprite references.");
        return keys;
    }

    [MenuItem(PreserveMenu)]
    private static void PreserveSelected()
    {
        try
        {
            var db = EditorAssetBackend.Instance;
            if (Selection.ActiveObject is not ContentItem { IsFolder: false, IsSubAsset: false } item ||
                db?.GetEntry(item.Guid) is not { } entry || GetAtPath(entry.Path) is not PsdLayerImporter importer)
                throw new InvalidOperationException("Select a PSD or PSB file in the Project window first.");
            int count = importer.PreserveLayerIds();
            Debug.Log(count == 0 ? "This PSD already uses Photoshop layer IDs."
                : $"Preserved {count} Sprite references in '{entry.Path}'. Save the .meta file with this PSD.");
        }
        catch (Exception error)
        {
            Debug.LogError($"Cannot preserve PSD layer IDs. {error.Message}");
        }
    }

    /// <summary>Opt in a legacy document before an artist renames or moves layers. Only touch its companion metadata.</summary>
    public int PreserveLayerIds()
    {
        if (UsesLayerIds(MetaSettings)) return 0;
        var db = EditorAssetBackend.Instance;
        if (Application.IsPlaying || db == null || AssetGuid == Guid.Empty ||
            RelativeAssetPath.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase) ||
            !db.TryGetSourcePath(AssetGuid, out string path))
            throw new InvalidOperationException("Select an editable PSD in Assets outside Play mode.");

        using var stream = File.OpenRead(path);
        var document = PsdLoad.Load(stream, out var file);
        var aliases = EchoObject.NewCompound();
        int count = 0;
        try
        {
            var known = new HashSet<Guid>();
            foreach (var sub in db.GetSubAssets(AssetGuid)) known.Add(sub.Guid);
            var layers = CollectPixelLayers(document);
            var duplicate = DuplicateIds(layers);
            foreach (var (name, layer) in layers)
            {
                if (layer.LayerID <= 0 || duplicate.Contains(layer.LayerID)) continue;
                string key = "layer:" + name;
                if (!known.Contains(AssetEntry.DeriveSubAssetGuid(AssetGuid, key)) &&
                    !(MetaSettings != null && ExtractGeneratedAssets.TryGetExternal(MetaSettings, key, out _)))
                    throw new InvalidOperationException($"No existing Sprite matches '{name}'. Restore the previous " +
                        "layer names and reimport before preserving IDs.");
                aliases[layer.LayerID.ToString(CultureInfo.InvariantCulture)] = new EchoObject(key);
                count++;
            }
        }
        finally
        {
            file.Cleanup();
            document.Dispose();
        }
        if (count == 0) throw new InvalidOperationException("No unique Photoshop layer IDs were found.");
        EnsureSettings()[OriginalKeys] = aliases;
        SetBoolSetting(LayerIdsKey, true);
        SaveAndReimport();
        return count;
    }
}
