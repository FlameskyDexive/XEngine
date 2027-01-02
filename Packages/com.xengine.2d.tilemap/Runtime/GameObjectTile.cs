// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Echo;
using XEngine.Runtime.Resources;

namespace XEngine.Runtime;

/// <summary>Paint a prefab, using the TileSet atlas entry as an optional ground image.</summary>
[CreateAssetMenu("2D/GameObject Tile", Extension = ".gameobjecttile", Order = 65)]
public sealed class GameObjectTile : TileBase
{
    /// <summary>Optional preview sprite for the Tile Palette and edit mode.</summary>
    public AssetRef<Sprite> Sprite;
    /// <summary>Prefab to instantiate with its components and children.</summary>
    public AssetRef<PrefabAsset> Prefab;
    /// <summary>Name of the empty object created by legacy tiles without a prefab.</summary>
    public string PrefabName = "GameObject";

    internal GameObject? CreateInstance()
    {
        if (Prefab.IsExplicitNull)
            return new GameObject(string.IsNullOrEmpty(PrefabName) ? "GameObject" : PrefabName);
        Prefab.EnsureLoaded();
        return Prefab.ResWeak?.Instantiate();
    }

    /// <summary>Create a standalone instance, or reuse the one managed by the painted cell.</summary>
    public GameObject? InstantiateAt(Tilemap map, int x, int y)
    {
        if (map?.GameObject is null) return null;
        if (ReferenceEquals(map.GetTile(x, y), this) && map.GetInstantiatedObject(x, y) is { } existing) return existing;
        var instance = CreateInstance();
        if (instance is null) return null;
        instance.Transform.LocalPosition = map.GetCellCenterLocal(x, y);
        GameObjectTile.Attach(instance, map.GameObject);
        return instance;
    }

    internal static void Attach(GameObject instance, GameObject parent)
    {
        // SetParent registers a detached object before setting its parent. Defer
        // activation so prefab scripts see the final hierarchy and local pose.
        bool enabled = instance.Enabled;
        instance.Enabled = false;
        instance.SetParent(parent, worldPositionStays: false);
        instance.Enabled = enabled;
    }
}
