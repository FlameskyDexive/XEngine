#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_panel_arrow_keys.cs -c Release
using System.Reflection;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.GUI.SceneView;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Quill;
using XEngine.Runtime;
using XEngine.Runtime.GUI;
using XEngine.Vector;

static void Check(bool ok, string label)
{
    if (!ok) throw new InvalidOperationException(label);
}

var paper = new Paper(new PaperRenderer(), 800, 400, new FontAtlasSettings());
var hierarchy = new HierarchyPanel();
var scene = new SceneViewPanel();
var project = new ProjectPanel();
var debugger = new FrameDebuggerPanel();
using var camera = new EditorCamera();
var first = new GameObject("First");
var second = new GameObject("Second");
List<object> objects = [first, second];
List<TreeNode> nodes = [new() { Id = "First" }, new() { Id = "Second" }];
List<ContentItem> assets = [new() { RelativePath = "A" }, new() { RelativePath = "B" }];
var input = DispatchProxy.Create<IInputHandler, ArrowInput>();
var sample = (ArrowInput)input;
Input.PushHandler(input);

const float dt = 1f / 60;
bool PointerInput(bool hovered) =>
    camera.ProcessInput(dt, hovered, new Float2(200, 200), Float2.Zero, new Float2(400, 400));

// Poll all three panels in the same frame so a second handler cannot silently steal selection.
void Down(DockPanel focus, bool hoverScene, object expected, bool move)
{
    DockSpace.SetFocusedPanel(focus);
    var before = camera.Position;
    paper.SetKeyState(PaperKey.Down, true);
    sample.Down = true;
    hierarchy.HandleArrowNavigation(paper, nodes, objects);
    PointerInput(hoverScene);
    scene.HandleArrowNavigation(paper, camera, dt);
    project.HandleArrowNavigation(paper, assets, 300, isList: true);
    paper.SetKeyState(PaperKey.Down, false);
    sample.Down = false;
    Check(ReferenceEquals(Selection.ActiveObject, expected), $"Selection with {focus.GetType().Name} focused");
    Check((camera.Position != before) == move, $"Camera with {focus.GetType().Name} focused");
}

foreach (bool twoD in new[] { false, true })
{
    camera.Set2DMode(twoD, viewOrthographic: false);
    Selection.Select(first);
    Down(hierarchy, hoverScene: true, second, move: false);
    float distance = camera.OrbitDistance;
    sample.Wheel = 1;
    Check(!PointerInput(false) && camera.OrbitDistance == distance, "Wheel outside Scene");
    Check(PointerInput(true) && camera.OrbitDistance < distance, "Hover zoom with Hierarchy focused");
    Check(DockSpace.FocusedPanel == hierarchy, "Zoom changed focus");
    sample.Wheel = 0;

    Down(scene, hoverScene: false, second, move: true);
    Down(scene, hoverScene: true, second, move: true);
    Down(debugger, hoverScene: true, second, move: false);
    Check(ShortcutManager.CanHandleArrowKeys(paper, debugger), "Frame Debugger focus");
    Selection.Select(assets[0]);
    Down(project, hoverScene: true, assets[1], move: false);
    var dialog = new DialogModal();
    Modal.Push(dialog, paper);
    Down(scene, hoverScene: true, assets[1], move: false);
    Modal.Remove(dialog);
}
Input.PopHandler();
Console.WriteLine("PASS panel arrow focus, 2D/3D camera navigation, hover zoom and modal capture");

public class ArrowInput : DispatchProxy
{
    public bool Down;
    public float Wheel;
    protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
    {
        "GetKey" or "GetKeyDown" => Down && (KeyCode)args![0]! == KeyCode.Down,
        "GetMouseButton" or "GetMouseButtonDown" => false,
        "get_MouseWheelDelta" => Wheel,
        _ => throw new NotSupportedException(method?.Name)
    };
}
