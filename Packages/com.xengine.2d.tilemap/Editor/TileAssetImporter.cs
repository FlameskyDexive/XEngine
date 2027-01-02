// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Editor.Importers;

namespace XEngine.Tilemaps.Editor;

/// <summary>Register tile extensions only while this package is installed.</summary>
[ImporterFor(".tile", ".tilepalette", ".ruletile", ".animatedtile", ".weightedtile", ".gameobjecttile")]
public sealed class TileAssetImporter : AssetImporter
{
    private readonly ScriptableObjectImporter _assets = new();
    public override int Version => _assets.Version;
    public override bool Import(ImportContext context) => _assets.Import(context);
}
