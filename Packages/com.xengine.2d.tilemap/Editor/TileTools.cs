// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Editor.Core;
using XEngine.OrigamiUI;
using XEngine.Runtime;

namespace XEngine.Tilemaps.Editor;

internal enum TileTool { Paint, Box, Pick, Erase, BoxErase, Fill, Pan }

// Both the palette and the scene anchor a stamp at its top left. Store logical
// cells (including terrain IDs), so a picked shape reconnects at its destination.
internal static class TileTools
{
    internal static readonly string[] Names = ["Paint", "Box", "Pick", "Erase", "Box Erase", "Fill", "Pan"];
    private static readonly string[] ChineseNames = ["画笔", "框填", "取样", "橡皮", "框擦", "填充", "平移"];
    internal static string Label(int index) => TerrainPainter.Ui(ChineseNames[index], Names[index]);
    internal static readonly string[] Hints =
    [
        "Paint (B)   Shift: erase   Ctrl / Cmd: pick", "Box fill (U)   Shift: erase rectangle", "Pick a tile or rectangle (I)",
        "Erase (D)   Shift: erase rectangle", "Erase a rectangle on release", "Flood fill (G)", "Pan the board"
    ];
    private static readonly (KeyCode key, TileTool tool)[] Keys =
    [
        (KeyCode.B, TileTool.Paint), (KeyCode.U, TileTool.Box), (KeyCode.I, TileTool.Pick),
        (KeyCode.D, TileTool.Erase), (KeyCode.G, TileTool.Fill)
    ];
    private static int[] _cells = [1];
    internal static int Width { get; private set; } = 1;
    internal static int Height { get; private set; } = 1;
    internal static int Value => _cells[0];
    internal static int At(int column, int row) => _cells[row % Height * Width + column % Width];
    internal static TileTool Tool { get; private set; }
    internal static bool Enabled;
    internal static string Hint = "";
    internal static int Left { get; private set; } = -1;
    internal static int Top { get; private set; } = -1;
    private static Guid _atlasId;
    private static int _columns, _rows;
    private static bool PickHeld => Input.IsCtrlPressed || Input.GetKey(KeyCode.SuperLeft) || Input.GetKey(KeyCode.SuperRight);
    internal static TileTool Effective => Tool switch
    {
        not TileTool.Pan when PickHeld => TileTool.Pick,
        TileTool.Erase when Input.IsShiftPressed => TileTool.BoxErase,
        TileTool.Paint when Input.IsShiftPressed => TileTool.Erase,
        _ => Tool
    };

    internal static void Choose(TileTool tool)
    {
        Tool = tool;
        Enabled = tool != TileTool.Pan;
        Hint = "";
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
        if (Input.GetKeyDown(KeyCode.Escape)) { Enabled = false; return; }
        if (Input.GetMouseButton(0)) return;
        for (int i = 0; i < Keys.Length; i++)
            if (Input.GetKeyDown(Keys[i].key)) { Choose(Keys[i].tool); return; }
    }

    // Existing scenes and scripts can still use the procedural atlas. A fresh
    // layer waits for an explicit texture before enabling interactive painting.
    internal static bool NeedsAtlas(TerrainTilemap map) => map.Atlas.IsExplicitNull && map.CellCount == 0;

    internal static bool SameSheet(TerrainTilemap map) =>
        _atlasId == map.Atlas.AssetID && _columns == map.AtlasColumns && _rows == map.AtlasRows;

    internal static void SelectLayer(TerrainTilemap map)
    {
        bool compatible = SameSheet(map);
        _atlasId = map.Atlas.AssetID;
        _columns = map.AtlasColumns;
        _rows = map.AtlasRows;
        if (compatible)
        {
            bool valid = true;
            for (int i = 0; valid && i < Width * Height; i++) valid = Available(_cells[i]);
            if (valid) return;
        }
        if (map.Atlas.IsExplicitNull && map.Brushes.Count > 0) SetSingle(map.Brushes[0]?.Id ?? 1);
        else { SetSingle(~0); Left = Top = 0; }

        bool Available(int cell)
        {
            if (cell <= 0) return cell == 0 || ~cell / _columns < _rows;
            for (int i = 0; i < map.Brushes.Count; i++)
                if (map.Brushes[i]?.Id == cell) return true;
            return false;
        }
    }

    private static void SetSingle(int value)
    {
        Width = Height = 1;
        _cells[0] = value;
        Left = Top = -1;
    }

    internal static void Terrain(int id)
    {
        if (id <= 0) return;
        SetSingle(id);
        Arm();
    }

    internal static void Atlas(TerrainTilemap map, int x0, int y0, int x1, int y1, bool fromPalette = false)
    {
        if (Math.Min(x0, x1) < 0 || Math.Min(y0, y1) < 0 ||
            Math.Max(x0, x1) >= map.AtlasColumns || Math.Max(y0, y1) >= map.AtlasRows) return;
        if (!Resize(x0, y0, x1, y1)) return;
        Left = Math.Min(x0, x1);
        Top = Math.Min(y0, y1);
        for (int row = 0; row < Height; row++)
            for (int col = 0; col < Width; col++)
                _cells[row * Width + col] = ~((Top + row) * map.AtlasColumns + Left + col);
        // Selecting an area in the palette sets the eraser footprint, too.
        if (fromPalette && Tool == TileTool.Erase) Choose(TileTool.Erase);
        else Arm();
    }

    internal static void Pick(TerrainTilemap map, TileArea area)
    {
        if (area.Count > 4096) { Hint = "Pick up to 4,096 cells."; return; }
        bool found = false;
        for (int i = 0; i < area.Count && !found; i++)
            found = map.GetCell(area.X + i % area.Width, area.Y - i / area.Width) != 0;
        if (!found || !Resize(area.X, area.Y, area.X + area.Width - 1, area.Y - area.Height + 1)) return;
        for (int i = 0; i < area.Count; i++)
            _cells[i] = map.GetCell(area.X + i % Width, area.Y - i / Width);
        Left = Top = -1;
        if (Width == 1 && Height == 1 && Value < 0)
        {
            Left = ~Value % map.AtlasColumns;
            Top = ~Value / map.AtlasColumns;
        }
        Arm();
    }

    private static bool Resize(int x0, int y0, int x1, int y1)
    {
        var area = TileArea.Between(x0, y0, x1, y1);
        if (area.Count > 4096) { Hint = "Select up to 4,096 cells."; return false; }
        Width = area.Width;
        Height = area.Height;
        if (_cells.Length < area.Count) _cells = new int[Width * Height];
        return true;
    }

    private static void Arm()
    {
        if (Tool is TileTool.Pan or TileTool.Pick or TileTool.Erase or TileTool.BoxErase || (Tool == TileTool.Fill && Width * Height > 1))
            Choose(TileTool.Paint);
        Enabled = true;
        Hint = "";
    }
}

internal readonly record struct TileArea(int X, int Y, int Width, int Height)
{
    internal long Count => (long)Width * Height;
    internal static TileArea Between(int x, int y, int u, int v) =>
        new(Math.Min(x, u), Math.Max(y, v), Span(x, u), Span(y, v));
    private static int Span(int a, int b) => (int)Math.Min(int.MaxValue, Math.Abs((long)a - b) + 1);
}

// One pointer gesture owns exactly one undo record. Box and pick commit only on release.
internal sealed class TileGesture
{
    private TerrainTilemap? _map;
    private TerrainPainter.Stroke? _undo;
    private int _x, _y, _lastX, _lastY;
    internal TileTool Tool { get; private set; }
    internal bool Active => _map is { IsDisposed: false };
    internal bool Erasing => Tool is TileTool.Erase or TileTool.BoxErase || (Tool == TileTool.Box && Input.IsShiftPressed);
    internal TileArea Area(int x, int y)
    {
        if (Active && Tool is TileTool.Pick or TileTool.Box or TileTool.BoxErase) return TileArea.Between(_x, _y, x, y);
        if (Active && Tool is TileTool.Paint or TileTool.Erase) (x, y) = (_lastX, _lastY);
        return new TileArea(x, y, TileTools.Width, TileTools.Height);
    }

    internal void Begin(TerrainTilemap map, TileTool tool, int x, int y)
    {
        Finish();
        Tool = tool;
        _map = map;
        _x = _lastX = x;
        _y = _lastY = y;
        TileTools.Hint = "";
        if (tool == TileTool.Pick) return;
        if (tool is TileTool.Box or TileTool.BoxErase) return;
        _undo = new TerrainPainter.Stroke(map, tool);
        if (tool is TileTool.Paint or TileTool.Erase) Stamp(x, y);
        if (tool == TileTool.Fill)
        {
            if (TileTools.Width * TileTools.Height != 1) TileTools.Hint = "Fill needs one tile or terrain.";
            else if (!map.FloodFill(x, y, TileTools.Value)) TileTools.Hint = "No change. Check for gaps or a region over 65,536 cells.";
        }
    }

    internal void Drag(int x, int y)
    {
        if (_map is not { IsDisposed: false } || Tool is not (TileTool.Paint or TileTool.Erase)) return;
        int w = TileTools.Width, h = TileTools.Height;
        // Advance by whole stamp widths to avoid overwriting the preceding pattern.
        long dx = Math.Abs((long)x - _lastX) / w, dy = Math.Abs((long)y - _lastY) / h;
        if (dx + dy == 0) return;
        if ((dx + dy) * w * h > 65536) { Finish(); return; }
        if (w == 1 && h == 1)
        {
            _map.PaintLine(_lastX, _lastY, x, y, Erasing ? 0 : TileTools.Value);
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

    private void Stamp(int x, int y) => Apply(new TileArea(x, y, TileTools.Width, TileTools.Height));

    private void Apply(TileArea area)
    {
        if (area.Count > 65536) { TileTools.Hint = "Box limit is 65,536 cells."; return; }
        bool erase = Erasing;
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
            if (Tool == TileTool.Pick) TileTools.Pick(_map, Area(x, y));
            else if (Tool is TileTool.Box or TileTool.BoxErase)
            {
                // Like Unity's Box tool, the modifier on release decides which operation to commit.
                _undo = new TerrainPainter.Stroke(_map, Erasing ? TileTool.BoxErase : TileTool.Box);
                Apply(Area(x, y));
            }
            else Drag(x, y);
        }
        Finish();
    }

    internal void Finish()
    {
        if (_map is { IsDisposed: false }) _undo?.Commit(_map);
        _undo = null;
        _map = null;
    }
}
