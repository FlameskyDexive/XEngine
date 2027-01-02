// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Echo.Cloning;
using XEngine.Editor;
using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.Events;
using XEngine.Quill;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;
using XEngine.Vector.Geometry;
using XEngine.Vector.Spatial;

namespace XEngine.Tilemaps.Editor;

/// <summary>Dockable terrain and exact-tile brush with one undo record per stroke.</summary>
public sealed partial class TerrainPainter : DockPanel
{
    private Tilemap? _map;
    private Grid? _selectedGrid;
    private readonly TileGesture _gesture = new();
    private readonly TilePreview _preview = new();
    private float _zoom = 32;
    private Float2 _center, _extent, _pointer;
    private enum PanMode { None, Hand, Board, Palette, WaitForLeftRelease }
    private PanMode _pan;
    private TileAction? _pressAction;
    private bool _hover;
    private static bool Chinese => EditorSettings.Instance.Locale.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
    internal static string Ui(string zh, string en) => Chinese ? zh : en;
    private int _boardId, _paletteId;
    private Guid _shownAtlas;
    private string? _atlasFile;

    /// <inheritdoc/>
    public override string Title => "Tile Palette";
    /// <inheritdoc/>
    public override Float2 MinimumSize => new(420, 315);

    /// <summary>Open the painter for the currently selected terrain layer.</summary>
    [MenuItem("Window/2D/Tile Palette", priority: 42)]
    public static void Open() => EditorApplication.Instance?.OpenPanel(typeof(TerrainPainter));

    /// <inheritdoc/>
    public override void OnClosed() => Finish();

    private void Finish()
    {
        _gesture.Finish();
        _pressAction = null;
        _pan = PanMode.None;
        _selecting = false;
        _paintingProperties = false;
        _painted.Clear();
        CancelRuleStroke();
    }

    private static void Button(Paper paper, string id, string text, float width, string tip, Action action, bool active = false)
    {
        paper.Box(id).Size(width, 25).Rounded(4).Clip()
            .BackgroundColor(active ? EditorTheme.Selected : EditorTheme.Hover)
            .Text(text, EditorTheme.DefaultFont!).FontSize(EditorTheme.FontSize)
            .TextColor(EditorTheme.Ink500).Alignment(TextAlignment.MiddleCenter)
            .Tooltip(tip).OnClick(action, static (callback, _) => callback());
    }

    private void HistoryButton(Paper paper, bool redo, float width)
    {
        bool enabled = (redo ? Undo.CanRedo : Undo.CanUndo) && !_gesture.Active && !Undo.IsContinuous;
        string label = redo ? Ui("重做", "Redo") : Ui("撤销", "Undo");
        var button = paper.Box(redo ? "tile_redo" : "tile_undo").Size(width, 25).Rounded(4)
            .BackgroundColor(enabled ? EditorTheme.Hover : EditorTheme.Glass)
            .Text(label, EditorTheme.DefaultFont!).FontSize(EditorTheme.FontSizeSmall)
            .TextColor(enabled ? EditorTheme.Ink500 : EditorTheme.Ink300).Alignment(TextAlignment.MiddleCenter);
        if (enabled) button.OnClick(redo, static (forward, e) =>
        {
            if (e.Button != PaperMouseBtn.Left || Application.IsPlaying || Undo.IsContinuous) return;
            if (forward) Undo.PerformRedo();
            else Undo.PerformUndo();
        });
        if (paper.IsElementHovered(button._handle.Data.ID))
        {
            var binding = ShortcutManager.GetBinding(redo ? "Global/Redo" : "Global/Undo");
            string keys = ShortcutManager.GetDisplayString(binding);
            button.Tooltip(label + "   " + keys, redo ? Undo.RedoDescription : Undo.UndoDescription);
        }
    }

    /// <inheritdoc/>
    public override void OnGUI(Paper paper, float width, float height)
    {
        // Keep the last drawing target while browsing assets in Project.
        if (Selection.ActiveObject is GameObject { IsDisposed: false } selected)
            _selectedGrid = selected.GetComponent<Grid>();
        var map = Selection.ActiveObject switch
        {
            GameObject go when !go.IsDisposed && go.GetComponent<Tilemap>() is { IsDisposed: false } found => found,
            Tilemap layer when !layer.IsDisposed => layer,
            _ when _selectedGrid is { IsDisposed: false } && _map is { IsDisposed: false } &&
                _map.LayoutGrid != _selectedGrid => null,
            _ => _map
        };
        if (map is not { IsDisposed: false } || !ReferenceEquals(map.GameObject.Scene, Scene.Current)) map = null;
        if (map != null) _selectedGrid = null;
        if (!ReferenceEquals(_map, map) || (map is not null && (_shownAtlas != map.ActiveAtlas.AssetID || !TileTools.SameSheet(map))))
        {
            Finish();
            if (!ReferenceEquals(_map, map) || _panel == Panel.Rules)
            {
                _panel = Panel.None;
                TileTools.Hint = "";
            }
            _map = map;
            _paletteScroll = default;
            if (map is not null)
            {
                TileTools.SelectLayer(map);
                _atlas = !map.ActiveAtlas.IsExplicitNull || TileTools.Value < 0;
                _expanded = false;
                _checkedTexture = null;
                _shownAtlas = map.ActiveAtlas.AssetID;
                _atlasFile = _shownAtlas == Guid.Empty ? null :
                    System.IO.Path.GetFileName(EditorAssetBackend.Instance?.GuidToPath(_shownAtlas));
            }
        }
        if (Application.IsPlaying)
        {
            Finish();
            Origami.Label(paper, "tile_play", "Stop Play to edit the map.").Show();
            return;
        }
        using (paper.Row("tile_layers").Width(width).Height(37).ChildTop(6).ChildLeft(7).RowBetween(6).Enter())
        {
            bool narrow = width < 550;
            float historyWidth = narrow ? 41 : 51;
            float layerWidth = narrow ? 64 : 83, atlasWidth = narrow ? 98 : 114;
            float targetWidth = width - layerWidth - (map == null ? 0 : atlasWidth + 6) - 2 * historyWidth - 32;
            string? file = width >= 640 && !string.IsNullOrEmpty(_atlasFile) ? "    ·    " + _atlasFile : null;
            Button(paper, "tile_target", map is null ? Ui("选择图层…", "Select Tilemap...") :
                (narrow ? "" : Ui("图层    /    ", "Layer    /    ")) + map.GameObject.Name + file + "    ...",
                targetWidth, Ui("切换图层", "Change active layer"), OpenLayers);
            Button(paper, "tile_new", Ui("+ 图层", "+ Layer"), layerWidth, Ui("在上方新建图层", "Create a layer above this one"), NewLayer);
            if (map != null && !map.TileSet.IsExplicitNull)
                Button(paper, "tile_set", "TileSet", atlasWidth, Ui("编辑共享 TileSet", "Edit shared TileSet"), SelectTileSet);
            else if (map != null)
                Button(paper, "tile_choose", Ui("选择图集…", "Choose atlas..."), atlasWidth,
                    _atlasFile ?? Ui("选择 Project 里的纹理", "Pick a texture from Project"), ChooseTexture);
            HistoryButton(paper, false, historyWidth);
            HistoryButton(paper, true, historyWidth);
        }
        if (map is null)
        {
            Finish();
            if (Scene.Current == null)
                Origami.Label(paper, "tile_scene", Ui("请先打开场景", "Open a scene first.")).Show();
            else AtlasDropZone(paper, null, width, height - 37);
            return;
        }

        bool dropping = DragDrop.Payload is AssetDragPayload && (DragDrop.IsDragging || DragDrop.IsDropFrame);
        if (dropping || TileTools.NeedsAtlas(map))
        {
            Finish();
            if (dropping) AtlasDropZone(paper, map, width, height - 37);
            else
            {
                // A blank layer can be aligned with the rest of the scene before importing artwork.
                if (_panel != Panel.Grid) _panel = Panel.None;
                AtlasDropZone(paper, map, width, height - (_panel == Panel.Grid ? 128 : 97));
                PaletteActions(paper, map, width, empty: true);
                Hint(paper, width);
            }
            return;
        }

        if (DrawReview(paper, "tile_remap", (EngineObject?)map.TileSet.Res ?? map)) return;
        UpdateMiddlePan(paper);
        if ((_gesture.Active || _pressAction.HasValue || _paintingProperties || _selecting || _drawingRules) && Input.GetKeyDown(KeyCode.Escape))
        {
            Finish();
            TileTools.EndPick();
        }
        else if (_pan == PanMode.None && (paper.IsElementHovered(_boardId) || paper.IsElementHovered(_paletteId))) TileTools.Shortcuts();
        using (paper.Row("tile_tools").Width(width).Height(31).ColBetween(3).Enter())
        {
            float buttonWidth = Math.Min(78, (width - 99) / TileTools.Buttons.Length);
            for (int i = 0; i < TileTools.Buttons.Length; i++)
            {
                var button = TileTools.Buttons[i];
                paper.Box(button.Name).Size(buttonWidth, 25).Rounded(4).Margin(i == 0 ? 7 : button.StartsGroup ? 13 : 3, 0, 0, 0)
                    .BackgroundColor(button.Selected ? EditorTheme.Selected : EditorTheme.Hover)
                    .Text(button.Label, EditorTheme.DefaultFont!)
                    .FontSize(width < 500 ? EditorTheme.FontSizeSmall : EditorTheme.FontSize).TextColor(EditorTheme.Ink500)
                    .Alignment(TextAlignment.MiddleCenter).Tooltip(button.Hint).OnClick(button, SelectTool);
            }
            Button(paper, "tile_home", "1:1", 44, Ui("重置缩放和位置", "Reset zoom and position"), Home);
        }
        float controls = _panel == Panel.None ? 31 : _panel == Panel.Rules ? 93 : 62;
        float strip = _atlas ? (_expanded ? height - 132 - controls : Math.Clamp(height * .32f - 31, 54, 230)) : 50;
        Palette(paper, map, width, strip);
        PaletteActions(paper, map, width);
        if (_panel == Panel.Rules) DrawPeerTools(paper, map, width);
        if (_atlas && _expanded) { Hint(paper, width); return; }
        _extent = new Float2(width, Math.Max(24, height - strip - controls - 128));
        paper.Box("tile_board").Width(_extent.X).Height(_extent.Y).Clip()
            .Cursor(_pan is PanMode.Board or PanMode.Hand ? PaperCursor.Grabbing :
                TileTools.Tool == TileTool.Pan ? PaperCursor.Grab : PaperCursor.Default)
            .OnPress(Press).OnRelease(Release).OnClick(Click).OnRightClick(Erase).OnDragStart(BeginDrag).OnDragging(Drag)
            .OnDragEnd(EndDrag).OnScroll(Zoom)
            .OnPostLayout((handle, rect) =>
            {
                _boardId = handle.Data.ID;
                BeginMiddlePan(paper, rect, PanMode.Board);
                _pointer = paper.PointerPos - rect.Min;
                _hover = paper.IsElementHovered(_boardId) && !Modal.IsOpen && !DragDrop.IsDragging;
                paper.Draw(ref handle, DrawBoard);
            });
        Hint(paper, width);
    }

    private void Hint(Paper paper, float width)
    {
        string text = TileTools.Hint.Length != 0 ? TileTools.Hint :
            _panel is Panel.Terrain or Panel.Rules && _map?.LayoutGrid?.Layout == GridLayout.Hexagon ?
                Ui("六边形地图仍按方格接边。16、47 和手绘规则使用四边四角。", "Hex grid terrains still use four edges and four corners for 16, 47 and painted rules.") :
            _panel != Panel.None ? PanelHint() :
            _map is { AtlasColumns: 1, AtlasRows: 1 } && _checkedTexture != null && _suggested != (1, 1) ?
                Ui("当前整张图只有一格。点上方蓝色切片按钮拆成图块", "One tile covers the image. Click the blue Slice button to split it.") :
            _atlas && _expanded ? Ui("左键拖选图块    ·    中键平移    ·    滚轮上下滚动    ·    Shift + 滚轮左右滚动",
                "Drag to select    ·    Middle-drag to pan    ·    Wheel scrolls    ·    Shift + wheel moves across") :
            TileTools.Tool == TileTool.Pick ? Ui("取样   ·   单击或拖框取样，完成后恢复原工具。Esc 取消", "Pick a tile or drag for a stamp. Esc cancels.") :
            TileTools.Tool == TileTool.Pan ? Ui("平移   ·   左键拖动画板。使用其他工具时也可以按住中键平移", "Pan with the left button, or middle-drag with any tool.") :
            TileTools.Mode == TileMode.Box ? TileTools.Tool == TileTool.Erase
                ? Ui("橡皮 + 框选   ·   拖出红框，松开擦除框内图块。Esc 取消", "Erase + Box   ·   Drag to erase a rectangle. Esc cancels.")
                : Ui("画笔 + 框选   ·   拖框铺砖。松开前按住 Shift 可擦除", "Paint + Box   ·   Drag to fill. Hold Shift on release to erase.") :
            TileTools.Mode == TileMode.Fill ? TileTools.Tool == TileTool.Erase
                ? Ui("橡皮 + 填充   ·   单击擦除上下左右相连的同种图块", "Erase + Fill   ·   Click to erase matching connected tiles.")
                : Ui("画笔 + 填充   ·   单击替换连通区域或填满封闭空白。Shift 临时擦除", "Paint + Fill   ·   Click a connected area or enclosed gap. Shift to erase.") :
            TileTools.Tool == TileTool.Erase ? Ui("橡皮 + 自由   ·   拖动擦除，Shift 拖框擦除。在图集中拖选可改大小", "Erase + Free   ·   Drag to erase. Shift to erase a box.") :
            _atlas && _map is { CellCount: 0 } ?
                Ui("选图块后在下方方格里画，或点「自动地形」选接边画笔", "Pick a tile and paint on the grid, or choose Terrains for auto-tiling.") :
            width >= 570 ? Ui("B 画笔    D 橡皮     |     P 自由    U 框选    G 填充     |     I 取样    中键 平移    Shift 擦除",
                "B Paint    D Erase     |     P Free    U Box    G Fill     |     I Pick    MMB Pan    Shift Erase") :
                Ui("B 画笔    D 橡皮    P 自由    U 框选    G 填充    I 取样    中键 平移", "B Paint    D Erase    P Free    U Box    G Fill    I Pick    MMB Pan");
        paper.Box("tile_hint").Size(width, 26).Tooltip(text).Clip().Text(text, EditorTheme.DefaultFont!)
            .FontSize(EditorTheme.FontSizeSmall).TextColor(EditorTheme.Ink500).Alignment(TextAlignment.MiddleCenter);
    }

    private void OpenLayers() => ContextMenu.ShowAtPointer(Layers);

    private void Layers(ContextBuilder menu)
    {
        if (Scene.Current is not { } scene) return;
        foreach (var layer in scene.FindObjectsOfType<Tilemap>())
        {
            if (layer is not { IsDisposed: false }) continue;
            menu.Item($"{layer.GameObject.Name}   ·   Order {layer.GetComponent<TilemapRenderer>()?.SortingOrder ?? layer.SortingOrder}", () => Activate(layer),
                on: ReferenceEquals(layer, _map));
        }
        menu.Separator();
        menu.Item("New Tilemap", NewLayer);
    }

    private void Activate(Tilemap map)
    {
        if (map.IsDisposed || !ReferenceEquals(map.GameObject.Scene, Scene.Current)) return;
        Finish();
        Selection.Select(map.GameObject);
        TileTools.SelectLayer(map);
    }

    private void SelectTileSet()
    {
        Finish();
        if (_map is { IsDisposed: false } && _map.TileSet.Res is { } set) TilemapInspector.SelectTileSet(set);
    }

    private void NewLayer() => CreateLayer();

    private Tilemap? CreateLayer()
    {
        if (Scene.Current is null || Application.IsPlaying) return null;
        var source = _map is { IsDisposed: false } ? _map : null;
        var previous = source?.GetComponent<TilemapRenderer>();
        int order = (previous?.SortingOrder ?? source?.SortingOrder ?? -1) + 1;
        var parent = source?.GameObject.Parent;
        if (source == null)
        {
            var gridParent = Selection.ActiveObject is GameObject { IsDisposed: false } selected
                ? selected.GetComponentInParent<Grid>() : _selectedGrid;
            if (gridParent is { IsDisposed: false } && ReferenceEquals(gridParent.GameObject.Scene, Scene.Current))
                parent = gridParent.GameObject;
        }
        var map = TilemapInspector.CreateLayer(parent, source == null ? "Tilemap" : $"Tilemap {order}",
            createGrid: source == null);
        var go = map.GameObject;
        var renderer = go.GetComponent<TilemapRenderer>()!;
        renderer.SortingOrder = order;
        if (source != null)
        {
            go.Transform.LocalPosition = source.Transform.LocalPosition;
            go.Transform.LocalRotation = source.Transform.LocalRotation;
            go.Transform.LocalScale = source.Transform.LocalScale;
            renderer.SortingLayer = previous?.SortingLayer ?? source.SortingLayer;
            renderer.RenderMode = previous?.RenderMode ?? TilemapRenderer.Mode.Chunk;
            renderer.YSortOrigin = previous?.YSortOrigin ?? 0;
            map.TileSet = source.TileSet;
            if (map.TileSet.IsExplicitNull && !source.Atlas.IsExplicitNull)
            {
                map.Atlas = source.Atlas;
                map.Columns = source.Columns;
                map.Rows = source.Rows;
                map.AtlasLayout = source.AtlasLayout;
                map.Brushes = Cloner.Clone(source.Brushes);
            }
            if (source.GetComponent<Grid>() is { IsDisposed: false } grid)
            {
                var copy = go.AddComponent<Grid>();
                copy.Layout = grid.Layout;
                copy.CellSize = grid.CellSize;
            }
        }
        Activate(map);
        EditorSceneManager.MarkDirty();
        return map;
    }

    private void SelectTool(TileButton button, ClickEvent e)
    {
        if (_map is { IsDisposed: false } && !Selection.IsSelected(_map.GameObject)) Activate(_map);
        if (PropertyMode || _panel == Panel.Rules) SetPanel(Panel.None);
        button.Select();
    }

    private void Home() { _center = default; _zoom = 32; }

    // Paper's drag callbacks only track the left button. Hit-test the current
    // layout on middle-down since hover still describes the previous frame.
    private void BeginMiddlePan(Paper paper, Rect r, PanMode target)
    {
        if (!paper.IsPointerPressed(PaperMouseBtn.Middle) || Modal.IsOpen || ContextMenu.IsOpen || DragDrop.IsDragging)
            return;
        var p = paper.PointerPos;
        if (p.X < r.Min.X || p.X >= r.Max.X || p.Y < r.Min.Y || p.Y >= r.Max.Y) return;
        Finish();
        _pan = target;
    }

    private void UpdateMiddlePan(Paper paper)
    {
        if (_pan is PanMode.None or PanMode.Hand) return;
        if (paper.IsPointerPressed(PaperMouseBtn.Middle)) { _pan = PanMode.None; return; }
        if (!paper.IsPointerDown(PaperMouseBtn.Middle))
        {
            // A left click that overlapped the pan may still be waiting for dispatch.
            _pan = paper.IsPointerDown(PaperMouseBtn.Left) || paper.IsPointerReleased(PaperMouseBtn.Left)
                ? PanMode.WaitForLeftRelease : PanMode.None;
            return;
        }
        if (_pan == PanMode.Board) PanBoard(paper.PointerDelta);
        else if (_pan == PanMode.Palette)
            _paletteScroll -= new Float2(paper.PointerDelta.X / _stride, paper.PointerDelta.Y / _thumb);
    }

    private void PanBoard(Float2 delta) => _center += new Float2(-delta.X, delta.Y) / _zoom;

    private Float2 Local(Float2 position) => new(_center.X + (position.X - _extent.X / 2) / _zoom,
        _center.Y - (position.Y - _extent.Y / 2) / _zoom);

    private (int, int) Cell(Float2 position)
    {
        var p = Local(position);
        return ((int)MathF.Floor(p.X), (int)MathF.Floor(p.Y));
    }

    private void Zoom(ScrollEvent e)
    {
        if (_pan != PanMode.None || _gesture.Active) return;
        var anchor = Local(e.RelativePosition);
        _zoom = Math.Clamp(_zoom * (e.Delta > 0 ? 1.25f : 0.8f), 12f, 96f);
        _center += anchor - Local(e.RelativePosition);
        e.StopPropagation();
    }

    // A click may be dispatched after Ctrl/Cmd is up. Keep the action that
    // owned the press so a temporary pick can never fall through to a stroke.
    private void Press(ClickEvent e) => _pressAction = _pan == PanMode.None ? TileTools.Effective : null;
    private void Release(ClickEvent e) => _pressAction = null;

    private void Click(ClickEvent e)
    {
        if (e.Button != PaperMouseBtn.Left || _pressAction is not { } action || action.Tool == TileTool.Pan) return;
        Single(e.RelativePosition, action);
    }

    private void Erase(ClickEvent e) => Single(e.RelativePosition, new TileAction(TileTool.Erase));

    private void Single(Float2 position, TileAction action)
    {
        if (_pan != PanMode.None || _map is not { IsDisposed: false }) return;
        if (!Selection.IsSelected(_map.GameObject)) Activate(_map);
        var (x, y) = Cell(position);
        _gesture.Begin(_map, action, x, y);
        _gesture.End(x, y);
    }

    private void BeginDrag(DragEvent e)
    {
        if (_pan != PanMode.None || _map is not { IsDisposed: false } || _pressAction is not { } action) return;
        Finish();
        if (action.Tool == TileTool.Pan) { _pan = PanMode.Hand; return; }
        if (!Selection.IsSelected(_map.GameObject)) Activate(_map);
        var (x, y) = Cell(e.RelativePosition - e.TotalDelta);
        _gesture.Begin(_map, action, x, y);
    }

    private void Drag(DragEvent e)
    {
        if (_pan == PanMode.Hand) PanBoard(e.Delta);
        else if (_gesture.Active)
        {
            var (x, y) = Cell(e.RelativePosition);
            _gesture.Drag(x, y);
        }
    }

    private void EndDrag(DragEvent e)
    {
        if (_pan == PanMode.Hand) { _pan = PanMode.None; return; }
        if (!_gesture.Active) return;
        var p = e.RelativePosition;
        if (p.X < 0 || p.Y < 0 || p.X >= _extent.X || p.Y >= _extent.Y) { Finish(); return; }
        var (x, y) = Cell(p);
        _gesture.End(x, y);
    }

    internal sealed class Stroke
    {
        private readonly Guid _id;
        private readonly List<(int x, int y, int before, int after)> _changes = [];

        private readonly string _description;

        internal Stroke(Tilemap map, TileAction action = default)
        {
            _description = (action.Mode, action.Erasing) switch
            {
                (TileMode.Box, true) => Ui("框选擦除", "Erase tile rectangle"),
                (TileMode.Box, false) => Ui("矩形填充", "Fill tile rectangle"),
                (TileMode.Fill, true) => Ui("连通擦除", "Erase connected tiles"),
                (TileMode.Fill, false) => Ui("连通填充", "Flood fill"),
                (_, true) => Ui("擦除图块", "Erase tiles"),
                _ => Ui("绘制图块", "Paint Terrain")
            };
            _id = map.Identifier;
            map.CellChanged += Record;
        }

        private void Record(int x, int y, int before, int after) => _changes.Add((x, y, before, after));

        internal void Commit(Tilemap map)
        {
            map.CellChanged -= Record;
            if (_changes.Count == 0) return;
            Undo.RegisterAction(_description, () => Replay(false), () => Replay(true));
            EditorSceneManager.MarkDirty();
        }

        private void Replay(bool redo)
        {
            if (Undo.FindComponent(_id) is not Tilemap map) return;
            int count = _changes.Count;
            for (int i = 0; i < count; i++)
            {
                var change = _changes[redo ? i : count - 1 - i];
                map.SetCell(change.x, change.y, redo ? change.after : change.before);
            }
            EditorSceneManager.MarkDirty();
        }
    }

    private static readonly Color32 White = new(255, 255, 255, 255);

    private void DrawBoard(Canvas canvas, Rect r)
    {
        if (_map is not { IsDisposed: false } || _map.GetAtlas() is not { } texture) return;
        bool preview = _pan == PanMode.None && (_hover || _gesture.Active) && TileTools.Tool != TileTool.Pan;
        if (preview)
        {
            var (x, y) = Cell(_pointer);
            _preview.Prepare(_map, _gesture, x, y);
        }
        var (left, top) = Cell(default);
        var (right, bottom) = Cell(_extent);
        float ox = r.Min.X + _extent.X / 2 - _center.X * _zoom;
        float oy = r.Min.Y + _extent.Y / 2 + _center.Y * _zoom;
        canvas.RectFilled(r.Min.X, r.Min.Y, _extent.X, _extent.Y, new Color32(29, 34, 42, 255));
        canvas.SetBrushTexture(texture);
        for (int y = top; y >= bottom; y--)
            for (int x = left; x <= right; x++)
            {
                int index;
                TileBase? placed = null;
                if (preview && _preview.TryTile(x, y, out int predicted))
                {
                    index = predicted;
                    placed = _preview.AssetAt(x, y);
                }
                else
                {
                    if (!_map.HasTile(x, y)) continue;
                    index = _map.GetTileIndex(x, y);
                    placed = _map.GetTileAsset(x, y);
                }
                float height = _zoom * (1 + (_map.TileSet.Res?.GetTileData(index)?.ExtraHeight ?? 0));
                DrawTile(canvas, _map, index, ox + x * _zoom, oy - y * _zoom - height, _zoom, height, placed, x, y);
            }
        canvas.ClearBrushTexture();
        var line = new Color32(184, 201, 224, 32);
        var axis = new Color32(184, 201, 224, 145);
        for (int x = left; x <= right; x++)
            canvas.RectFilled(ox + x * _zoom, r.Min.Y, 1, _extent.Y, x == 0 ? axis : line);
        for (int y = bottom; y <= top; y++)
            canvas.RectFilled(r.Min.X, oy - y * _zoom, _extent.X, 1, y == 0 ? axis : line);
        if (preview) _preview.DrawBoardOutline(canvas, ox, oy, _zoom);
    }

    // Express the source rectangle in tile units so Scene preview and the
    // docked palette use identical sprite overrides and bottom-left UVs.
    internal static bool TryImage(Tilemap map, int index, TileBase? placed, out Texture2D? spriteTexture,
        out Float4 source, out Color32 tint, int cellX = 0, int cellY = 0, bool rawAtlas = false)
    {
        source = default;
        spriteTexture = null;
        tint = White;
        if (!rawAtlas) placed ??= map.TileSet.Res?.GetTileData(index)?.Tile.Res;
        Sprite? sprite = (placed as GameObjectTile)?.Sprite.Res;
        if (placed is AnimatedTile animation)
        {
            if (animation.FrameCount == 0) return false;
            int frame = animation.GetFrameIndex(map.AnimationTime, cellX, cellY);
            if (animation.AnimatedSprites.Count != 0)
            {
                sprite = animation.AnimatedSprites[frame].Res;
                if (sprite == null) return false;
            }
            else if ((placed = animation.Frames[frame]) == null) return false;
        }
        if (placed is Tile tile)
        {
            tint = (Color32)tile.Color;
            sprite = tile.Sprite.Res;
            if (tile.AtlasIndex >= 0) index = tile.AtlasIndex;
        }
        if (sprite != null)
        {
            if (sprite.Texture.Res is not { } texture) return false;
            var rect = sprite.Rect;
            if (rect.Width <= 0 || rect.Height <= 0) return false;
            spriteTexture = texture;
            source = new((float)rect.X / rect.Width, (float)rect.Y / rect.Height,
                (float)texture.Width / rect.Width, (float)texture.Height / rect.Height);
            return true;
        }
        if (index < 0 && (placed is GameObjectTile || placed is Tile entry && !entry.GameObject.IsExplicitNull))
        {
            spriteTexture = Texture2D.LoadDefault(DefaultTexture.White);
            tint = new Color32(237, 169, 55, 160);
            source = new(0, 0, 1, 1);
            return true;
        }
        index = map.ResolveAtlasIndex(index);
        int columns = map.AtlasColumns, rows = map.TextureRows;
        if (index < 0 || index / columns >= rows) return false;
        source = new(index % columns, rows - 1 - index / columns, columns, rows);
        return true;
    }

    internal static void DrawTile(Canvas canvas, Tilemap map, int tile, float x, float y, float size,
        float? height = null, TileBase? placed = null, int cellX = 0, int cellY = 0, bool rawAtlas = false)
    {
        if (!TryImage(map, tile, placed, out var sprite, out var source, out var tint, cellX, cellY, rawAtlas)) return;
        float h = height ?? size;
        if (sprite != null)
        {
            canvas.SaveState();
            canvas.SetBrushTexture(sprite);
        }
        canvas.SetBrushTextureTransform(Transform2D.CreateTranslation(x - source.X * size, y + (source.Y + 1) * h)
            * Transform2D.CreateScale(source.Z * size, -source.W * h));
        canvas.RectFilled(x, y, size, h, tint);
        if (sprite != null) canvas.RestoreState();
    }
}
