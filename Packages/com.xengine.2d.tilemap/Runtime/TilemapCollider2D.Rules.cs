// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Vector;
using XEngine.Tilemaps;

namespace XEngine.Runtime;

public partial class TilemapCollider2D
{
    /// <summary>First match per source wins. Atlas rules override terrain rules. Call Refresh after script edits.</summary>
    public List<TileCollisionRule> Rules = [];

    // -1 is empty. 0 is the built-in solid cell, keeping ordinary chunks on the bitmask path.
    private readonly record struct Contact(bool OneWay, PhysicsMaterial2D? Material);
    private readonly record struct Surface(Contact Contact, List<ConvexPart>? Parts, WallFrame? Frame = null);
    [NonSerialized] private readonly List<Surface> _surfaces = [default];
    [NonSerialized] private readonly Dictionary<int, int> _terrain = [];
    [NonSerialized] private readonly Dictionary<int, int> _atlas = [];
    [NonSerialized] private List<TileCollisionRule>? _rules;
    [NonSerialized] private List<TerrainBrush>? _brushes;
    [NonSerialized] private uint _brushVersion;

    [NonSerialized] private TileSet? _set;
    [NonSerialized] private uint _setVersion;

    private void CompileRules(TileSet? set)
    {
        _rules = Rules;
        _set = set;
        _setVersion = set?.Version ?? 0;
        _brushes = _map?.ActiveBrushes;
        _brushVersion = _map?.BrushVersion ?? 0;
        _terrain.Clear();
        _atlas.Clear();
        _surfaces.Clear();
        _surfaces.Add(default);
        AddRules(Rules);
        if (set is not null) AddRules(set.CollisionRules);
    }

    private void AddRules(List<TileCollisionRule> rules)
    {
        for (int i = 0; i < rules.Count; i++)
        {
            var rule = rules[i];
            if (rule == null || rule.Id < 0) continue;
            var table = rule.Source == TileCollisionSource.Terrain ? _terrain : _atlas;
            if (!table.ContainsKey(rule.Id)) table.Add(rule.Id, Compile(rule));
        }
    }

    private int Compile(TileCollisionRule rule)
    {
        if (rule.Shape == TileCollisionShape.Empty) return -1;
        rule.Material.EnsureLoaded();
        var material = rule.Material.ResWeak;
        if (ReferenceEquals(material, SharedMaterial)) material = null;
        var contact = new Contact(rule.OneWay && !IsTrigger, material);
        List<ConvexPart>? parts = null;
        WallFrame? frame = null;
        if (rule.Shape == TileCollisionShape.Polygon)
        {
            if (!rule.IsValidPolygon()) return -1;
            parts = CompileContours(rule, contact, out frame);
            if (parts.Count == 0) return -1;
            if (!IsTrigger && frame == null && parts.Count is >= 3 and <= 128)
            {
                frame = WallFrame.Pack(ref parts);
                if (frame == null && parts.Count >= 5) TryAlternateDecomposition(rule, parts);
            }
        }
        else if (rule.Shape == TileCollisionShape.SlopeUpRight)
            parts = [new([new(0, 0), new(1, 0), new(1, 1)], contact)];
        else if (rule.Shape == TileCollisionShape.SlopeUpLeft)
            parts = [new([new(0, 0), new(1, 0), new(0, 1)], contact)];

        if (parts == null)
        {
            // Adjacent full cells with the same material and contact policy can share a shape.
            for (int i = 0; i < _surfaces.Count; i++)
            {
                var existing = _surfaces[i];
                if (existing.Parts == null && Same(existing.Contact, contact))
                    return i;
            }
        }
        if (frame != null)
        {
            frame.SingleStyle = _surfaces.Count;
            _surfaces.Add(new Surface(contact, parts));
        }
        _surfaces.Add(new Surface(contact, parts, frame));
        return _surfaces.Count - 1;
    }

    private int Resolve(int x, int y, int value)
    {
        if (value == 0) return -1;
        if (value < 0)
        {
            int index = Tilemap.IsAssetCell(value) ? _map!.GetTileIndex(x, y) : ~value;
            if (index < 0) return 0;
            if (PassableTiles.Contains(index)) return -1;
            return _atlas.Count != 0 && _atlas.TryGetValue(index, out int tile) ? tile : 0;
        }
        if (PassableTerrainIds.Contains(value)) return -1;
        if (_atlas.Count != 0 && _atlas.TryGetValue(_map!.GetTileIndex(x, y), out int resolved)) return resolved;
        return _terrain.Count != 0 && _terrain.TryGetValue(value, out int terrain) ? terrain : 0;
    }
}
