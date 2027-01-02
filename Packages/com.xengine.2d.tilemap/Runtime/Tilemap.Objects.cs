// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Runtime.Resources;
using XEngine.Vector;
using XEngine.Tilemaps;

namespace XEngine.Runtime;

public partial class Tilemap
{
    private readonly record struct Spawn(TileBase Source, PrefabAsset? Prefab, GameObject Object);

    [NonSerialized] private Dictionary<(int X, int Y), Spawn>? _instances;
    [NonSerialized] private readonly List<(int X, int Y)> _removed = [];
    [NonSerialized] private bool _objectsEnabled, _syncing, _maySpawn, _rescan;
    [NonSerialized] private TileSet? _objectSet;
    [NonSerialized] private uint _objectVersion, _objectBrushVersion;
    [NonSerialized] private Float3 _objectSize;
    [NonSerialized] private GridLayout _objectLayout;

    /// <summary>Live prefab at a painted cell, or null outside play mode or for a plain tile.</summary>
    public GameObject? GetInstantiatedObject(int x, int y)
    {
        if (_objectsEnabled) SyncDefinitions();
        return _instances != null && _instances.TryGetValue((x, y), out var spawn) &&
            !spawn.Object.IsDisposed ? spawn.Object : null;
    }

    /// <inheritdoc/>
    public override void OnEnable()
    {
        _objectsEnabled = true;
        _rescan = true;
        SyncDefinitions();
    }

    /// <inheritdoc/>
    public override void OnDisable()
    {
        _objectsEnabled = false;
        ClearInstances();
    }

    /// <inheritdoc/>
    [HotPath]
    public override void LateUpdate()
    {
        if (_objectsEnabled) SyncDefinitions();
    }

    private static bool CanSpawn(TileBase? tile) => tile is GameObjectTile or RuleTile or WeightedRandomTile ||
        tile is Tile sprite && !sprite.GameObject.IsExplicitNull;

    // Definition changes and undo can replace an entire backing store. Ordinary
    // painting takes only the local path below, even on very large layers.
    private void SyncDefinitions()
    {
        if (_syncing) return;
        var set = TileSet.Res;
        bool changed = _rescan || !ReferenceEquals(_objectSet, set) ||
            _objectVersion != (set?.Version ?? 0) || _objectBrushVersion != BrushVersion;
        if (!changed && !_maySpawn) return;
        Grid? grid = LayoutGrid;
        Float3 size = grid?.CellSize ?? new Float3(1, 1, 0);
        GridLayout layout = grid?.Layout ?? GridLayout.Rectangle;
        bool reposition = size != _objectSize || layout != _objectLayout;
        if (!changed && !reposition) return;

        _syncing = true;
        try
        {
            _rescan = false;
            _objectSize = size;
            _objectLayout = layout;
            if (changed)
            {
                LoadTileDefinitions();
                _objectSet = TileSet.ResWeak;
                _objectVersion = _objectSet?.Version ?? 0;
                _objectBrushVersion = BrushVersion;
            }
            if (!_maySpawn) { ClearInstances(); return; }
            if (_instances != null)
            {
                _removed.Clear();
                foreach (var point in _instances.Keys)
                    if (!HasTile(point.X, point.Y)) _removed.Add(point);
                foreach (var point in _removed) RemoveInstance(point);
            }
            for (int i = 0; i < cells.Count && _objectsEnabled; i++)
                SyncObject(cells[i].X, cells[i].Y, reposition);
        }
        finally { _syncing = false; }
    }

    private void UpdateObjects(int x, int y, int value)
    {
        // Prefab callbacks can themselves edit the map. Reconcile those edits
        // on the next query/tick rather than nesting an activation recursively.
        if (_syncing) { _rescan = true; return; }
        SyncDefinitions();
        if (IsAssetCell(value)) _maySpawn |= CanSpawn(DirectTile(value));
        if (!_maySpawn) return;
        _syncing = true;
        try
        {
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                    if (_objectsEnabled) SyncObject(x + dx, y + dy, false);
        }
        finally { _syncing = false; }
    }

    private void SyncObject(int x, int y, bool reposition)
    {
        TileBase? source = CellAsset(x, y);
        if (source is Tile tile && !tile.GameObject.IsExplicitNull) tile.GameObject.EnsureLoaded();
        else if (source is GameObjectTile go) go.Prefab.EnsureLoaded();
        else { RemoveInstance((x, y)); return; }

        PrefabAsset? prefab = source is Tile t ? t.GameObject.ResWeak : (source as GameObjectTile)?.Prefab.ResWeak;
        var point = (x, y);
        if (_instances != null && _instances.TryGetValue(point, out var previous))
        {
            if (ReferenceEquals(previous.Source, source) && ReferenceEquals(previous.Prefab, prefab) &&
                !previous.Object.IsDisposed)
            {
                if (reposition) previous.Object.Transform.LocalPosition = GetCellCenterLocal(x, y);
                return;
            }
            RemoveInstance(point);
        }
        GameObject? instance = source switch
        {
            GameObjectTile objectTile => objectTile.CreateInstance(),
            _ => prefab?.Instantiate()
        };
        if (instance is null) return;
        instance.HideFlags |= HideFlags.DontSave;
        instance.Transform.LocalPosition = GetCellCenterLocal(x, y);
        (_instances ??= [])[point] = new(source, prefab, instance);
        // Publish identity and final local pose before scripts receive OnEnable.
        GameObjectTile.Attach(instance, GameObject);
    }

    private void RemoveInstance((int X, int Y) point)
    {
        if (_instances != null && _instances.Remove(point, out var entry) && !entry.Object.IsDisposed)
            entry.Object.Dispose();
    }

    private void ClearInstances()
    {
        var old = _instances;
        _instances = null;
        if (old == null) return;
        foreach (var entry in old.Values)
            if (!entry.Object.IsDisposed) entry.Object.Dispose();
    }
}
