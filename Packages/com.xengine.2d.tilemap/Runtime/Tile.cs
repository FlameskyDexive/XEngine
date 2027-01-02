// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Echo;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime;

[CreateAssetMenu("2D/Tile", Extension = ".tile", Order = 60)]
public sealed class Tile : TileBase
{
    /// <summary>Optional atlas cell for palette painting when no sprite is assigned.</summary>
    public int AtlasIndex = -1;
    /// <summary>Optional prefab instantiated as a child of the Tilemap in play mode.</summary>
    public AssetRef<PrefabAsset> GameObject;
    public AssetRef<Sprite> Sprite;
    public Color Color = Color.White;
}
