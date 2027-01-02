// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Editor;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.PropertyEditors;
using XEngine.Editor.GUI.SceneView;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Quill;
using XEngine.Runtime;
using XEngine.Vector;
using XEngine.Vector.Geometry;

namespace XEngine.Tilemaps.Editor;

public sealed partial class TilemapColliderInspector
{
    private static readonly AssetRefPropertyEditor MaterialPicker = new();
    private static readonly HashSet<string> IdentityFields =
        [nameof(TileCollisionRule.Id), nameof(TileCollisionRule.Source), nameof(TileCollisionRule.Points),
            nameof(TileCollisionRule.AdditionalContours), nameof(TileCollisionRule.PrimaryPhysics)];
    private const float Size = 160, Margin = 8;
    internal enum PolygonTool { Edit, Redraw, AddSolid, AddHole }
    private TileCollisionRule? _selectedRule;
    private PolygonTool _tool;
    private int _contour;
    private TileCollisionContour[] _snapshot = [];
    private string[] _labels = [];
    private string _solidLabel = "";
    private bool _valid;
    private TileCollisionRule? _drag;
    private int _vertex;
    private Float2 _start, _preview;

    private void DrawSelectedRule(Paper paper, string id, Tilemap map, TilemapCollider2D collider)
    {
        int value = TileTools.Value;
        if (value == 0 || TileTools.Width != 1 || TileTools.Height != 1 || TileTools.Tool == TileTool.Erase) return;
        var source = value > 0 ? TileCollisionSource.Terrain : TileCollisionSource.AtlasTile;
        int key = value > 0 ? value : ~value;
        // Direct TileBase slots are local to their map, never a shared atlas rule ID.
        if (value < 0 && key / map.AtlasColumns >= map.AtlasRows) return;
        int tile = key;
        string label = TerrainPainter.Ui($"图块 {key}", $"Tile {key}");
        if (source == TileCollisionSource.Terrain)
        {
            tile = -1;
            foreach (var brush in map.ActiveBrushes)
                if (brush != null && brush.Id == key) { tile = brush.FirstTile; label = brush.Name; break; }
        }

        foreach (var rule in collider.Rules)
        {
            if (rule == null || rule.Source != source || rule.Id != key) continue;
            Origami.Label(paper, id + "_name", TerrainPainter.Ui($"当前碰撞规则 · {label}", $"Collision · {label}")).Show();
            Origami.PropertyGrid(paper, id + "_rule", rule, EditorApplication.PropertyGridConfig)
                .ExcludeFields(IdentityFields).OnChanged(_ => Changed(collider)).Show();
            if (rule.Shape == TileCollisionShape.Polygon)
                DrawPolygon(paper, id, map, tile, collider, rule);
            Origami.Button(paper, id + "_remove", TerrainPainter.Ui("删除当前规则", "Remove selected rule"), () =>
            {
                Undo.Snapshot(collider);
                collider.Rules.Remove(rule);
                Changed(collider);
            }).Show();
            return;
        }

        if (map.TileSet.Res is { } set)
            foreach (var rule in set.CollisionRules)
                if (rule != null && rule.Source == source && rule.Id == key)
                {
                    Origami.Label(paper, id + "_shared", $"TileSet · {label} · {rule.Shape}").Show();
                    break;
                }
        Origami.Button(paper, id + "_add", TerrainPainter.Ui($"+ 碰撞规则 · {label}", $"+ Collision rule · {label}"), () =>
        {
            Undo.Snapshot(collider);
            collider.Rules.Add(new TileCollisionRule { Source = source, Id = key });
            Changed(collider);
        }).Show();
    }

    private static void Changed(TilemapCollider2D collider)
    {
        collider.Refresh();
        EditorSceneManager.MarkDirty();
    }

    internal void SelectContour(TileCollisionRule rule, int index, PolygonTool tool = PolygonTool.Edit)
    {
        _selectedRule = rule;
        _contour = (uint)index < rule.ContourCount ? index : 0;
        _tool = tool;
        _drag = null;
    }

    // The property grid can mutate vertices in place. Compare only the selected tile's
    // coordinates so idle inspector redraws skip pairwise edge tests and label allocation.
    private void UpdateOutlineInfo(TileCollisionRule rule)
    {
        string solid = TerrainPainter.Ui("实心轮廓", "Solid");
        bool changed = solid != _solidLabel || _snapshot.Length != rule.ContourCount;
        if (_snapshot.Length != rule.ContourCount)
        {
            _snapshot = new TileCollisionContour[rule.ContourCount];
            _labels = new string[rule.ContourCount];
        }
        for (int i = 0; i < _snapshot.Length; i++)
        {
            var points = rule.GetContourPoints(i);
            bool hole = IsHole(rule, i);
            var cached = _snapshot[i] ??= new TileCollisionContour();
            if (solid != _solidLabel || cached.IsHole != hole || _labels[i] == null)
            {
                cached.IsHole = hole;
                string kind = hole ? TerrainPainter.Ui("洞", "Hole") : solid;
                _labels[i] = $"{kind} {i + 1}";
                changed = true;
            }
            if (points.AsSpan().SequenceEqual(cached.Points)) continue;
            if (cached.Points.Length != points.Length) cached.Points = new Float2[points.Length];
            points.CopyTo(cached.Points, 0);
            changed = true;
        }
        _solidLabel = solid;
        if (changed) _valid = rule.IsValidPolygon();
    }

    internal void DrawPolygon(Paper paper, string id, Tilemap map, int tile,
        TilemapCollider2D collider, TileCollisionRule rule)
    {
        if (_selectedRule != rule || _contour >= rule.ContourCount) SelectContour(rule, 0);
        UpdateOutlineInfo(rule);
        if (rule.ContourCount > 1)
            Origami.Dropdown(paper, id + "_contour", _contour, i => SelectContour(rule, i), _labels).Show();
        DrawContourPhysics(paper, id, collider, rule);
        Origami.ButtonGroup(paper, id + "_mode", (int)_tool, i => SelectContour(rule, _contour, (PolygonTool)i))
            .Item(TerrainPainter.Ui("顶点", "Edit")).Item(TerrainPainter.Ui("重画", "Redraw"))
            .Item(TerrainPainter.Ui("+ 轮廓", "+ Solid")).Item(TerrainPainter.Ui("+ 挖洞", "+ Hole"))
            .Small().FullWidth().Show();
        string hint = _tool switch
        {
            PolygonTool.Redraw => TerrainPainter.Ui("拖框替换当前轮廓", "Drag a box to replace this contour."),
            PolygonTool.AddSolid => TerrainPainter.Ui("在空白处拖框添加实心轮廓", "Drag a box in empty space."),
            PolygonTool.AddHole => TerrainPainter.Ui("在实心区域内拖框挖洞", "Drag a box inside a solid."),
            _ => TerrainPainter.Ui("拖动顶点，点击边加点，右键删点", "Drag vertices, click an edge to add, right-click to remove.")
        };
        Origami.Label(paper, id + "_hint", hint).Show();
        if (!_valid)
            Origami.Label(paper, id + "_invalid", TerrainPainter.Ui("碰撞暂停，请检查轮廓相交、接触或洞的位置",
                "Collision paused. Check outlines, intersections and hole placement.")).Show();

        DrawPolygonCanvas(paper, id, map, tile, collider, rule);
        if (_contour > 0)
            Origami.Button(paper, id + "_deleteContour", TerrainPainter.Ui("删除当前轮廓", "Remove contour"),
                () => RemoveContour(collider, rule)).Show();
        else
            Origami.Button(paper, id + "_reset", TerrainPainter.Ui("重置主轮廓为方形", "Reset primary to square"),
                () => SetPoints(collider, rule, [new(0, 0), new(1, 0), new(1, 1), new(0, 1)])).Show();
    }

    private static bool IsHole(TileCollisionRule rule, int index) =>
        index > 0 && rule.AdditionalContours[index - 1] is { IsHole: true };

    internal void DrawContourPhysics(Paper paper, string id, TilemapCollider2D collider, TileCollisionRule rule)
    {
        int index = _contour;
        var settings = rule.GetContourPhysics(index);
        string key = id + "_physics_" + index;
        string label = IsHole(rule, index) ? TerrainPainter.Ui("洞壁材质", "Hole wall material")
            : TerrainPainter.Ui("轮廓材质", "Contour material");
        MaterialPicker.OnGUI(paper, key + "_material", label, settings.Material, value =>
        {
            if (collider.IsDisposed || _selectedRule != rule || _contour != index) return;
            Undo.Snapshot(collider);
            settings.Material = value is AssetRef<PhysicsMaterial2D> asset ? asset : default;
            Changed(collider);
        }, 0);
        Origami.ButtonGroup(paper, key + "_platform", (int)settings.Platform, mode =>
        {
            if (collider.IsDisposed || _selectedRule != rule || _contour != index || (int)settings.Platform == mode) return;
            Undo.Snapshot(collider);
            settings.Platform = (TilePlatformMode)mode;
            Changed(collider);
        }).Item(TerrainPainter.Ui("继承", "Inherit")).Item(TerrainPainter.Ui("双向", "Two-way"))
          .Item(TerrainPainter.Ui("单向", "One-way")).Small().FullWidth().Show();
        Origami.Label(paper, key + "_default", IsHole(rule, index)
            ? TerrainPainter.Ui("未指定的设置继承外层实心轮廓", "Defaults come from the enclosing solid.")
            : TerrainPainter.Ui("未指定的设置继承图块规则", "Defaults come from the tile rule.")).Show();
    }

    internal void RemoveContour(TilemapCollider2D collider, TileCollisionRule rule)
    {
        if (_selectedRule != rule || _contour <= 0 || _contour >= rule.ContourCount) return;
        Undo.Snapshot(collider);
        rule.AdditionalContours.RemoveAt(_contour - 1);
        SelectContour(rule, 0);
        Changed(collider);
    }

    private void SetPoints(TilemapCollider2D collider, TileCollisionRule rule, Float2[] points)
    {
        Undo.Snapshot(collider);
        if (_contour == 0) rule.Points = points;
        else (rule.AdditionalContours[_contour - 1] ??= new()).Points = points;
        SelectContour(rule, _contour);
        Changed(collider);
    }

    private void FinishBox(TilemapCollider2D collider, TileCollisionRule rule, Float2 end)
    {
        float l = Math.Min(_start.X, end.X), r = Math.Max(_start.X, end.X);
        float b = Math.Min(_start.Y, end.Y), t = Math.Max(_start.Y, end.Y);
        if (r - l < 2 / Size || t - b < 2 / Size) return;
        Float2[] points = [new(l, b), new(r, b), new(r, t), new(l, t)];
        if (_tool == PolygonTool.Redraw)
        {
            SetPoints(collider, rule, points);
            return;
        }
        Undo.Snapshot(collider);
        (rule.AdditionalContours ??= []).Add(new TileCollisionContour { Points = points, IsHole = _tool == PolygonTool.AddHole });
        SelectContour(rule, rule.ContourCount - 1);
        Changed(collider);
    }

    internal void DrawPolygonCanvas(Paper paper, string id, Tilemap map, int tile,
        TilemapCollider2D collider, TileCollisionRule rule)
    {
        if (_selectedRule != rule || _contour >= rule.ContourCount) SelectContour(rule, 0);
        var active = rule.GetContourPoints(_contour);
        if (_tool == PolygonTool.Edit && active is not { Length: >= 3 } && rule.ContourCount == 1) return;
        paper.Box(id + "_polygon").Size(Size + Margin * 2, Size + Margin * 2).Clip()
            .OnDragStart(e =>
            {
                _start = ToCell(e.RelativePosition - e.TotalDelta);
                _vertex = _tool == PolygonTool.Edit && active is { Length: >= 3 } ? PickVertex(active, _start) : -1;
                _drag = _vertex < 0 && _tool == PolygonTool.Edit ? null : rule;
                _preview = ToCell(e.RelativePosition);
            })
            .OnDragging(e => _preview = ToCell(e.RelativePosition))
            .OnDragEnd(e =>
            {
                if (_drag == rule && _tool != PolygonTool.Edit)
                    FinishBox(collider, rule, ToCell(e.RelativePosition));
                else if (_drag == rule && (uint)_vertex < active.Length)
                {
                    var points = (Float2[])active.Clone();
                    points[_vertex] = ToCell(e.RelativePosition);
                    SetPoints(collider, rule, points);
                }
                _drag = null;
            })
            .OnClick(e =>
            {
                if (e.Button != PaperMouseBtn.Left || _tool != PolygonTool.Edit || active is not { Length: >= 3 }) return;
                Float2 p = ToCell(e.RelativePosition);
                if (PickVertex(active, p) >= 0) return;
                int edge = PickEdge(active, p);
                if (edge < 0) return;
                var points = new List<Float2>(active);
                points.Insert(edge + 1, p);
                SetPoints(collider, rule, points.ToArray());
            })
            .OnRightClick(e =>
            {
                if (_tool != PolygonTool.Edit || active is not { Length: > 3 }) return;
                int index = PickVertex(active, ToCell(e.RelativePosition));
                if (index < 0) return;
                var points = new List<Float2>(active);
                points.RemoveAt(index);
                SetPoints(collider, rule, points.ToArray());
            })
            .OnPostLayout((handle, _) => paper.Draw(ref handle, (canvas, rect) => DrawOutline(canvas, rect, map, tile, rule)));
    }

    private static Float2 ToCell(Float2 p) => new(Math.Clamp((p.X - Margin) / Size, 0, 1),
        Math.Clamp(1 - (p.Y - Margin) / Size, 0, 1));

    private static int PickVertex(Float2[] points, Float2 p)
    {
        for (int i = 0; i < points.Length; i++)
            if (Dot(points[i] - p, points[i] - p) <= 64 / (Size * Size)) return i;
        return -1;
    }

    private static int PickEdge(Float2[] points, Float2 p)
    {
        float best = 64 / (Size * Size);
        int edge = -1;
        for (int i = 0; i < points.Length; i++)
        {
            Float2 ab = points[(i + 1) % points.Length] - points[i], ap = p - points[i];
            if (Dot(ab, ab) == 0) continue;
            Float2 delta = ap - ab * Math.Clamp(Dot(ap, ab) / Dot(ab, ab), 0, 1);
            float distance = Dot(delta, delta);
            if (distance < best) { best = distance; edge = i; }
        }
        return edge;
    }

    private static float Dot(Float2 a, Float2 b) => a.X * b.X + a.Y * b.Y;

    private void DrawOutline(Canvas canvas, Rect rect, Tilemap map, int tile, TileCollisionRule rule)
    {
        float x = rect.Min.X + Margin, y = rect.Min.Y + Margin;
        canvas.SaveState();
        canvas.RectFilled(x, y, Size, Size, new Color32(32, 36, 42, 255));
        if (map.GetAtlas() is { IsDisposed: false } texture)
        {
            canvas.SetBrushTexture(texture);
            TerrainPainter.DrawTile(canvas, map, tile, x, y, Size);
            canvas.ClearBrushTexture();
        }
        var solid = new Color32(94, 247, 161, 255);
        var platform = new Color32(255, 206, 83, 255);
        var hole = new Color32(255, 124, 107, 255);
        for (int index = 0; index < rule.ContourCount; index++)
        {
            var points = rule.GetContourPoints(index);
            if (points is not { Length: >= 3 }) continue;
            bool selected = index == _contour;
            var color = IsHole(rule, index) ? hole : rule.GetContourPhysics(index).ResolveOneWay(rule.OneWay) ? platform : solid;
            canvas.SetStrokeColor(color);
            canvas.SetStrokeWidth(selected ? 2.5f : 1.5f);
            canvas.BeginPath();
            for (int i = 0; i < points.Length; i++)
            {
                Float2 p = Screen(Vertex(i));
                if (i == 0) canvas.MoveTo(p.X, p.Y);
                else canvas.LineTo(p.X, p.Y);
            }
            canvas.ClosePath();
            canvas.Stroke();
            if (!selected || _tool != PolygonTool.Edit) continue;
            canvas.SetFillColor(color);
            for (int i = 0; i < points.Length; i++)
            {
                Float2 p = Screen(Vertex(i));
                canvas.BeginPath();
                canvas.Circle(p.X, p.Y, 4, 12);
                canvas.Fill();
            }

            Float2 Vertex(int i) => selected && rule == _drag && i == _vertex ? _preview : points[i];
        }
        if (_drag == rule && _tool != PolygonTool.Edit)
        {
            Float2 a = Screen(_start), b = Screen(_preview);
            bool cut = _tool == PolygonTool.AddHole || (_tool == PolygonTool.Redraw && IsHole(rule, _contour));
            canvas.SetStrokeColor(cut ? hole : solid);
            canvas.SetStrokeWidth(2);
            canvas.BeginPath();
            canvas.MoveTo(a.X, a.Y);
            canvas.LineTo(b.X, a.Y);
            canvas.LineTo(b.X, b.Y);
            canvas.LineTo(a.X, b.Y);
            canvas.ClosePath();
            canvas.Stroke();
        }
        canvas.RestoreState();

        Float2 Screen(Float2 p) => new(x + Size * p.X, y + Size * (1 - p.Y));
    }
}
