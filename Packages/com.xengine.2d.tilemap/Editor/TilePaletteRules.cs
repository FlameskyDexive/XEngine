// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Echo.Cloning;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Quill;
using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.Tilemaps.Editor;

public sealed partial class TerrainPainter
{
    // The existing masks describe same/different. Named terrains, empty cells
    // and explicitly ignored directions replace only the bits the artist paints.
    internal readonly record struct EdgeRule(Neighbours Connected, Neighbours Directions, TerrainNeighbours Terrains = default)
    {
        internal static bool TryRead(TerrainRule rule, out EdgeRule pattern)
        {
            var sides = rule.Required | rule.Forbidden;
            var targets = rule.Terrains.Directions;
            pattern = new(rule.Required, sides | targets, rule.Terrains);
            return rule.CompareTo == 0 && rule.Variants == 1 && (rule.Required & rule.Forbidden) == 0 && (sides & targets) == 0 &&
                pattern.Directions is Sides or Corners or All;
        }

        internal TerrainRule ToRule(int index) => new()
        {
            Tile = index, Required = Connected, Forbidden = Directions & ~(Connected | Terrains.Directions), Terrains = Terrains
        };

        internal int Target(Neighbours bit)
        {
            int target = Terrains[bit];
            return target != 0 ? target : (Connected & bit) != 0 ? Same : Different;
        }

        internal EdgeRule? Paint(Neighbours direction, Neighbours mode, int target)
        {
            // Never lose existing corners when switching between side and corner tools.
            bool transition = Terrains != default || target is not (Same or Different);
            var directions = transition ? Directions | mode : mode;
            var linked = Connected & directions & ~direction;
            var ids = Terrains;
            if (transition)
                for (int i = 1; i <= 128; i <<= 1)
                {
                    var bit = (Neighbours)i;
                    if ((directions & ~Directions & bit) != 0) ids[bit] = TerrainNeighbours.Any;
                }
            if (target == Same) linked |= direction;
            ids[direction] = target is Same or Different ? 0 : target;
            var result = new EdgeRule(linked, directions, ids);
            return result.Specificity < 0 ? null : result;
        }

        // Named transitions precede generic edges. Within them more constrained
        // patterns come first, so a single-bank tile cannot hide a river bend.
        internal int Specificity
        {
            get
            {
                if (Terrains == default) return 0;
                int exact = 0, checkedBits = 0;
                for (int i = 1; i <= 128; i <<= 1)
                {
                    var bit = (Neighbours)i;
                    if ((Directions & bit) == 0 || Terrains[bit] == TerrainNeighbours.Any) continue;
                    if (Terrains[bit] != 0) exact++;
                    checkedBits++;
                }
                return checkedBits == 0 ? -1 : exact * 9 + checkedBits;
            }
        }
    }

    private const Neighbours Sides = (Neighbours)15, Corners = (Neighbours)240, All = Sides | Corners;
    private Neighbours _ruleDirections = Sides;
    private int _ruleTerrain;
    private bool _revealRuleTile;
    private bool _eraseRules, _drawingRules, _strokeErases;
    private Float2 _rulePointer, _lastRulePoint;
    private readonly Dictionary<int, EdgeRule> _marked = [];
    private readonly Dictionary<int, EdgeRule?> _changes = [];
    private readonly HashSet<EdgeRule> _patterns = [];
    private readonly HashSet<int> _duplicates = [];
    private int _hoverTile, _fallback;
    private Neighbours _hoverDirection;

    private static TerrainBrush? FindTerrain(List<TerrainBrush> brushes, int id)
    {
        if (id > 0)
            foreach (var brush in brushes)
                if (brush?.Id == id) return brush;
        return null;
    }

    private void OpenRules()
    {
        if (_map is not { } map || !Editable(map)) return;
        SetPanel(Panel.Rules);
        _peerNumbers.Clear();
        _peerLabels.Clear();
        _revealRuleTile = true;
        ChooseRuleTerrain(FindTerrain(map.ActiveBrushes, TileTools.Value));
    }

    private void ChooseRuleTerrain(TerrainBrush? brush)
    {
        CancelRuleStroke();
        _eraseRules = false;
        _ruleTerrain = brush?.Id ?? 0;
        _peer = Same;
        _explicitDirections = false;
        _ruleDirections = brush?.Mode switch
        {
            TerrainMode.Corners => Corners,
            TerrainMode.SidesAndCorners => All,
            _ => Sides
        };
        if (brush != null)
        {
            foreach (var rule in brush.Rules)
                if (rule != null && EdgeRule.TryRead(rule, out var pattern))
                {
                    _ruleDirections = pattern.Directions;
                    break;
                }
            TileTools.Terrain(brush.Id);
        }
        TileTools.Hint = "";
    }

    private void RuleTerrainMenu()
    {
        if (_map is not { IsDisposed: false } map) return;
        ContextMenu.ShowAtPointer(menu =>
        {
            menu.Item(Ui("+ 新地形", "+ New Terrain"), () => ChooseRuleTerrain(null), on: _ruleTerrain == 0);
            foreach (var brush in map.ActiveBrushes)
                if (brush is { Id: > 0 })
                    menu.Item($"{brush.Name}  ·  {brush.Id}", () => ChooseRuleTerrain(brush), on: brush.Id == _ruleTerrain);
        });
    }

    private static string DirectionLabel(Neighbours directions) => directions switch
    {
        Sides => Ui("四边", "Sides"),
        Corners => Ui("四角", "Corners"),
        _ => Ui("八向", "All 8")
    };

    private void ChooseDirections(Neighbours directions)
    {
        _ruleDirections = directions;
        _explicitDirections = true;
    }

    private void RuleDirectionsMenu() => ContextMenu.ShowAtPointer(menu =>
    {
        menu.Item(DirectionLabel(Sides), () => ChooseDirections(Sides), on: _ruleDirections == Sides);
        menu.Item(DirectionLabel(Corners), () => ChooseDirections(Corners), on: _ruleDirections == Corners);
        menu.Item(DirectionLabel(All), () => ChooseDirections(All), on: _ruleDirections == All);
    });

    private void DrawRuleOptions(Paper paper, Tilemap map, float width)
    {
        var brush = FindTerrain(map.ActiveBrushes, _ruleTerrain);
        if (brush == null && _ruleTerrain != 0 && (map.TileSet.IsExplicitNull || map.TileSet.Res != null))
        {
            // Undoing the first stroke removes the brush, too.
            _ruleTerrain = 0;
            TileTools.SelectLayer(map);
        }
        Caption(paper, "rule_center", Ui("中心", "Center"), 48);
        Button(paper, "rule_target", brush?.Name ?? Ui("+ 新地形", "+ New Terrain"), Math.Min(164, width - 288) - 53,
            Ui("选择中心地形。第一块图用作新地形的默认图", "Choose the center terrain. The first tile is the fallback for a new terrain."), RuleTerrainMenu);
        Button(paper, "rule_directions", DirectionLabel(_ruleDirections), 74,
            Ui("选择本次绘制要匹配的方向", "Choose the directions to match for edited tiles"), RuleDirectionsMenu);
        Button(paper, "rule_erase", Ui("擦除", "Erase"), 65,
            Ui("擦除连接，右键点中心删除整条规则", "Erase a connection. Right-click the center to remove a rule."), ToggleRuleErase, _eraseRules);
        if (brush != null)
            Button(paper, "rule_use", Ui("绘制地图", "Paint Map"), 97,
                Ui("切换到这支自动地形画笔", "Paint with this terrain"), UseRuleTerrain, true);
        if (width >= 575)
            Caption(paper, "rule_status", _duplicates.Count > 0
                ? Ui("橙色为重复规则", "Orange = duplicate") : Ui("Alt + 单击取样", "Alt + click to pick"), width - 447);
    }

    private void ToggleRuleErase() => _eraseRules = !_eraseRules;

    private void UseRuleTerrain()
    {
        if (_map is { } map && Editable(map) && FindTerrain(map.ActiveBrushes, _ruleTerrain) is { } brush)
            SelectTerrain(map, brush);
    }

    private string RuleHint() => _duplicates.Count > 0
        ? Ui("橙色规则与前面的条件重复。改接边或右键点中心删除", "Orange rules are hidden by an identical pattern. Edit or right-click the center.")
        : _ruleTerrain == 0
            ? Ui("先点默认图块中心，再涂其他图块的相连方向", "Click the fallback tile center, then paint connections on other tiles.")
            : Ui("选择接边画笔，涂图块的边和角。Alt 取样，右键擦除，右键点中心删除规则", "Paint sides and corners. Alt-click picks. Right-click erases, center removes the rule.");

    private static int RuleThumb(float height) => Math.Clamp((int)(height - 8), 42, 72);

    // Use the same origin, scroll offset and Y direction as DrawPalette.
    private int HitRule(Tilemap map, Float2 point, out Neighbours direction)
    {
        direction = Neighbours.None;
        float x = _paletteScroll.X + (point.X - 6) / _thumb;
        float y = _paletteScroll.Y + (point.Y - 4) / _thumb;
        if (x < 0 || y < 0 || x >= map.AtlasColumns || y >= map.AtlasRows ||
            point.X < 0 || point.Y < 0 || point.X >= _palettePage.X * _thumb + 12 || point.Y >= _palettePage.Y * _thumb + 8)
            return -1;
        int col = (int)x, row = (int)y;
        direction = (Neighbours)DirectionBits[(int)((y - row) * 3) * 3 + (int)((x - col) * 3)];
        return row * map.AtlasColumns + col;
    }

    private void PrepareRuleOverlay(Tilemap map)
    {
        var brush = FindTerrain(map.ActiveBrushes, _ruleTerrain);
        _fallback = brush?.Mode == TerrainMode.Single ? brush.FirstTile : -1;
        _hoverTile = HitRule(map, _rulePointer, out _hoverDirection);
        _marked.Clear();
        _duplicates.Clear();
        _patterns.Clear();
        foreach (var (tile, value) in _changes)
            if (value.HasValue)
            {
                _marked.Add(tile, value.Value);
                _patterns.Add(value.Value);
            }
        if (brush == null) return;
        foreach (var rule in brush.Rules)
        {
            if (rule == null || !EdgeRule.TryRead(rule, out var pattern) || _changes.ContainsKey(rule.Tile)) continue;
            if (_marked.TryAdd(rule.Tile, pattern) && !_patterns.Add(pattern)) _duplicates.Add(rule.Tile);
        }
    }

    private void DrawRuleOverlay(Canvas canvas, int index, float x, float y)
    {
        bool marked = _marked.TryGetValue(index, out var pattern);
        bool hover = index == _hoverTile;
        bool fallback = index == _fallback;
        if (!marked && !hover && !fallback) return;
        float step = _thumb / 3f;
        bool duplicate = _duplicates.Contains(index);
        for (int i = 0; i < 9; i++)
        {
            var bit = (Neighbours)DirectionBits[i];
            bool center = bit == 0;
            bool pointed = hover && bit == _hoverDirection;
            if (!center && ((pattern.Directions | (hover ? _ruleDirections : 0)) & bit) == 0) continue;
            int target = center ? Same : (pattern.Directions & bit) == 0 ? TerrainNeighbours.Any : pattern.Target(bit);
            var color = duplicate && center ? new Color32(255, 134, 23, 240)
                : fallback && center ? new Color32(255, 213, 83, 230) : PeerColor(target);
            float inset = center ? step * .25f : 2;
            float left = x + (i % 3) * step, top = y + (i / 3) * step;
            if (pointed)
                canvas.RectFilled(left, top, step, step, new Color32(255, 255, 255, 180));
            canvas.RectFilled(left + inset, top + inset, step - inset * 2, step - inset * 2, color);
            if (target > 0 || target == TerrainNeighbours.Empty)
            {
                string label = target > 0 ? PeerNumber(target) : "0";
                float font = Math.Min(12, (step - 4) / Math.Max(1, label.Length * .65f));
                if (font >= 7)
                    canvas.DrawText(label, left + (step - label.Length * font * .6f) * .5f, top + (step - font) * .5f,
                        White, font, EditorTheme.DefaultFont!);
            }
        }
    }

    private void CancelRuleStroke()
    {
        _drawingRules = false;
        _changes.Clear();
    }

    private void BeginRuleStroke(Tilemap map, Float2 position, bool erase)
    {
        CancelRuleStroke();
        if (Input.IsAltPressed) return;
        _drawingRules = true;
        _strokeErases = erase;
        _lastRulePoint = position;
        PrepareRuleOverlay(map);
        MarkRule(map, position, click: false);
    }

    private void DragRules(Tilemap map, Float2 position)
    {
        var delta = position - _lastRulePoint;
        float span = Math.Max(Math.Abs(delta.X), Math.Abs(delta.Y));
        int steps = Math.Clamp((int)MathF.Ceiling(span * 6 / _thumb), 1, 4096);
        for (int i = 1; i <= steps; i++) MarkRule(map, _lastRulePoint + delta * (i / (float)steps), click: false);
        _lastRulePoint = position;
    }

    private void ClickRule(Tilemap map, Float2 position, bool erase)
    {
        CancelRuleStroke();
        PrepareRuleOverlay(map);
        if (Input.IsAltPressed)
        {
            int tile = HitRule(map, position, out var bit);
            if (_marked.TryGetValue(tile, out var current))
                SelectPeer(bit == 0 ? Same : (current.Directions & bit) == 0 ? TerrainNeighbours.Any : current.Target(bit));
            return;
        }
        _strokeErases = erase;
        MarkRule(map, position, click: true);
        CommitRuleStroke(map);
    }

    private void MarkRule(Tilemap map, Float2 position, bool click)
    {
        int tile = HitRule(map, position, out var direction);
        if (tile < 0) return;
        if (!_changes.TryGetValue(tile, out var existing) && _marked.TryGetValue(tile, out var original))
            existing = original;
        if (direction == 0)
        {
            // Crossing a center on the way to another edge must never erase a whole rule.
            if (!click) return;
            if (_strokeErases && existing.HasValue) _changes[tile] = null;
            if (!_strokeErases && !existing.HasValue) _changes[tile] = new EdgeRule(0, _ruleDirections);
            return;
        }
        EdgeRule? next;
        if (_strokeErases)
        {
            if (existing is not { } pattern || (pattern.Directions & direction) == 0) return;
            // Old binary brushes erase to "different". Unset a transition
            // without accidentally requiring empty space or another terrain.
            int erased = pattern.Terrains == default ? Different : TerrainNeighbours.Any;
            next = pattern.Paint(direction, pattern.Directions, erased);
        }
        else
        {
            if ((direction & _ruleDirections) == 0) return;
            next = existing.GetValueOrDefault().Paint(direction, _ruleDirections, _peer);
        }
        if (next != existing) _changes[tile] = next;
    }

    private void CommitRuleStroke(Tilemap map)
    {
        _drawingRules = false;
        if (_changes.Count == 0) return;
        var brush = PaintRules(map, _ruleTerrain, _changes);
        CancelRuleStroke();
        if (brush == null) return;
        _ruleTerrain = brush.Id;
        Activate(map);
        TileTools.Choose(TileTool.Paint);
        TileTools.Terrain(brush.Id);
    }

    internal static TerrainBrush? PaintRules(Tilemap map, int terrainId, Dictionary<int, EdgeRule?> changes)
    {
        if (!Editable(map) || changes.Count == 0) return null;
        if (!map.TileSet.IsExplicitNull && (map.TileSet.Res is not { } set || !CanEdit(set))) return null;
        var current = FindTerrain(map.ActiveBrushes, terrainId);
        if (terrainId != 0 && current == null) return null;
        int columns = map.AtlasColumns;
        var after = current == null ? null : Cloner.Clone(current);
        var updated = new List<TerrainRule>(changes.Count);
        foreach (var (tile, value) in changes)
        {
            if (tile < 0 || tile / columns >= map.AtlasRows) return null;
            if (value is not { } pattern) continue;
            after ??= MakeTerrain(map, new TileArea(tile % columns, tile / columns, 1, 1), TerrainMode.Single);
            updated.Add(pattern.ToRule(tile));
        }
        if (after == null) return null;
        // A more recent explicit assignment takes precedence. Never discard a
        // different tile with the same pattern while the user is still drawing.
        var replaced = new HashSet<int>();
        after.Rules.RemoveAll(rule => rule != null && changes.ContainsKey(rule.Tile) &&
            EdgeRule.TryRead(rule, out _) && replaced.Add(rule.Tile));
        foreach (var rule in updated)
        {
            EdgeRule.TryRead(rule, out var incoming);
            int priority = incoming.Specificity;
            int index = 0;
            while (index < after.Rules.Count && after.Rules[index] is { } previous &&
                EdgeRule.TryRead(previous, out var other) && other.Specificity > priority) index++;
            after.Rules.Insert(index, rule);
        }
        var before = current == null ? null : Cloner.Clone(current);
        var target = map.TileSet;
        Guid component = map.Identifier;
        int id = after.Id;
        if (!RestoreRules(map, target, id, after)) return null;
        Undo.RegisterAction(Ui("绘制地形接边", "Paint Terrain Rules"),
            () => RestoreRules(Undo.FindComponent(component) as Tilemap, target, id, before),
            () => RestoreRules(Undo.FindComponent(component) as Tilemap, target, id, after));
        return FindTerrain(map.ActiveBrushes, id);
    }

    private static bool RestoreRules(Tilemap? map, AssetRef<TileSet> target, int id, TerrainBrush? saved)
    {
        if (Application.IsPlaying) return false;
        TileSet? set = null;
        if (!target.IsExplicitNull)
        {
            target.EnsureLoaded();
            if (target.Res is not { } shared || !CanEdit(shared)) return false;
            set = shared;
        }
        else if (map == null || !Editable(map)) return false;

        var brushes = set?.Brushes ?? map!.Brushes;
        var existing = FindTerrain(brushes, id);
        if (saved == null)
        {
            if (existing == null) return false;
            brushes.Remove(existing);
        }
        else if (existing == null) brushes.Add(Cloner.Clone(saved));
        else existing.Rules = Cloner.Clone(saved.Rules);
        if (set != null) SaveShared(set);
        else
        {
            map!.Refresh();
            EditorSceneManager.MarkDirty();
        }
        return true;
    }
}
