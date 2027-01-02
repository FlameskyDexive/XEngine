// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Editor.Importers;
using SpriteAsset = XEngine.Runtime.Resources.Sprite;

namespace XEngine.Editor.TwoD.PsdImporter;

/// <summary>Panel.psd with new metadata, Legacy.psd with version 1 metadata. See fixture.py.</summary>
public static class PsdChecks
{
    public static void Run()
    {
        Check("Panel.psd", "layer-id:43", "Body");
        Check("Legacy.psd", "layer:Body", "Body");
        var old = Importer("Legacy.psd");
        if (old.PreserveLayerIds() != 1 || Importer("Legacy.psd").PreserveLayerIds() != 0)
            throw new InvalidOperationException("Legacy alias must be saved exactly once.");
        Check("Legacy.psd", "layer:Body", "Body");
    }

    public static void AfterRename()
    {
        Check("Panel.psd", "layer-id:43", "Art/Cloth");
        Check("Legacy.psd", "layer:Body", "Art/Cloth");
        Check("Panel.psd", "layer-id:54", "Body");
        Check("Legacy.psd", "layer-id:54", "Body");
    }

    private static PsdLayerImporter Importer(string file)
        => AssetImporter.GetAtPath(file) as PsdLayerImporter ?? throw new InvalidOperationException($"No PSD importer for {file}.");

    private static void Check(string file, string key, string name)
    {
        var db = EditorAssetBackend.Instance ?? throw new InvalidOperationException("No editor database.");
        Guid parent = db.PathToGuid(file);
        if (db.Get(AssetEntry.DeriveSubAssetGuid(parent, key)) is not SpriteAsset sprite ||
            sprite.Name != name || sprite.Texture.AssetID != AssetEntry.DeriveSubAssetGuid(parent, "__psd_atlas"))
            throw new InvalidOperationException($"Expected {file} key '{key}' to resolve to '{name}'.");
        if (db.Get(AssetEntry.DeriveSubAssetGuid(parent, "layer:NoId")) is not SpriteAsset { Name: "NoId" })
            throw new InvalidOperationException($"Missing path fallback for {file}.");
    }
}
