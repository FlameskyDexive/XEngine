#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_game_view_input.cs -c Release
using System.Reflection;
using System.Text.Json.Nodes;
using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.GUI.Panels;
using XEngine.Runtime;
using XEngine.Runtime.UI;
using XEngine.Vector;
using Viewport = XEngine.Editor.GUI.GameViewInputHandler.GameViewport;

CheckPointerRepaint();
CheckViewDefaults();

var raw = DispatchProxy.Create<IInputHandler, MouseSample>();
var sample = (MouseSample)raw;
var handler = new GameViewInputHandler(raw);
GameViewInputHandler.IsGameViewFocused = true;

foreach (var (dpi, framebufferRatio, ui) in new[]
{
    (1f, 1f, 1f), (1.25f, 1f, 1f), (1.5f, 1f, 1f), (2f, 1f, 1.25f), (2f, 2f, 1f)
})
{
    // Center a 1280x720 target inside an offset 640x360 display rectangle.
    float scale = dpi * ui / framebufferRatio;
    sample.Position = new Int2((int)(480 * scale), (int)(260 * scale));
    sample.Previous = new Int2((int)(460 * scale), (int)(236 * scale));
    GameViewInputHandler.Viewport = new Viewport(new Float2(160, 80), new Float2(640, 360),
        new Int2(1280, 720), 1f / EditorApplication.ComputeDetachedWindowScale(dpi, framebufferRatio, ui));

    Application.IsGameplayExecuting = true;
    Check(handler.MousePosition.Equals(new Int2(640, 360)), "button center");
    Check(handler.PrevMousePosition.Equals(new Int2(600, 312)), "previous pointer");
    Check(Math.Abs(handler.MouseDelta.X - 40) < .001f && Math.Abs(handler.MouseDelta.Y - 48) < .001f, "drag");
    Check(handler.GetMouseButtonDown(0), "focused click");
    GameViewInputHandler.IsGameViewFocused = false;
    Check(!handler.GetMouseButtonDown(0) && handler.MouseDelta.Equals(Float2.Zero), "unfocused input");
    GameViewInputHandler.IsGameViewFocused = true;
    Application.IsGameplayExecuting = false;
    using (new GameViewInputHandler.RenderScope())
    {
        using (new GameViewInputHandler.RenderScope())
            Check(handler.MousePosition.Equals(new Int2(640, 360)), "nested draw");
        Check(handler.MousePosition.Equals(new Int2(640, 360)), "overlay hover");
    }
    Check(handler.MousePosition.Equals(sample.Position), "editor coordinates after draw");
}

Application.IsGameplayExecuting = true;
GameViewInputHandler.Viewport = null;
Check(handler.MousePosition.Equals(sample.Position), "no viewport");
GameViewInputHandler.Viewport = new Viewport(Float2.Zero, Float2.Zero, new Int2(1280, 720));
Check(handler.MousePosition.Equals(sample.Position), "collapsed panel");
Console.WriteLine("PASS Game View pointer mapping, focus, drag and overlay scopes");

static void CheckViewDefaults()
{
    var view = new GameViewPanel();
    Check(view.ResolveGameRenderSize(640, 360, 2f) == (1920, 1080), "new Game view");
    view.RestoreState(new JsonObject { ["resolutionStateVersion"] = 1, ["resolution"] = 9 });
    Check(view.ResolveGameRenderSize(640, 360, 2f) == (1280, 720), "saved HD preset");
    view.RestoreState(new JsonObject
    {
        ["resolutionStateVersion"] = 1, ["resolution"] = 13,
        ["customResolutions"] = new JsonArray(new JsonObject { ["w"] = 900, ["h"] = 1600 })
    });
    Check(view.ResolveGameRenderSize(640, 360, 2f) == (900, 1600), "saved portrait resolution");
    view.RestoreState(new JsonObject { ["resolutionStateVersion"] = 1, ["resolution"] = 0 });
    Check(view.ResolveGameRenderSize(500, 380) == (500, 380), "saved free aspect");
    view.RestoreState(new JsonObject { ["resolution"] = 0 });
    Check(view.ResolveGameRenderSize(640, 360) == (1920, 1080), "legacy default");
    using var root = new GameObject("canvas");
    var canvas = root.AddComponent<GameCanvas>();
    Check(canvas.ReferenceResolution.Equals(new Float2(1920, 1080)), "canvas reference");
    Check(CanvasTargetSize.Resolve(null, null, Float2.Zero, 0).Equals(canvas.ReferenceResolution), "canvas fallback");
    Check(CanvasTargetSize.Resolve(null, null, new Float2(800, 600), 0).Equals(new Float2(800, 600)), "real framebuffer");
    Console.WriteLine("PASS Full HD Game view and canvas defaults, saved presets and framebuffer");
}

static void CheckPointerRepaint()
{
    var editor = new EditorApplication();
    var scheduler = editor.FrameScheduler;
    var point = new Int2(480, 260);
    scheduler.UpdatePointer(point, false);
    Check(scheduler.ShouldRender(0), "pointer entered");
    scheduler.UpdatePointer(point, false);
    Check(!scheduler.ShouldRender(0), "stationary hover");
    scheduler.UpdatePointer(point, true);
    Check(scheduler.ShouldRender(0), "fresh motion after Paper input");
    scheduler.UpdatePointer(new Int2(481, 260), false);
    Check(scheduler.ShouldRender(0), "final position consumed by Paper");
    scheduler.UpdatePointer(new Int2(481, 260), false);
    Check(!scheduler.ShouldRender(0), "idle after motion");
    scheduler.SetFocused(false);
    scheduler.UpdatePointer(null, false);
    Check(scheduler.ShouldRender(0), "clear hover on exit");
    for (int i = 0; i < 1000; i++)
    {
        editor.OnEditorMouseChanged(MouseButton.Unknown, i, 260, false, true);
        scheduler.UpdatePointer(null, false);
        Check(!scheduler.ShouldRender(i), "background motion must not repaint");
    }
    editor.OnEditorMouseChanged(MouseButton.Left, 480, 260, false, false);
    Check(scheduler.ShouldRender(1000), "button release");
    scheduler.Invalidate(EditorSurfaceDirtyReason.AssetData);
    scheduler.UpdatePointer(null, false);
    Check(scheduler.ShouldRender(1000), "background asset refresh");
    scheduler.SetFocused(true);
    scheduler.UpdatePointer(point, true);
    Check(scheduler.ShouldRender(1001), "drag started");
    scheduler.UpdatePointer(point, true);
    Check(scheduler.ShouldRender(1002), "captured drag");
    scheduler.UpdatePointer(point, false);
    Check(!scheduler.ShouldRender(1003), "drag ended");
    Check(EditorNativeSurfaceManager.ShouldRoutePointerToMainWindow(false, false, true, true), "drag outside");
    Check(!EditorNativeSurfaceManager.ShouldRoutePointerToMainWindow(true, true, true, false), "secondary window");
    Console.WriteLine("PASS editor hover, background motion, asset refresh and captured drag");
}

static void Check(bool pass, string label)
{
    if (!pass) throw new InvalidOperationException(label);
}

public class MouseSample : DispatchProxy
{
    public Int2 Position, Previous;
    protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
    {
        "get_MousePosition" => Position,
        "get_PrevMousePosition" => Previous,
        "get_MouseDelta" => (Float2)(Position - Previous),
        "GetMouseButtonDown" => true,
        _ => throw new NotSupportedException(method?.Name)
    };
}
