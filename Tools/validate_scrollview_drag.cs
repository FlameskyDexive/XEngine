#!/usr/bin/env dotnet
#:project ../ThirdParty/Origami/Origami/Origami.csproj
#:property PublishAot=false

// dotnet run --file Tools/validate_scrollview_drag.cs
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Quill;
using XEngine.Vector;
using XEngine.Vector.Geometry;

foreach (bool horizontal in new[] { false, true })
foreach (bool smooth in new[] { false, true })
    Verify(horizontal, smooth);
Console.WriteLine("PASS ScrollView thumb tracking, bounds, release and wheel easing on both axes");

static void Verify(bool horizontal, bool smooth)
{
    using var surface = Origami.PushOffscreenSurface();
    var paper = new Paper(new TestRenderer(), 400, 400, new FontAtlasSettings());
    const float dt = 1f / 60;
    float scroll = 0, thumb = 0;
    ElementHandle outer = default;

    // A 200px track with 1000px of content gives a 40px thumb and 5px of scroll per pixel.
    // Start 12px inside it so a drag must preserve an off-centre grab.
    void Frame(float pointer, bool? down = null, float wheel = 0)
    {
        float x = horizontal ? pointer : 197, y = horizontal ? 197 : pointer;
        paper.SetPointerPosition(x, y);
        if (down.HasValue) paper.SetPointerState(PaperMouseBtn.Left, x, y, down.Value, false);
        paper.SetPointerWheel(wheel);
        paper.BeginFrame(dt, 1.25f);
        Origami.BeginFrame(paper, dt);
        Origami.ScrollView(paper, "list", 200, 200).Horizontal(horizontal).Vertical(!horizontal)
            .ContentWidth(horizontal ? 1000 : 200).ContentHeight(horizontal ? 200 : 1000)
            .AutoHideScrollbars(false).SmoothScroll(smooth).Body(view =>
            {
                outer = paper.CurrentParent.GetParentHandle();
                scroll = horizontal ? view.ScrollX : view.ScrollY;
                paper.Box("rows").Width(horizontal ? 1000 : 200).Height(horizontal ? 200 : 1000);
            });
        Origami.EndFrame(paper);
        paper.EndFrame();
        ref var bar = ref paper.GetElementData(outer.Data.ChildIndices[1]);
        thumb = horizontal ? bar.X - outer.Data.X : bar.Y - outer.Data.Y;
    }

    void Check(float expected)
    {
        if (!float.IsFinite(thumb) || !float.IsFinite(scroll) ||
            MathF.Abs(thumb - expected) > .001f || MathF.Abs(scroll - expected * 5) > .005f)
            throw new InvalidOperationException(
                $"horizontal={horizontal}, smooth={smooth}, expected thumb={expected}, got {thumb}, scroll={scroll}");
    }

    Frame(12);
    Frame(12, true);
    Frame(13); Check(1);
    Frame(17); Check(5);
    Frame(42); Check(30);
    Frame(300); Check(160);
    Frame(32); Check(20);
    Frame(32, false); Check(20);
    Frame(32, true);
    Frame(22); Check(10);
    Frame(21, false); Check(9);
    for (int i = 0; i < 25; i++) Frame(30);
    Check(9);

    Frame(30, wheel: -1);
    Frame(30);
    if (smooth && !(scroll > 45 && scroll < 75))
        throw new InvalidOperationException($"Wheel should still be easing, got {scroll}");
    if (!smooth) Check(15);
    for (int i = 0; i < 25; i++) Frame(30);
    Check(15);

    // Grab a moving thumb. The target of the old wheel animation must not pull it on release.
    Frame(30, wheel: -1);
    Frame(30, true);
    float grabbed = thumb;
    Frame(31); Check(grabbed + 1);
    Frame(31, false);
    for (int i = 0; i < 25; i++) Frame(31);
    Check(grabbed + 1);
    paper.Canvas.Dispose();
}

sealed class TestRenderer : ICanvasRenderer
{
    public object CreateTexture(uint width, uint height) => new Int2((int)width, (int)height);
    public Int2 GetTextureSize(object texture) => (Int2)texture;
    public void SetTextureData(object texture, IntRect bounds, byte[] data) { }
    public void RenderCalls(Canvas canvas, IReadOnlyList<DrawCall> drawCalls) { }
    public void Dispose() { }
}
