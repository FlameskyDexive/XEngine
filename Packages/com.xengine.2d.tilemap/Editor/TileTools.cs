// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Editor.Core;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.Runtime;

namespace XEngine.Tilemaps.Editor;

internal enum TileTool { Paint, Erase, Pick, Pan }
internal enum TileMode { Freehand, Box, Fill }

// Freeze the combination on press. Box painting still checks Shift on release.
internal readonly record struct TileAction(TileTool Tool, TileMode Mode = TileMode.Freehand)
{
    internal bool Erasing => Tool == TileTool.Erase ||
        (Tool == TileTool.Paint && Mode == TileMode.Box && Input.IsShiftPressed);
    internal bool IsBox => Mode == TileMode.Box;
    internal bool IsFill => Mode == TileMode.Fill;
    internal TileArea StampAt(int x, int y) => Tool == TileTool.Erase
        ? new(x, y, TileTools.Eraser.Width, TileTools.Eraser.Height)
        : new(x, y, TileTools.Width, TileTools.Height);
}

internal sealed record TileButton(string Name, string Chinese, string Icon, KeyCode? Key,
    string Help, string ChineseHelp, TileTool? Tool = null, TileMode? Mode = null)
{
    internal string Label => TerrainPainter.Ui(Chinese, Name);
    internal string Hint => TerrainPainter.Ui(ChineseHelp, Help);
    internal bool Selected => Tool.HasValue ? Tool == TileTools.Tool : Mode == TileTools.Mode;
    internal bool StartsGroup => Mode == TileMode.Freehand || Tool == TileTool.Pick;
    internal void Select()
    {
        if (Tool is TileTool tool) TileTools.Choose(tool);
        else if (Mode is TileMode mode) TileTools.Choose(mode);
    }
}

// Both the palette and the scene anchor a stamp at its top left. Store logical
// cells (including terrain IDs), so a picked shape reconnects at its destination.
internal static class TileTools
{
    internal static readonly TileButton[] Buttons =
    [
        new("Paint", "画笔", EditorIcons.Paintbrush, KeyCode.B, "Paint (B) · Keep drawing mode", "画笔 (B) · 保持当前绘制方式", TileTool.Paint),
        new("Erase", "橡皮", EditorIcons.Eraser, KeyCode.D, "Erase (D) · Keep drawing mode", "橡皮 (D) · 保持当前绘制方式", TileTool.Erase),
        new("Free", "自由", EditorIcons.Signature, KeyCode.P, "Freehand (P) · Drag to paint or erase", "自由 (P) · 拖动绘制或擦除", Mode: TileMode.Freehand),
        new("Box", "框选", EditorIcons.VectorSquare, KeyCode.U, "Box (U) · Paint or erase a rectangle", "框选 (U) · 拖框绘制或擦除", Mode: TileMode.Box),
        new("Fill", "填充", EditorIcons.FillDrip, KeyCode.G, "Fill (G) · Replace or erase connected tiles", "填充 (G) · 替换或擦除连通区域", Mode: TileMode.Fill),
        new("Pick", "取样", EditorIcons.EyeDropper, KeyCode.I, "Pick (I) · Return to the previous tool", "取样 (I) · 取样后恢复原工具", TileTool.Pick),
        new("Pan", "平移", EditorIcons.Hand, null, "Middle-drag to pan with any tool", "任意工具下按住中键拖动平移", TileTool.Pan)
    ];
    private static int[] _cells = [1];
    private static AssetRef<TileBase> _asset;
    internal static TileBase? Asset => _asset.Res;

    // Selecting or hovering a Project asset never changes serialized scene data.
    // Resolve a local slot on the target layer only when a stroke is committed.
    internal static void SelectAsset(TileBase tile)
    {
        SetSingle(int.MinValue);
        _asset = tile;
        Choose(TileTool.Paint);
    }

    internal static void BindAsset(Tilemap map)
    {
        if (Asset is { } tile) _cells[0] = map.GetTileValue(tile);
    }

    internal static int Width { get; private set; } = 1;
    internal static int Height { get; private set; } = 1;
    internal static int Value => _cells[0];
    internal static int At(int column, int row) => _cells[row % Height * Width + column % Width];
    internal static TileTool Tool { get; private set; }
    internal static bool Enabled;
    internal static string Hint = "";
    private static int _left = -1, _top = -1;
    // An eraser only needs a footprint. Sampling always updates the paint
    // stamp, even when returning to Erase, and cannot resize the eraser.
    internal static TileArea Eraser { get; private set; } = new(-1, -1, 1, 1);
    internal static TileArea PaletteSelection => Tool == TileTool.Erase
        ? Eraser : new(_left, _top, Width, Height);
    private static Guid _atlasId, _setId;
    private static int _columns, _rows;
    private static bool PickHeld => Input.IsCtrlPressed || Input.GetKey(KeyCode.SuperLeft) || Input.GetKey(KeyCode.SuperRight);
    private static TileTool _brush;
    internal static TileMode Mode { get; private set; }
    internal static TileAction Effective
    {
        get
        {
            if (Tool == TileTool.Pan) return new(TileTool.Pan);
            if (Tool == TileTool.Pick || PickHeld) return new(TileTool.Pick);
            if (Input.IsShiftPressed)
            {
                if (Tool == TileTool.Erase && Mode == TileMode.Freehand) return new(TileTool.Erase, TileMode.Box);
                if (Tool == TileTool.Paint && Mode != TileMode.Box) return new(TileTool.Erase, Mode);
            }
            return new(Tool, Mode);
        }
    }

    internal static void Choose(TileTool tool)
    {
        if (tool is TileTool.Paint or TileTool.Erase) _brush = tool;
        Tool = tool;
        Enabled = tool != TileTool.Pan;
        Hint = "";
    }

    internal static void Choose(TileMode mode)
    {
        Mode = mode;
        Choose(_brush);
    }

    internal static void EndPick()
    {
        if (Tool == TileTool.Pick) Choose(_brush);
    }

    private static long _lastRedoFrame = -1;

    internal static void Shortcuts()
    {
        if (Input.IsAltPressed || Input.GetMouseButton(1) || Input.GetMouseButton(2) ||
            ShortcutManager.IsRebinding || ContextMenu.IsOpen || Modal.IsOpen ||
            Origami.ActivePaper?.WantsCaptureKeyboard == true) return;
        // The editor already handles Cmd+Z and Cmd+Y globally. Offer the Mac redo
        // chord only over a drawing surface and leave custom bindings in charge.
        if (Input.IsShiftPressed)
        {
            if ((Input.GetKey(KeyCode.SuperLeft) || Input.GetKey(KeyCode.SuperRight)) &&
                !Input.IsCtrlPressed && !Input.GetMouseButton(0) && Input.GetKeyDown(KeyCode.Z) &&
                RuntimeUtils.IsMac() && _lastRedoFrame != Time.FrameCount && !Undo.IsContinuous &&
                ReferenceEquals(ShortcutManager.GetBinding("Global/Redo"), ShortcutManager.GetDefault("Global/Redo")) &&
                ShortcutManager.FindConflicts("", new ShortcutBinding(KeyCode.Z, ctrl: true, shift: true)).Count == 0)
            {
                _lastRedoFrame = Time.FrameCount;
                if (Undo.CanRedo) Undo.PerformRedo();
            }
            return;
        }
        if (PickHeld) return;
        if (Input.GetKeyDown(KeyCode.Escape))
        {
            if (Tool == TileTool.Pick) EndPick();
            else Enabled = false;
            return;
        }
        if (Input.GetMouseButton(0)) return;
        for (int i = 0; i < Buttons.Length; i++)
            if (Buttons[i].Key is KeyCode key && Input.GetKeyDown(key)) { Buttons[i].Select(); return; }
    }

    // Existing scenes and scripts can still use the procedural atlas. A fresh
    // layer waits for an explicit texture before enabling interactive painting.
    internal static bool NeedsAtlas(Tilemap map) => Asset == null && map.TileSet.IsExplicitNull && map.ActiveAtlas.IsExplicitNull && map.CellCount == 0;

    internal static bool SameSheet(Tilemap map) =>
        _setId == map.TileSet.AssetID && _atlasId == map.ActiveAtlas.AssetID && _columns == map.AtlasColumns && _rows == map.AtlasRows;

    internal static void SelectLayer(Tilemap map)
    {
        bool compatible = SameSheet(map);
        _setId = map.TileSet.AssetID;
        _atlasId = map.ActiveAtlas.AssetID;
        _columns = map.AtlasColumns;
        _rows = map.AtlasRows;
        if (!compatible) Eraser = new(-1, -1, 1, 1);
        if (Asset != null)
        {
            _cells[0] = int.MinValue;
            return;
        }
        if (compatible)
        {
            bool valid = true;
            for (int i = 0; valid && i < Width * Height; i++) valid = Available(_cells[i]);
            if (valid) return;
        }
        if (map.ActiveAtlas.IsExplicitNull && map.ActiveBrushes.Count > 0) SetSingle(map.ActiveBrushes[0]?.Id ?? 1);
        else { SetSingle(~0); _left = _top = 0; }

        bool Available(int cell)
        {
            if (cell <= 0) return cell == 0 || ~cell / _columns < _rows;
            for (int i = 0; i < map.ActiveBrushes.Count; i++)
                if (map.ActiveBrushes[i]?.Id == cell) return true;
            return false;
        }
    }

    private static void SetSingle(int value)
    {
        _asset = default;
        Width = Height = 1;
        _cells[0] = value;
        _left = _top = -1;
    }

    internal static void Terrain(int id)
    {
        if (id <= 0) return;
        if (Tool == TileTool.Erase) Eraser = new(-1, -1, 1, 1);
        else SetSingle(id);
        Choose(_brush);
    }

    internal static void Atlas(Tilemap map, int x0, int y0, int x1, int y1)
    {
        if (Math.Min(x0, x1) < 0 || Math.Min(y0, y1) < 0 ||
            Math.Max(x0, x1) >= map.AtlasColumns || Math.Max(y0, y1) >= map.AtlasRows) return;
        var area = TileArea.Between(x0, y0, x1, y1);
        if (area.Count > 4096) { Hint = "Select up to 4,096 cells."; return; }
        int top = Math.Min(y0, y1);
        if (Tool == TileTool.Erase)
        {
            Eraser = new(area.X, top, area.Width, area.Height);
            Choose(TileTool.Erase);
            return;
        }
        Resize(area);
        _left = area.X;
        _top = top;
        for (int row = 0; row < Height; row++)
            for (int col = 0; col < Width; col++)
                _cells[row * Width + col] = ~((_top + row) * map.AtlasColumns + _left + col);
        Choose(_brush);
    }

    internal static void Pick(Tilemap map, TileArea area)
    {
        EndPick();
        if (area.Count > 4096) { Hint = "Pick up to 4,096 cells."; return; }
        bool found = false;
        for (int i = 0; i < area.Count && !found; i++)
            found = map.GetCell(area.X + i % area.Width, area.Y - i / area.Width) != 0;
        if (!found) return;
        Resize(area);
        for (int i = 0; i < area.Count; i++)
            _cells[i] = map.GetCell(area.X + i % Width, area.Y - i / Width);
        _left = _top = -1;
        if (Width == 1 && Height == 1 && Value < 0)
        {
            if (~Value / map.AtlasColumns >= map.AtlasRows && map.GetTile(area.X, area.Y) is { } tile)
            {
                _asset = tile;
                Choose(_brush);
                Hint = DescribeCell(map, area.X, area.Y);
                return;
            }
            _left = ~Value % map.AtlasColumns;
            _top = ~Value / map.AtlasColumns;
        }
        Choose(_brush);
        if (area.Count == 1) Hint = DescribeCell(map, area.X, area.Y);
    }

    internal static string DescribeCell(Tilemap map, int x, int y)
    {
        static string Ui(string zh, string en) => TerrainPainter.Ui(zh, en);
        int id = map.GetCell(x, y);
        int tile = map.GetTileIndex(x, y);
        string match = id <= 0 ? Ui("手绘", "Manual") : Ui("无对应地形", "Unknown terrain");
        if (id > 0)
        {
            Span<int> rules = stackalloc int[2];
            foreach (var brush in map.ActiveBrushes)
            {
                if (brush == null || brush.Id != id) continue;
                int count = brush.GetMatchingRules(map, x, y, rules);
                match = brush.Name + " · " + (count > 0
                    ? Ui($"规则 #{rules[0]+1}", $"Rule #{rules[0]+1}")
                    : Ui($"默认 {brush.Mode}", $"Fallback {brush.Mode}"));
                if (count > 1)
                    match += Ui($"（遮蔽 #{rules[1]+1} 等 {count-1} 条）", $" (overrides #{rules[1]+1}, {count-1} more)");
                break;
            }
        }
        var renderer = map.GetComponent<TilemapRenderer>();
        float point = (renderer?.YSortOrigin ?? 0) + (map.GetTileData(x, y)?.YSortOrigin ?? 0);
        string sorting = renderer?.RenderMode == TilemapRenderer.Mode.Individual ? "Individual" : "Chunk";
        string cameras = "";
        if (map.GameObject.Scene is { } scene)
        {
            var active = new List<Camera>();
            scene.CollectEnabledCameras(active);
            foreach (var camera in active)
                cameras += " · " + camera.GameObject.Name + (TerrainPainter.IsYSorted(camera) ? " ✓Y" : " –Y");
        }
        return $"({x}, {y}) · {match} · #{tile} · {sorting} Y {point:0.###}" +
            (cameras.Length > 0 ? cameras : Ui(" · 无相机", " · No camera"));
    }

    private static void Resize(TileArea area)
    {
        _asset = default;
        Width = area.Width;
        Height = area.Height;
        if (_cells.Length < area.Count) _cells = new int[Width * Height];
    }
}

internal readonly record struct TileArea(int X, int Y, int Width, int Height)
{
    internal long Count => (long)Width * Height;
    internal static TileArea Between(int x, int y, int u, int v) =>
        new(Math.Min(x, u), Math.Max(y, v), Span(x, u), Span(y, v));
    private static int Span(int a, int b) => (int)Math.Min(int.MaxValue, Math.Abs((long)a - b) + 1);
}

// Plan the complete region before changing any cell. A multi-tile stamp repeats
// from the clicked cell in both directions, with gaps leaving existing cells intact.
internal static class TileFill
{
    internal static bool Apply(Tilemap map, int x, int y, bool erase)
    {
        if (erase || TileTools.Width * TileTools.Height == 1)
            return map.FloodFill(x, y, erase ? 0 : TileTools.Value);
        var edits = new Dictionary<(int x, int y), int>();
        if (!Plan(map, x, y, false, 65536, edits, [])) return false;
        foreach (var entry in edits)
            map.SetCell(entry.Key.x, entry.Key.y, entry.Value);
        return true;
    }

    internal static bool Plan(Tilemap map, int x, int y, bool erase, int limit,
        Dictionary<(int, int), int> edits, List<(int x, int y)> queue)
    {
        queue.Clear();
        int source = map.GetCell(x, y);
        if (erase ? source == 0 : TileTools.Width * TileTools.Height == 1 && source == TileTools.Value) return false;
        Visit(x, y);
        for (int i = 0; i < queue.Count; i++)
        {
            var (u, v) = queue[i];
            Visit(u - 1, v);
            Visit(u + 1, v);
            Visit(u, v - 1);
            Visit(u, v + 1);
            if (queue.Count > limit) { edits.Clear(); return false; }
        }
        return true;

        void Visit(int a, int b)
        {
            if (map.GetCell(a, b) != source || !edits.TryAdd((a, b), 0)) return;
            queue.Add((a, b));
            if (erase) return;
            int col = (a - x) % TileTools.Width, row = (y - b) % TileTools.Height;
            int value = TileTools.At(col < 0 ? col + TileTools.Width : col, row < 0 ? row + TileTools.Height : row);
            edits[(a, b)] = value == 0 ? source : value;
        }
    }
}

// One pointer gesture owns exactly one undo record. Box and pick commit only on release.
internal sealed class TileGesture
{
    private Tilemap? _map;
    private TerrainPainter.Stroke? _undo;
    private int _x, _y, _lastX, _lastY;
    internal TileAction Action { get; private set; }
    internal bool Active => _map is { IsDisposed: false };
    internal TileArea Area(int x, int y)
    {
        if (Action.Tool == TileTool.Pick || Action.IsBox) return TileArea.Between(_x, _y, x, y);
        if (Action.IsFill) return new TileArea(_x, _y, 1, 1);
        return Action.StampAt(_lastX, _lastY);
    }

    internal void Begin(Tilemap map, TileAction action, int x, int y)
    {
        Finish();
        Action = action;
        _map = map;
        _x = _lastX = x;
        _y = _lastY = y;
        TileTools.Hint = "";
        if (action.Tool == TileTool.Pick || action.IsBox) return;
        if (!action.Erasing) TileTools.BindAsset(map);
        _undo = new TerrainPainter.Stroke(map, action);
        if (!action.IsFill) Stamp(x, y);
        else if (!TileFill.Apply(map, x, y, action.Erasing))
            TileTools.Hint = action.Erasing
                ? TerrainPainter.Ui("请选择有图块的连通区域，最多 65,536 格", "Choose connected tiles, up to 65,536 cells.")
                : TerrainPainter.Ui("未更改。请检查图块、区域边界和 65,536 格上限", "No change. Check tiles, gaps or the 65,536-cell limit.");
    }

    internal void Drag(int x, int y)
    {
        if (_map is not { IsDisposed: false } || Action.Tool == TileTool.Pick || Action.Mode != TileMode.Freehand) return;
        var (_, _, w, h) = Action.StampAt(x, y);
        // Advance by whole stamp widths to avoid overwriting the preceding pattern.
        long dx = Math.Abs((long)x - _lastX) / w, dy = Math.Abs((long)y - _lastY) / h;
        if (dx + dy == 0) return;
        if ((dx + dy) * w * h > 65536) { Finish(); return; }
        if (w == 1 && h == 1)
        {
            _map.PaintLine(_lastX, _lastY, x, y, Action.Erasing ? 0 : TileTools.Value);
            _lastX = x;
            _lastY = y;
            return;
        }
        long error = dx - dy;
        for (long i = 0; i < dx + dy; i++)
        {
            if (error > 0) { _lastX += x.CompareTo(_lastX) * w; error -= 2 * dy; }
            else { _lastY += y.CompareTo(_lastY) * h; error += 2 * dx; }
            Stamp(_lastX, _lastY);
        }
    }

    private void Stamp(int x, int y) => Apply(Action.StampAt(x, y));

    private void Apply(TileArea area)
    {
        if (area.Count > 65536) { TileTools.Hint = "Box limit is 65,536 cells."; return; }
        bool erase = Action.Erasing;
        for (int row = 0; row < area.Height; row++)
            for (int col = 0; col < area.Width; col++)
            {
                int value = erase ? 0 : TileTools.At(col, row);
                if (value != 0 || erase) _map!.SetCell(area.X + col, area.Y - row, value);
            }
    }

    internal void End(int x, int y)
    {
        if (_map is { IsDisposed: false })
        {
            if (Action.Tool == TileTool.Pick) TileTools.Pick(_map, Area(x, y));
            else if (Action.IsBox)
            {
                // Like Unity's Box tool, the modifier on release decides which operation to commit.
                if (!Action.Erasing) TileTools.BindAsset(_map);
                _undo = new TerrainPainter.Stroke(_map, Action);
                Apply(Area(x, y));
            }
            else Drag(x, y);
        }
        Finish();
    }

    internal void Finish()
    {
        if (Active && Action.Tool == TileTool.Pick) TileTools.EndPick();
        if (_map is { IsDisposed: false }) _undo?.Commit(_map);
        _undo = null;
        _map = null;
    }
}
