// Compiled only by validate.py in its temporary editor assembly.
using System;
using XEngine.Editor.Importers;
using XEngine.PaperUI;
using XEngine.Runtime;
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
        TileTools.Atlas(map, 0, 0, 1, 1, fromPalette: true);
        Expect(TileTools.Tool == TileTool.Erase, "palette switched off eraser");
        Frame(4, -1, KeyCode.ShiftLeft, true);
        Frame(3, 1, KeyCode.ShiftLeft, true);
        Expect(map.GetCell(4, -1) == 2, "premature erase");
        Expect(Frame(3, 1) && TileTools.Tool == TileTool.Erase && map.GetCell(4, -1) == 0 &&
            map.GetCell(3, 0) == 0 && map.GetCell(2, 1) == 2, "reverse eraser box");
        TileTools.Choose(TileTool.BoxErase);
        Frame(2, 1, hold: true);
        Frame(2, -1, KeyCode.Escape, true);
        Expect(Frame(2, -1) && map.GetCell(2, 1) == 2, "cancel leaked selection click");
        Frame(2, 1, hold: true);
        Frame(2, -1, hold: true, hover: false);
        Expect(Frame(2, -1) && map.GetCell(2, 1) == 2, "viewport re-entry leaked selection click");
        Frame(2, 1, hold: true);
        Expect(Frame(2, -1) && map.GetCell(2, 1) == 0 && map.GetCell(2, -1) == 0, "explicit box eraser");
        Frame(32, 3, KeyCode.D);
        Frame(32, 3, hold: true);
        Expect(Frame(32, 3) && map.GetCell(33, 2) == 0, "eraser footprint");
        Frame(0, 0, KeyCode.Escape);
        Expect(!editor.SuppressesTransformGizmo && !Frame(2, 1, hold: true) && !Frame(2, 1), "Esc");
        editor.OnDeactivate();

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
}

internal class BrushInput : IInputHandler
{
    internal KeyCode? Key;
    internal bool Down, Held, Up;
    public string Clipboard { get => ""; set { } }
    public bool IsAnyKeyDown => false;
    public Float2 MouseDelta => Float2.Zero;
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
    public bool GetMouseButton(int button) => button == 0 && Held;
    public bool GetMouseButtonDown(int button) => button == 0 && Down;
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
