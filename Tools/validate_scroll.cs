#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:include ../Packages/com.xengine.xgui/Runtime/Controls/ScrollRect.cs
#:include ../Packages/com.xengine.xgui/Runtime/Controls/Scrollbar.cs
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_scroll.cs
using XEngine.Editor.Core;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.GUI.SceneView;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Quill;
using XEngine.Runtime;
using XEngine.Runtime.UI;
using XEngine.Scribe;
using XEngine.Vector;

var wheel = new DesktopScroll();
wheel.Add(-0.25f);
wheel.Add(-0.25f);
wheel.Add(0.125f);
Near(wheel.Consume(null).Delta, -0.375f, "fractional burst");
Near(wheel.Consume(null).Delta, 0f, "no replay");
wheel.Add(1f);
wheel.Add(-1f);
Near(wheel.Consume(null).Delta, 0f, "opposing events");
wheel.Add(1f);
wheel.Clear();
Near(wheel.Consume(null).Delta, 0f, "suppressed pointer");

CheckList(false);
CheckList(true);
CheckEditorList();
CheckZoom(false);
CheckZoom(true);
Console.WriteLine("PASS wheel accumulation, game lists, editor scrolling and zoom");

static void CheckList(bool package)
{
    using var root = new GameObject("viewport");
    using var child = new GameObject("content");
    var viewport = root.AddComponent<RectTransform>();
    var content = child.AddComponent<RectTransform>();
    viewport.ComputedRect = new Rect(0, 0, 100, 100);
    IScrollHandler list;
    if (package)
    {
        var view = root.AddComponent<ScrollRect>();
        view.Content = content;
        list = view;
    }
    else
    {
        var view = root.AddComponent<UIScrollRect>();
        view.Content = content;
        list = view;
    }

    void Scroll(float delta, float expected)
    {
        float y = content.AnchoredPosition.Y;
        content.ComputedRect = new Rect(0, y - 200, 100, y + 100);
        var e = new PointerEventData { ScrollDelta = delta };
        list.OnScroll(e);
        Near(content.AnchoredPosition.Y, expected, $"{list.GetType().Name} wheel {delta}");
        if (e.Used != (y != expected)) throw new Exception("wheel should bubble only at an edge");
    }

    Scroll(1, 0);
    Scroll(-1, 30);
    Scroll(0.25f, 22.5f);
    Scroll(1, 0);
    Scroll(-10, 200);
    Scroll(-1, 200);

    if (list is ScrollRect xgui) xgui.Vertical = false;
    else ((UIScrollRect)list).Vertical = false;
    content.AnchoredPosition = Float2.Zero;
    content.ComputedRect = new Rect(0, 0, 300, 100);
    list.OnScroll(new PointerEventData { ScrollDelta = -1f });
    Near(content.AnchoredPosition.X, -30, "horizontal fallback");
}

static void CheckEditorList()
{
    var paper = new Paper(new TestRenderer(), 240, 180, new FontAtlasSettings());
    try
    {
        float parentWheel = 0;
        float Frame(float wheel = 0, bool precise = false)
        {
            float y = -1;
            paper.BeginFrame(1f / 60f, 1f);
            paper.SetPointerPosition(50, 50);
            if (wheel != 0) paper.SetPointerWheel(wheel, precise);
            using (paper.Box("parent").Width(200).Height(160).OnScroll(e => parentWheel += e.Delta).Enter())
            {
                Origami.ScrollView(paper, "list", 160, 100).Body(view =>
                {
                    y = view.ScrollY;
                    paper.Box("rows").Width(150).Height(500);
                });
            }
            paper.EndFrame();
            return y;
        }

        Frame();
        Frame(1, true);
        Near(parentWheel, 1, "wheel bubbles at the top");
        Frame(-4f / 30f, true);
        Near(parentWheel, 1, "only the inner list moves");
        if (!paper.NeedsFollowUpFrame || paper.IsPointerWheelPrecise)
            throw new Exception("missing wheel repaint or stale precision flag");
        Near(Frame(), 4, "precise gesture follows the finger");
        Near(Frame(), 4, "no extra coast");
        Frame(-1);
        float first = Frame();
        if (first <= 4 || first >= 34) throw new Exception("discrete wheel easing");
        for (int i = 0; i < 10; i++) Frame();
        Near(Frame(), 34, "discrete wheel settles");
        Frame(0.5f, true);
        Near(Frame(), 19, "reverse gesture");
    }
    finally { EditorSurfaceHost.DisposePaper(paper, null); }
}

static void CheckZoom(bool ortho)
{
    using var camera = new EditorCamera();
    camera.Set2DMode(ortho, ortho);
    float Size() => ortho ? camera.Camera.OrthographicSize : camera.OrbitDistance;
    float start = Size();
    camera.DollyByScroll(3f);
    float burst = Size();
    camera.DollyByScroll(-3f);
    Near(Size(), start, "reversible scene zoom");
    for (int i = 0; i < 6; i++) camera.DollyByScroll(0.5f);
    Near(Size(), burst, "scene zoom independent of frame grouping");
    float scale = GameViewViewportNavigation.ZoomByWheel(1f, 3, 0.1f, 5f);
    Near(GameViewViewportNavigation.ZoomByWheel(scale, -3, 0.1f, 5f), 1f, "reversible game zoom");
}

static void Near(float actual, float expected, string label)
{
    if (!float.IsFinite(actual) || MathF.Abs(actual - expected) > 0.0001f)
        throw new Exception($"{label} expected {expected}, got {actual}");
}

sealed class TestRenderer : ICanvasRenderer
{
    public object CreateTexture(uint width, uint height) => new Int2((int)width, (int)height);
    public Int2 GetTextureSize(object texture) => (Int2)texture;
    public void SetTextureData(object texture, IntRect bounds, byte[] data) { }
    public void RenderCalls(Canvas canvas, IReadOnlyList<DrawCall> drawCalls) { }
    public void Dispose() { }
}
