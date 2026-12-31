// Compiled only by validate.py in its temporary editor assembly.
using System;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Importers;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Quill;
using XEngine.Runtime;
using XEngine.Runtime.GUI;
using XEngine.Runtime.Resources;
using XEngine.Vector;
using XEngine.Vector.Geometry;

namespace XEngine.Tilemaps.Editor;

/// <summary>Drive the actual scene tool with a keyboard and pointer handler in a headless editor.</summary>
[ExecuteAlways]
public sealed class PainterChecks : MonoBehaviour
{
    /// <summary>Read by the CLI.</summary>
    public string Result = "not run";

    /// <inheritdoc/>
    public override void OnEnable()
    {
        if (Result != "not run") return;
        var input = new BrushInput();
        Input.PushHandler(input);
        try { Run(GetComponent<TerrainTilemap>()!, input); Result = "PASS"; }
        catch (Exception error) { Result = error.ToString(); }
        finally { Input.PopHandler(); }
    }

    private static void Expect(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static void Run(TerrainTilemap map, BrushInput input)
    {
        var scene = map.GameObject.Scene!;
        var camera = scene.FindObjectsOfType<Camera>()[0]!;
        var editor = XEngine.Editor.EditorRegistries.FindSceneViewEditor(map.GameObject) as TerrainScenePainter
            ?? throw new InvalidOperationException("Scene brush is not registered");
        editor.OnActivate(map.GameObject);
        TileTools.Terrain(1);
        TileTools.Enabled = false;
        var viewport = new Rect(0, 0, 800, 600);
        bool Frame(int x, int y, KeyCode? key = null, bool hold = false, bool hover = true)
        {
            input.Key = key;
            input.Down = hold && !input.Held;
            input.Up = !hold && input.Held;
            input.Held = hold;
            Ray ray = new(new Float3(x + .5f, y + .5f, -4), new Float3(0, 0, 1));
            return editor.OnSceneInput(camera, scene, viewport, ray, default, hover);
        }

        Expect(TileTools.NeedsAtlas(map), "unconfigured new layer");
        Frame(0, 0, KeyCode.B);
        Frame(0, 0, hold: true);
        Frame(0, 0);
        Expect(!editor.SuppressesTransformGizmo && map.CellCount == 0, "blank layer accepted a hidden starter stamp");
        // Script-generated levels using the built-in atlas must remain editable.
        map.SetCell(300, 300, 1);
        Expect(!TileTools.NeedsAtlas(map), "existing procedural layer");
        Frame(0, 0, KeyCode.B, hover: false);
        Expect(!editor.SuppressesTransformGizmo, "shortcut outside viewport");
        Frame(0, 0, KeyCode.B);
        Expect(editor.SuppressesTransformGizmo && TileTools.Tool == TileTool.Paint, "B");
        int start = map.CellCount;
        int events = 0;
        void Changed(int x, int y, int before, int after) => events++;
        map.CellChanged += Changed;
        var preview = new TilePreview();
        var gesture = new TileGesture();
        preview.Prepare(map, gesture, -1, 31);
        Expect(preview.TryTile(-1, 31, out int first) && first == 0 && events == 0 && map.CellCount == start, "hover mutated map");
        Expect(Frame(-1, 31, hold: true) && Frame(-1, 31), "pointer capture");
        preview.Prepare(map, gesture, 0, 31);
        Expect(preview.TryTile(-1, 31, out int edge) && preview.TryTile(0, 31, out int next)
            && edge == 2 && next == 8 && events == 1, "edge preview across chunk");
        Frame(0, 31, hold: true);
        Frame(0, 31);
        Expect(map.GetTileIndex(-1, 31) == edge, "edge preview vs commit");
        map.CellChanged -= Changed;
        Frame(0, 31, KeyCode.ShiftLeft, true);
        Frame(0, 31);
        Expect(map.GetCell(0, 31) == 0 && map.GetTileIndex(-1, 31) == 0, "shift erase");
        Frame(-1, 31, KeyCode.D);
        Frame(-1, 31, hold: true);
        Frame(-1, 31);
        Expect(map.CellCount == start, "D");
        Frame(4, -1, KeyCode.U);
        Expect(TileTools.Tool == TileTool.Erase && TileTools.Mode == TileMode.Box, "D + U");
        Frame(4, -1, KeyCode.B);
        Frame(4, -1, hold: true);
        Frame(2, 1, hold: true);
        Expect(map.CellCount == start, "early box write");
        Frame(2, 1);
        Expect(map.CellCount == start + 9 && map.GetTileIndex(3, 0) == 46, "U reverse box");
        TileTools.Terrain(2);
        Frame(3, 0, KeyCode.G);
        Frame(3, 0, hold: true);
        Frame(3, 0);
        Expect(map.GetCell(2, 1) == 2 && map.GetCell(4, -1) == 2, "G connected fill");
        Frame(0, 0, KeyCode.B);
        foreach (var key in new[] { KeyCode.SuperLeft, KeyCode.ControlLeft })
        {
            TileTools.Terrain(3);
            Frame(3, 0, key, true);
            Frame(3, 0, key);
            Expect(TileTools.Value == 2 && map.GetCell(3, 0) == 2, "temporary pick");
        }

        Frame(0, 0, KeyCode.P);
        TileTools.Atlas(map, 1, 1, 0, 0);
        Frame(30, 3, hold: true);
        Frame(33, 3, hold: true);
        Frame(33, 3);
        Expect(map.GetCell(30, 3) == ~0 && map.GetCell(31, 2) == ~9 && map.GetCell(32, 3) == ~0 &&
            map.GetCell(33, 2) == ~9 && map.GetCell(34, 3) == 0, "aligned atlas stamp drag");
        Frame(31, 2, KeyCode.I);
        Frame(31, 2, hold: true);
        Frame(30, 3);
        Expect(TileTools.Width == 2 && TileTools.Height == 2 && TileTools.Tool == TileTool.Paint, "I pick rectangle");
        Frame(-6, 0, KeyCode.U);
        Frame(-6, 0, hold: true);
        Frame(-4, -2);
        Expect(map.GetCell(-5, -1) == ~9 && map.GetCell(-4, -2) == ~0, "cropped repeating box");
        Frame(-6, 0, KeyCode.ShiftLeft, true);
        Frame(-4, -2, KeyCode.ShiftLeft);
        Expect(map.GetCell(-6, 0) == 0 && map.GetCell(-4, -2) == 0, "Shift box erase");
        // Unity applies Shift to Box at release, even when it was pressed mid-drag.
        Frame(30, 3, hold: true);
        Frame(31, 2, KeyCode.ShiftLeft);
        Expect(map.GetCell(30, 3) == 0 && map.GetCell(32, 3) != 0, "late Shift box erase");
        Frame(3, 0, KeyCode.D);
        Expect(TileTools.Mode == TileMode.Box, "switching to eraser lost box");
        Frame(3, 0, KeyCode.P);
        TileTools.Atlas(map, 0, 0, 1, 1);
        Expect(TileTools.Tool == TileTool.Erase, "palette switched off eraser");
        Frame(4, -1, KeyCode.ShiftLeft, true);
        Frame(3, 1, KeyCode.ShiftLeft, true);
        Expect(map.GetCell(4, -1) == 2, "premature erase");
        Expect(Frame(3, 1) && TileTools.Tool == TileTool.Erase && map.GetCell(4, -1) == 0 &&
            map.GetCell(3, 0) == 0 && map.GetCell(2, 1) == 2, "reverse eraser box");
        Frame(2, 1, KeyCode.U);
        using (var view = new EditorCamera())
        {
            foreach (bool mode2D in new[] { false, true })
            {
                view.Set2DMode(mode2D, false);
                bool Navigate() => view.ProcessInput(.016f, true, default, default, viewport.Size);
                var initial = view.Position;
                Frame(2, 1, hold: true);
                input.Middle = input.MiddleDown = true;
                input.Delta = new Float2(56, 32);
                Expect(!Frame(2, -1, hold: true) && Navigate() && view.IsNavigating && view.Position == initial,
                    "box erase intercepted middle press or camera jumped");
                input.MiddleDown = false;
                Expect(Navigate() && view.Position.X < initial.X && view.Position.Y > initial.Y, "middle pan direction");
                input.Middle = false;
                input.Delta = default;
                Navigate();
                Expect(!view.IsNavigating && Frame(2, -1) && map.GetCell(2, 1) == 2 &&
                    TileTools.Tool == TileTool.Erase && TileTools.Mode == TileMode.Box && TileTools.Enabled, "pan committed box or changed tool");
            }
        }
        Frame(2, 1, hold: true);
        Frame(2, -1, KeyCode.Escape, true);
        Expect(Frame(2, -1) && map.GetCell(2, 1) == 2, "cancel leaked selection click");
        Frame(2, 1, hold: true);
        Frame(2, -1, hold: true, hover: false);
        Expect(Frame(2, -1) && map.GetCell(2, 1) == 2, "viewport re-entry leaked selection click");
        Frame(2, 1, hold: true);
        Expect(Frame(2, -1) && map.GetCell(2, 1) == 0 && map.GetCell(2, -1) == 0, "explicit box eraser");
        Frame(32, 3, KeyCode.P);
        Frame(32, 3, hold: true);
        Expect(Frame(32, 3) && map.GetCell(33, 2) == 0, "eraser footprint");
        // Both orders select the same combination. Picking is temporary, even on
        // an empty cell or if the modifier is released before the mouse.
        map.FillRect(90, 10, 92, 11, 2);
        map.SetCell(93, 12, 2);
        map.SetCell(93, 11, 1);
        int beforePick = map.CellCount;
        foreach (var op in new[] { KeyCode.B, KeyCode.D })
        {
            Frame(90, 10, op);
            var tool = op == KeyCode.B ? TileTool.Paint : TileTool.Erase;
            foreach (var shape in new[] { KeyCode.P, KeyCode.U, KeyCode.G })
            {
                Frame(90, 10, shape);
                var mode = shape == KeyCode.P ? TileMode.Freehand : shape == KeyCode.U ? TileMode.Box : TileMode.Fill;
                Frame(90, 10, KeyCode.I);
                Frame(90, 10, hold: true);
                Frame(91, 11);
                Expect(TileTools.Tool == tool && TileTools.Mode == mode && TileTools.Width == 2 &&
                    TileTools.Height == 2 && map.CellCount == beforePick, "rectangle pick changed combination");
                Frame(90, 10, KeyCode.SuperLeft, true);
                Frame(90, 10);
                Expect(TileTools.Tool == tool && TileTools.Mode == mode && TileTools.Value == 2 &&
                    TileTools.Width == 1 && map.GetCell(90, 10) == 2, "temporary pick changed combination");
                Frame(95, 10, KeyCode.I);
                Frame(95, 10, hold: true);
                Frame(95, 10);
                Expect(TileTools.Tool == tool && TileTools.Mode == mode && TileTools.Value == 2 &&
                    map.CellCount == beforePick, "empty pick changed combination");
            }
        }
        Expect(TileTools.Eraser.Width == 2 && TileTools.Eraser.Height == 2, "pick resized eraser");
        Frame(90, 10, KeyCode.P);
        TileTools.Atlas(map, 2, 0, 2, 0);
        Expect(TileTools.Value == 2 && TileTools.Eraser.Width == 1, "resizing eraser changed brush");
        Frame(90, 10, KeyCode.I);
        Frame(90, 10, hold: true);
        Frame(92, 11);
        Expect(TileTools.Width == 3 && TileTools.Height == 2 && TileTools.Tool == TileTool.Erase,
            "sample did not update the paint stamp");
        preview.Prepare(map, gesture, 90, 10);
        Expect(preview.TryTile(90, 10, out int erased) && erased == -1 &&
            (!preview.TryTile(91, 10, out int adjacent) || adjacent != -1), "pick enlarged eraser preview");
        Frame(90, 10, hold: true);
        Frame(90, 10);
        Expect(map.CellCount == beforePick - 1 && map.GetCell(91, 10) == 2, "pick enlarged eraser");
        map.SetCell(90, 10, 2);
        Frame(90, 10, KeyCode.G);
        TileTools.Atlas(map, 0, 0, 1, 1);
        preview.Prepare(map, gesture, 90, 10);
        Expect(preview.TryTile(92, 11, out int cleared) && cleared == -1 &&
            !preview.TryTile(93, 12, out _) && map.CellCount == beforePick, "flood erase preview");
        Frame(90, 10, hold: true);
        Frame(93, 11);
        Expect(map.CellCount == beforePick - 6 && map.GetCell(93, 11) == 1 && map.GetCell(93, 12) == 2,
            "erase fill crossed different or diagonal neighbour");
        Frame(91, 10, hold: true);
        Frame(91, 10);
        Expect(map.CellCount == beforePick - 6, "erasing empty space");
        Frame(90, 10, KeyCode.B);
        Expect(TileTools.Width == 3 && TileTools.Height == 2 && TileTools.Value == 2, "erase lost sampled stamp");
        TileTools.Atlas(map, 0, 0, 1, 1);
        map.FillRect(90, 10, 92, 11, 1);
        preview.Prepare(map, gesture, 91, 10);
        Expect(preview.TryTile(90, 11, out int corner) && corner == 9, "pattern preview");
        Frame(91, 10, hold: true);
        Frame(91, 10);
        Expect(TileTools.Mode == TileMode.Fill && map.GetCell(90, 11) == ~9 && map.GetCell(91, 10) == ~0,
            "multi-tile fill after switching to paint");
        Frame(90, 10, KeyCode.P);
        Frame(0, 0, KeyCode.Escape);
        Expect(!editor.SuppressesTransformGizmo && !Frame(2, 1, hold: true) && !Frame(2, 1), "Esc");
        editor.OnDeactivate();
        CheckPanelPan(map, input);

        var settings = new SpriteImportSettings();
        Expect(TerrainPainter.Slice(128, 64, settings) == (4, 2), "default slice");
        settings.Mode = SpriteMode.Multiple;
        settings.Slices.Add(new SpriteSliceData { Rect = new SpriteRect(16, 0, 16, 32) });
        Expect(TerrainPainter.Slice(128, 64, settings) == (8, 2), "imported sprite size");
        Expect(TerrainPainter.Slice(29, 31, settings) == (1, 1), "unsliced fallback");
        settings.Slices.Clear();
        settings.Slices.Add(new SpriteSliceData { Rect = new SpriteRect(24, 0, 24, 24) });
        Expect(TerrainPainter.Slice(192, 432, settings) == (8, 18), "prefer imported 24 px slices over 16 px heuristic");
    }

    private static void CheckPanelPan(TerrainTilemap map, BrushInput input)
    {
        const int w = 740, h = 640;
        Selection.Select(map.GameObject);
        TileTools.Atlas(map, 0, 0, 0, 0);
        TileTools.Choose(TileTool.Paint);
        // The headless editor doesn't initialize the window's UI fonts.
        if (EditorTheme.DefaultFont is null)
        {
            using var stream = EditorApplication.GetEmbeddedResource("Inter-Regular.ttf")!;
            EditorTheme.DefaultFont = new XEngine.Scribe.FontFile(stream, XEngine.Scribe.FontSizeMode.Em);
            EditorTheme.DefaultBoldFont = EditorTheme.FontMedium = EditorTheme.DefaultFont;
            EditorTheme.SyncOrigami(0);
        }
        using var rt = new RenderTexture(w, h, true, [TextureImageFormat.Color4bSrgb]);
        using var renderer = new PaperRenderer();
        renderer.Initialize(w, h);
        renderer.SetRenderTarget(rt.frameBuffer);
        var paper = new Paper(renderer, w, h, new FontAtlasSettings());
        using var theme = EditorTheme.PushOrigami();
        using var surface = Origami.PushOffscreenSurface();
        var panel = new TerrainPainter();
        void Pointer(int x, int y, PaperMouseBtn button = PaperMouseBtn.Middle, bool? down = null)
        {
            paper.SetPointerPosition(x, y);
            if (down.HasValue) paper.SetPointerState(button, x, y, down.Value, false);
            paper.BeginFrame(.016f, 1f);
            Origami.BeginFrame(paper, .016f);
            panel.OnGUI(paper, w, h);
            Origami.EndFrame(paper);
            paper.EndFrame();
        }

        try
        {
            int before = map.CellCount;
            Pointer(22, 126);
            Pointer(386, 442, down: true); // Move to the board and press in the same frame.
            Pointer(420, 146); // Crossing the atlas must not scroll it.
            Pointer(450, 410);
            Pointer(450, 410, PaperMouseBtn.Left, true);
            Pointer(450, 410, down: false);
            Pointer(450, 410, PaperMouseBtn.Left, false);
            Expect(map.CellCount == before && TileTools.Tool == TileTool.Paint &&
                ReferenceEquals(Selection.ActiveObject, map.GameObject), "panel pan leaked a click");
            Pointer(110, 200, down: true);
            Pointer(110, 141); // 59 px, or just under 1.5 atlas rows.
            Pointer(110, 141, down: false);
            Pointer(22, 130, PaperMouseBtn.Left, true);
            Pointer(22, 130, PaperMouseBtn.Left, false);
            Expect(TileTools.Value == ~16, "wrong tile after fractional palette pan");
            Pointer(450, 410, PaperMouseBtn.Left, true);
            Pointer(450, 410, PaperMouseBtn.Left, false);
            Expect(map.GetCell(0, 0) == ~16 && map.CellCount == before + 1, "paint missed panned board cell");
            TileTools.Choose(TileMode.Fill);
            TileTools.Terrain(2);
            TileTools.Choose(TileTool.Erase);
            input.Key = KeyCode.SuperLeft;
            Pointer(450, 410, PaperMouseBtn.Left, true);
            input.Key = null;
            Pointer(450, 410, PaperMouseBtn.Left, false);
            Expect(TileTools.Tool == TileTool.Erase && TileTools.Mode == TileMode.Fill &&
                TileTools.Value == ~16 && map.GetCell(0, 0) == ~16, "early Cmd release leaked into erase fill");
            Pointer(450, 410, PaperMouseBtn.Left, true);
            Pointer(450, 410, PaperMouseBtn.Left, false);
            Expect(map.GetCell(0, 0) == 0 && map.CellCount == before, "panel did not resume eraser");
        }
        finally
        {
            panel.OnClosed();
            paper.Canvas.Dispose();
        }
    }
}

internal class BrushInput : IInputHandler
{
    internal KeyCode? Key;
    internal bool Down, Held, Up, MiddleDown, Middle;
    internal Float2 Delta;
    public string Clipboard { get => ""; set { } }
    public bool IsAnyKeyDown => false;
    public Float2 MouseDelta => Delta;
    public Int2 MousePosition { get => Int2.Zero; set { } }
    public float MouseWheelDelta => 0f;
    public Int2 PrevMousePosition => Int2.Zero;

    public event Action<KeyCode, bool> OnKeyEvent { add { } remove { } }
    public event Action<MouseButton, float, float, bool, bool> OnMouseEvent { add { } remove { } }

    public char? GetPressedChar() => null;
    public string InputString => string.Empty;
    public bool GetKey(KeyCode key) => Key == key;
    public bool GetKeyDown(KeyCode key) => Key == key;
    public bool GetKeyUp(KeyCode key) => false;
    public bool GetMouseButton(int button) => button == 2 ? Middle : button == 0 && Held;
    public bool GetMouseButtonDown(int button) => button == 2 ? MiddleDown : button == 0 && Down;
    public bool GetMouseButtonUp(int button) => button == 0 && Up;
    public void SetCursorVisible(bool visible, int miceIndex = 0) { }
    public void SetCursorShape(PaperCursor shape, int miceIndex = 0) { }

    public int GetGamepadCount() => 0;
    public bool IsGamepadConnected(int gamepadIndex) => false;
    public bool GetGamepadButton(int gamepadIndex, GamepadButton button) => false;
    public bool GetGamepadButtonDown(int gamepadIndex, GamepadButton button) => false;
    public bool GetGamepadButtonUp(int gamepadIndex, GamepadButton button) => false;
    public Float2 GetGamepadAxis(int gamepadIndex, int axisIndex) => Float2.Zero;
    public float GetGamepadTrigger(int gamepadIndex, int triggerIndex) => 0f;
    public void SetGamepadVibration(int gamepadIndex, float leftMotor, float rightMotor) { }
}
