#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_popup_canvas_lifetime.cs
using XEngine.Editor.Core;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Quill;
using XEngine.Scribe;
using XEngine.Vector;

using var stream = EditorApplication.GetEmbeddedResource("Inter-Regular.ttf")!;
EditorTheme.DefaultFont = new FontFile(stream, FontSizeMode.Em);
using var theme = Origami.PushTheme(EditorTheme.BuildOrigamiTheme());
Check(Origami.Current.Menus.HasValue && Origami.Current.Font != null, "desktop theme");
ContextMenu.MapPointBetweenPapers = (_, _, x, y) => (x, y);

static Paper Surface() => new(new TestRenderer(), 800, 600, new FontAtlasSettings());
static void Check(bool ok, string message)
{
    if (!ok) throw new Exception(message);
}
static void Draw(Paper paper, Action? content = null)
{
    paper.BeginFrame(.016f);
    Origami.BeginFrame(paper, .016f);
    content?.Invoke();
    Origami.EndFrame(paper);
    paper.EndFrame();
}
static void Release(Paper paper) => EditorSurfaceHost.DisposePaper(paper, null);

var live = Surface();
var owner = Surface();
var other = Surface();
int builds = 0;
void Build(ContextBuilder builder)
{
    builds++;
    builder.Item("Open", () => { });
}
Origami.BeginFrame(owner, 0);
ContextMenu.Show(10, 10, Build);
Draw(other);
Check(builds == 1 && ContextMenu.SpreadsToAllSurfaces, "menu did not mirror");
Release(other);
Check(ContextMenu.IsOpen, "closing a mirror dismissed the live owner's menu");
Release(owner);
// The old implementation measured owner.Canvas.FontAtlasRevision here.
Draw(live);
Check(builds == 1 && !ContextMenu.IsOpen && Modal.Count == 0, "released opener retained a builder or backdrop");

var pinned = Surface();
var token = new object();
ContextMenu.ShowOwned(pinned, token, 1, 1, Build);
Release(pinned);
Check(!ContextMenu.IsOpenFor(token) && Modal.Count == 0, "pinned menu leaked");

var raw = Surface();
Origami.BeginFrame(raw, 0);
ContextMenu.Show(0, 0, Build);
raw.Canvas.Dispose();
Draw(live);
Check(builds == 1 && !ContextMenu.IsOpen && Modal.Count == 0, "stale menu after direct disposal");

var marker = new DialogModal();
Modal.Push(marker, live);
var previous = Surface();
Origami.BeginFrame(previous, 0);
using (Origami.PushOffscreenSurface())
{
    var capture = Surface();
    Origami.BeginFrame(capture, 0);
    ContextMenu.Show(10, 10, Build);
    Release(capture);
}
Check(ReferenceEquals(Origami.ActivePaper, previous) && !ContextMenu.IsOpen
      && Modal.Count == 1 && Modal.IsTopmost(marker, live), "capture disturbed the live surface");
Modal.Remove(marker);
using (Origami.PushOffscreenSurface())
{
    Origami.BeginFrame(live, 0);
    previous.Canvas.Dispose();
}
Check(Origami.ActivePaper == null, "capture restored an already disposed surface");

var retired = Surface();
Origami.BeginFrame(retired, 0);
ContextMenu.Show(10, 10, Build);
Origami.BeginFrame(live, 0);
ContextMenu.ShowOwned(live, token, 10, 10, Build);
Release(retired);
ContextMenu.ShowOwned(retired, new object(), 10, 10, Build);
Check(ContextMenu.IsTopmostFor(token, live) && Modal.Count == 1, "stale opener replaced the new menu");
ContextMenu.Close();

var during = Surface();
Origami.BeginFrame(during, 0);
ContextMenu.Show(0, 0, _ => Release(during));
Draw(live);
Check(!ContextMenu.IsOpen && Modal.Count == 0, "opener released by its own builder");

var failing = Surface();
Origami.BeginFrame(failing, 0);
ContextMenu.Show(10, 10, Build);
var failure = new InvalidOperationException("test dismissal");
bool propagated = false;
Modal.Push(new DialogModal { OnDismissed = _ => throw failure }, failing);
try { Release(failing); }
catch (InvalidOperationException ex) when (ReferenceEquals(ex, failure)) { propagated = true; }
Check(propagated && failing.Canvas.IsDisposed && Origami.ActivePaper == null
      && !ContextMenu.IsOpen && Modal.Count == 0, "dismissal exception bypassed cleanup");

foreach (bool notify in new[] { true, false })
{
    var bar = Surface();
    void DrawBar() => Draw(bar, () =>
    {
        using var shell = bar.Column("shell").Size(800, 600).Enter();
        Origami.MenuBar(bar, "bar").Menu("File", Build).Show();
    });
    bar.SetPointerPosition(16, 16);
    DrawBar();
    bar.SetPointerState(PaperMouseBtn.Left, 16, 16, true, false);
    DrawBar();
    bar.SetPointerState(PaperMouseBtn.Left, 16, 16, false, false);
    DrawBar();
    DrawBar();
    Check(MenuBarBuilder.HasOpenDropdown, "test did not open the menu bar");
    int before = builds;
    Draw(live);
    Check(builds > before, "menu bar did not mirror");
    before = builds;
    if (notify) Release(bar);
    else bar.Canvas.Dispose();
    Draw(live);
    Check(!MenuBarBuilder.HasOpenDropdown && builds == before, "menu bar retained released opener");
}
Release(live);
Console.WriteLine("PASS context menus, mirrors, ownership, capture, replacement, direct disposal and menu bars");

// Exercise real Paper layout, input, menu rendering and font measurement without a GPU.
sealed class TestRenderer : ICanvasRenderer
{
    public object CreateTexture(uint width, uint height) => new Int2((int)width, (int)height);
    public Int2 GetTextureSize(object texture) => (Int2)texture;
    public void SetTextureData(object texture, IntRect bounds, byte[] data) { }
    public void RenderCalls(Canvas canvas, IReadOnlyList<DrawCall> drawCalls) { }
    public void Dispose() { }
}
