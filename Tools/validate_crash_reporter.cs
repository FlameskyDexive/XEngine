#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:project ../XHub/XHub.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// Run with an isolated temporary directory. Never launch a browser or submit an Issue.
using XEngine.Editor.Core;
using XEngine.Editor.Core.BugReport;
using XEngine.Editor.GUI.Popups;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Quill;
using XEngine.Rosetta;
using XEngine.Scribe;
using XEngine.Vector;
using XHub.Infrastructure;
using XHub.Services;
using XHub.ViewModels;

static void Check(bool ok, string message)
{
    if (!ok) throw new InvalidOperationException(message);
}

Loc.Configure(cfg => cfg.SetFallbackLocale("en")
    .AddProvider(new EmbeddedResourceProvider(typeof(EditorApplication).Assembly, "XEngine.Editor.Resources.Locale"))
    .SetLocale("en"));
using var stream = EditorApplication.GetEmbeddedResource("Inter-Regular.ttf")!;
EditorTheme.DefaultFont = new FontFile(stream, FontSizeMode.Em);
using var theme = Origami.PushTheme(EditorTheme.BuildOrigamiTheme());
var root = Directory.CreateTempSubdirectory("crash-report-");
try
{
    string[] dirs = [root.FullName];
    Check(!CrashHandler.ShouldAutoOpenCrashReporter(false, false, false, null, null, true), "legacy auto-open setting");
    Check(CrashHandler.ReloadPendingCrashes(dirs) == 0, "empty history");
    CheckBadge(false);
    for (int i = 1; i <= 2; i++)
    {
        string path = Path.Combine(root.FullName, $"crash-{i}");
        File.WriteAllText(path + ".txt", $"Test crash {i}\n---- private log tail");
        new CrashRecord
        {
            Id = i.ToString(), TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(i),
            TextPath = path + ".txt", MetadataPath = path + ".json",
            ExceptionType = "TestException", Message = $"Test crash {i}", StackTrace = "test stack"
        }.Save();
    }
    Check(CrashHandler.ReloadPendingCrashes(dirs) == 2 && !BugReporterDialog.IsOpen &&
        !Toasts.HasActiveToasts && Modal.Count == 0, "silent recovery");
    CheckBadge(true);
    var latest = CrashHandler.PendingCrashPrefill!;
    Check(latest.CrashRecord?.Id == "2" && !latest.Description.Contains("private log tail"), "latest crash preview");
    CrashHandler.UpdateCrashStatus(latest.CrashRecord!, CrashReportStatus.Dismissed);
    Check(CrashHandler.PendingCrashCount == 1 && CrashHandler.PendingCrashPrefill?.CrashRecord?.Id == "1",
        "next pending crash");
    CheckBadge(true);

    var crash = CrashHandler.PendingCrashPrefill!.CrashRecord!;
    var payload = new BugReportPayload { Title = "Crash & test", Category = "Crash", CrashRecord = crash,
        Description = "steps to reproduce", AttachScreenshot = false, AttachEditorLog = false, AttachLogs = false };
    var bundle = BugReportBuilder.WriteBundleFull(payload, outputRootOverride: root.FullName);
    string? url = null, file = null, summary = null;
    var failed = LocalReportDelivery.LaunchGitHubIssue(payload, bundle,
        openUrl: _ => throw new IOException("No browser"), revealPath: s => file = s, setClipboard: _ => { });
    Check(!failed.Succeeded && file == null && crash.Status == CrashReportStatus.Pending, "failed handoff");
    var result = LocalReportDelivery.LaunchGitHubIssue(payload, bundle, openUrl: s => url = s,
        revealPath: s => file = s, setClipboard: s => summary = s);
    Check(result.Succeeded && url != null && url.StartsWith("https://github.com/FlameskyDexive/XEngine/issues/new?")
        && url.Contains("labels=bug%2Ccrash") && url.Contains("Crash%20%26%20test")
        && summary!.Contains("test stack") && file == bundle.ZipArchivePath && File.Exists(file), "Issue handoff");
    CrashHandler.UpdateCrashStatus(crash, CrashReportStatus.Sent);
    Check(CrashHandler.ReloadPendingCrashes(dirs) == 0 && CrashHandler.PendingCrashPrefill == null, "handled history");
    CheckBadge(false);

    File.WriteAllText(Path.Combine(root.FullName, "crash-20260514-120000.txt"), "Message: Legacy test");
    Check(CrashHandler.ReloadPendingCrashes(dirs) == 1, "legacy text log");
    CrashHandler.DismissAllPending();
    Check(CrashHandler.PendingCrashPrefill == null && CrashHandler.ReloadPendingCrashes(dirs) == 0,
        "legacy log stays dismissed after rename");

    var panel = new BugReporterPanel();
    panel.ApplyPrefill(latest);
    var form = Draw(paper => panel.OnGUI(paper, 500, 460));
    // Origami paints button captions directly onto the canvas. Count actual click targets in the footer.
    int actions = 0;
    for (int i = 0; i < form.ElementCount; i++)
    {
        ref var element = ref form.GetElementData(i);
        if (element.OnClick != null && element.Y >= 460 - 48 && element.Y + element.LayoutHeight <= 460)
            actions++;
    }
    Check(actions == 1 && Loc.Get("bugreport.action.github") == "GitHub Issue", "one Issue action at minimum size");
    form.Canvas.Dispose();

    var hub = new ProjectsViewModel(new ProjectLibrary(Path.Combine(root.FullName, "projects.json")), null!);
    hub.HasCrashNotice = true;
    Check(!hub.IsCrashNoticeExpanded, "Hub starts collapsed");
    hub.IsCrashNoticeExpanded = true;
    hub.DismissCrashNoticeCommand.Execute(null);
    Check(!hub.HasCrashNotice && !hub.IsCrashNoticeExpanded, "Hub dismiss");
    Check(HubCrashGuard.BuildEditorCrashGitHubUrl("Test", "crash", crash.TextPath)
        .StartsWith("https://github.com/FlameskyDexive/XEngine/issues/new?"), "Hub Issue URL");
    Console.WriteLine("PASS silent crash recovery, pending dot, Issue-only panel, GitHub draft, Hub dismissal");
}
finally
{
    root.Delete(recursive: true);
}

static Paper Draw(Action<Paper> draw)
{
    var paper = new Paper(new TestRenderer(), 500, 460, new FontAtlasSettings());
    paper.BeginFrame(.016f);
    Origami.BeginFrame(paper, .016f);
    draw(paper);
    Origami.EndFrame(paper);
    paper.EndFrame();
    return paper;
}

static void CheckBadge(bool expected)
{
    var paper = Draw(p => EditorApplication.DrawHeaderCrashBadge(p, 24, 4, CrashHandler.PendingCrashCount));
    int dots = 0;
    for (int i = 0; i < paper.ElementCount; i++)
    {
        ref var element = ref paper.GetElementData(i);
        if (element.LayoutWidth == 8 && element.LayoutHeight == 8 && element.IsNotInteractable)
        {
            ref var parent = ref paper.GetElementData(element.ParentIndex);
            Check(parent.OnClick != null && parent.LayoutWidth == 24, "clickable toolbar target");
            dots++;
        }
    }
    Check(dots == (expected ? 1 : 0), "expected one dot only when pending");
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
