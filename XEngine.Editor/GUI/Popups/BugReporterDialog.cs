using System;
using System.IO;

using XEngine.Async;
using XEngine.Editor.Core;
using XEngine.Editor.Core.BugReport;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Rosetta;
using XEngine.Vector;

namespace XEngine.Editor.GUI.Popups;

/// <summary>Data <see cref="CrashHandler"/> injects into the dialog when it prompts about a crash.</summary>
public sealed class BugReportPrefill
{
    public string Title = "";
    public int CategoryIndex;
    public string Description = "";
    public string? CrashFilePath;
    public CrashRecord? CrashRecord;
}

/// <summary>
/// Unity-style Bug Reporter facade (Help/Report a Bug). Opens a non-blocking owned floating
/// <see cref="BugReporterPanel"/> window instead of a full-window modal backdrop, so neither
/// interactive editing nor AI/MCP popup workflows are ever blocked while inspecting or filing a bug.
/// </summary>
public static class BugReporterDialog
{
    public const int CategoryBug = 0;
    public const int CategoryCrash = 1;
    public const int CategoryPerformance = 2;
    public const int CategoryFeature = 3;
    public const int CategoryOther = 4;

    public static bool IsOpen =>
        EditorApplication.Instance?.FindOpenPanel(typeof(BugReporterPanel)) != null;

    public static void Open(BugReportPrefill? prefill = null)
    {
        prefill ??= CrashHandler.ConsumePendingCrashPrefill();
        var app = EditorApplication.Instance;
        if (app == null) return;

        if (app.FindOpenPanel(typeof(BugReporterPanel)) is BugReporterPanel existing)
        {
            if (prefill != null) existing.ApplyPrefill(prefill);
            app.OpenPanel(typeof(BugReporterPanel));
            return;
        }

        var panel = new BugReporterPanel();
        panel.ApplyPrefill(prefill);
        app.OpenPanelInstance(panel, width: 580f, height: 600f);
    }

    public static void Close()
    {
        var app = EditorApplication.Instance;
        if (app?.FindOpenPanel(typeof(BugReporterPanel)) is BugReporterPanel existing)
            app.ClosePanel(existing);
    }
}

/// <summary>
/// Non-blocking scrollable Bug Reporter panel (opened in an owned floating editor window).
/// Collects a title, category, description, and optional contact email, attaches recent logs
/// plus a game-view screenshot, and mails the report via SMTP after writing a local copy under
/// <c>Logs/BugReports/</c>.
/// </summary>
public sealed class BugReporterPanel : DockPanel
{
    private const float FooterHeight = 44f;

    private string _title = "";
    private int _category = BugReporterDialog.CategoryBug;
    private string _description = "";
    private string _email = "";
    private bool _attachLogs = true;
    private bool _attachScreenshot = true;
    private string? _crashFile;
    private bool _sending;
    private string _error = "";
    private string _sysInfoPreview = "";

    private bool _smtpExpanded;
    private string _smtpHost = "";
    private string _smtpPort = "587";
    private bool _smtpSsl = true;
    private string _smtpUser = "";
    private string _smtpPass = "";
    private string _smtpTo = "";
    private bool _initialized;

    public override string Title => Loc.Get("bugreport.title");
    public override string Icon => EditorIcons.Bug;
    public override Float2 MinimumSize => new(460f, 420f);

    public void ApplyPrefill(BugReportPrefill? prefill)
    {
        _title = prefill?.Title ?? "";
        _category = prefill?.CategoryIndex ?? BugReporterDialog.CategoryBug;
        _description = prefill?.Description ?? "";
        _crashFile = prefill?.CrashFilePath;
        _email = EditorSettings.Instance.BugReportUserEmail;
        _attachLogs = true;
        _attachScreenshot = true;
        _sending = false;
        _error = "";
        _sysInfoPreview = BugReportBuilder.BuildSystemInfo();
        LoadSmtpEditState();
        _smtpExpanded = false;
        _initialized = true;
    }

    private void EnsureInitialized()
    {
        if (!_initialized)
            ApplyPrefill(CrashHandler.ConsumePendingCrashPrefill());
    }

    private static string[] CategoryLabels() =>
    [
        Loc.Get("bugreport.cat.bug"),
        Loc.Get("bugreport.cat.crash"),
        Loc.Get("bugreport.cat.performance"),
        Loc.Get("bugreport.cat.feature"),
        Loc.Get("bugreport.cat.other"),
    ];

    public override void OnGUI(Paper paper, float width, float height)
    {
        EnsureInitialized();
        var font = EditorTheme.DefaultFont;
        float scrollH = MathF.Max(80f, height - FooterHeight);

        using (paper.Column("bug_panel_root")
                   .Width(width).Height(height)
                   .BackgroundColor(EditorTheme.Neutral200)
                   .Clip()
                   .Enter())
        {
            // Scrollable form body so expanding System Info / SMTP never clips Cancel / Send.
            Origami.ScrollView(paper, "bug_scroll", width, scrollH).Body(() =>
            {
                using (paper.Column("bug_body")
                           .Width(UnitValue.Stretch()).Height(UnitValue.Auto)
                           .Padding(14, 14, 10, 12).RowBetween(8).Enter())
                {
                    EditorGUI.Row(paper, "bug_title", Loc.Get("bugreport.title_field"), () =>
                        Origami.TextField(paper, "bug_title_f", _title, v => _title = v)
                            .Placeholder(Loc.Get("bugreport.title_ph")).Width(UnitValue.Stretch()).Show());

                    EditorGUI.Row(paper, "bug_cat", Loc.Get("bugreport.category"), () =>
                        Origami.Dropdown(paper, "bug_cat_f", _category, idx => _category = idx, CategoryLabels())
                            .Width(220).Show());

                    EditorGUI.Row(paper, "bug_email", Loc.Get("bugreport.email"), () =>
                        Origami.TextField(paper, "bug_email_f", _email, v => _email = v)
                            .Placeholder(Loc.Get("bugreport.email_ph")).Width(UnitValue.Stretch()).Show());

                    Origami.TextArea(paper, "bug_desc", _description, v => _description = v, rows: 8)
                        .Placeholder(Loc.Get("bugreport.description_ph")).Width(UnitValue.Stretch()).Show();

                    using (paper.Row("bug_attach").Width(UnitValue.Stretch()).Height(EditorTheme.RowHeight).RowBetween(18).Enter())
                    {
                        Origami.Checkbox(paper, "bug_logs", _attachLogs, v => _attachLogs = v)
                            .LabelRight(Loc.Get("bugreport.attach_logs")).Show();
                        Origami.Checkbox(paper, "bug_shot", _attachScreenshot, v => _attachScreenshot = v)
                            .LabelRight(Loc.Get("bugreport.attach_screenshot")).Show();
                    }

                    if (_crashFile != null && font != null)
                    {
                        paper.Box("bug_crash")
                            .Width(UnitValue.Stretch()).Height(18)
                            .Text(Loc.Get("bugreport.attach_crash", new { file = Path.GetFileName(_crashFile) }), font)
                            .TextColor(EditorTheme.Amber400)
                            .FontSize(EditorTheme.FontSizeSmall)
                            .Alignment(TextAlignment.MiddleLeft);
                    }

                    Origami.Foldout(paper, "bug_sys", Loc.Get("bugreport.sysinfo"))
                        .Body(() =>
                        {
                            if (font != null)
                                paper.Box("bug_sys_txt")
                                    .Width(UnitValue.Stretch()).Height(UnitValue.Auto).MinHeight(40)
                                    .Text(_sysInfoPreview, font)
                                    .TextColor(EditorTheme.Ink300)
                                    .FontSize(EditorTheme.FontSizeSmall)
                                    .Alignment(TextAlignment.Left)
                                    .Wrap(Scribe.TextWrapMode.Wrap);
                        });

                    DrawSmtpSection(paper, font);

                    if (font != null && _error.Length > 0)
                    {
                        paper.Box("bug_err")
                            .Width(UnitValue.Stretch()).Height(UnitValue.Auto).MinHeight(18)
                            .Text(_error, font)
                            .TextColor(EditorTheme.Red400)
                            .FontSize(EditorTheme.FontSizeSmall)
                            .Alignment(TextAlignment.Left)
                            .Wrap(Scribe.TextWrapMode.Wrap);
                    }
                }
            });

            // Pinned footer bar: always reachable regardless of scroll or foldout state.
            paper.Box("bug_fdiv")
                .Width(width).Height(1)
                .BackgroundColor(EditorTheme.BorderSoft)
                .IsNotInteractable();

            using (paper.Row("bug_btns")
                       .Width(width).Height(FooterHeight - 1f)
                       .BackgroundColor(EditorTheme.Toolbar)
                       .Padding(14, 14, 8, 8)
                       .ChildLeft(UnitValue.Stretch()).RowBetween(8).Enter())
            {
                Origami.Button(paper, "bug_cancel", Loc.Get("common.cancel"), CloseSelf).Width(100).Show();

                if (_sending)
                {
                    using (paper.Box("bug_send_busy")
                               .Width(110).Height(EditorTheme.RowHeight).Rounded(3)
                               .BackgroundColor(EditorTheme.Neutral200)
                               .BorderWidth(1).BorderColor(EditorTheme.Neutral100).Enter())
                    {
                        if (font != null)
                            paper.Box("bug_send_busy_lbl")
                                .Width(UnitValue.Stretch()).Height(EditorTheme.RowHeight)
                                .Text(Loc.Get("bugreport.sending"), font)
                                .TextColor(EditorTheme.Ink300)
                                .FontSize(EditorTheme.FontSize)
                                .Alignment(TextAlignment.MiddleCenter);
                    }
                }
                else
                {
                    Origami.Button(paper, "bug_send", Loc.Get("bugreport.send"), DoSend)
                        .Primary().Width(110).Show();
                }
            }
        }
    }

    private void DrawSmtpSection(Paper paper, Scribe.FontFile? font)
    {
        bool configured = BugReportMailer.IsConfigured(EditorSettings.Instance);
        string header = configured
            ? Loc.Get("bugreport.smtp.title")
            : Loc.Get("bugreport.smtp.title") + " — " + Loc.Get("bugreport.smtp.unconfigured");

        Origami.Foldout(paper, "bug_smtp", header)
            .DefaultExpanded(_smtpExpanded)
            .Body(() =>
            {
                using (paper.Column("bug_smtp_body").Width(UnitValue.Stretch()).RowBetween(6).Enter())
                {
                    EditorGUI.Row(paper, "bug_smtp_host", Loc.Get("bugreport.smtp.host"), () =>
                        Origami.TextField(paper, "bug_smtp_host_f", _smtpHost, v => _smtpHost = v)
                            .Width(UnitValue.Stretch()).Show());
                    EditorGUI.Row(paper, "bug_smtp_port", Loc.Get("bugreport.smtp.port"), () =>
                        Origami.TextField(paper, "bug_smtp_port_f", _smtpPort, v => _smtpPort = v)
                            .Width(100).Show());
                    Origami.Checkbox(paper, "bug_smtp_ssl", _smtpSsl, v => _smtpSsl = v)
                        .LabelRight(Loc.Get("bugreport.smtp.ssl")).Show();
                    EditorGUI.Row(paper, "bug_smtp_user", Loc.Get("bugreport.smtp.user"), () =>
                        Origami.TextField(paper, "bug_smtp_user_f", _smtpUser, v => _smtpUser = v)
                            .Width(UnitValue.Stretch()).Show());
                    EditorGUI.Row(paper, "bug_smtp_pass", Loc.Get("bugreport.smtp.password"), () =>
                        Origami.PasswordField(paper, "bug_smtp_pass_f", _smtpPass, v => _smtpPass = v)
                            .Width(UnitValue.Stretch()).Show());
                    EditorGUI.Row(paper, "bug_smtp_to", Loc.Get("bugreport.smtp.to"), () =>
                        Origami.TextField(paper, "bug_smtp_to_f", _smtpTo, v => _smtpTo = v)
                            .Width(UnitValue.Stretch()).Show());

                    Origami.Button(paper, "bug_smtp_save", Loc.Get("bugreport.smtp.save"), SaveSmtpSettings)
                        .Primary().Width(100).Show();

                    if (font != null)
                    {
                        paper.Box("bug_smtp_hint")
                            .Width(UnitValue.Stretch()).Height(UnitValue.Auto).MinHeight(16)
                            .Text(Loc.Get("bugreport.smtp.hint"), font)
                            .TextColor(EditorTheme.Ink300)
                            .FontSize(EditorTheme.FontSizeSmall)
                            .Alignment(TextAlignment.Left)
                            .Wrap(Scribe.TextWrapMode.Wrap);
                    }
                }
            });
    }

    private void LoadSmtpEditState()
    {
        var s = EditorSettings.Instance;
        _smtpHost = s.BugReportSmtpHost;
        _smtpPort = s.BugReportSmtpPort.ToString();
        _smtpSsl = s.BugReportSmtpEnableSsl;
        _smtpUser = s.BugReportSmtpUserName;
        _smtpPass = s.BugReportSmtpPassword;
        _smtpTo = s.BugReportToAddress;
    }

    private void SaveSmtpSettings()
    {
        var s = EditorSettings.Instance;
        s.BugReportSmtpHost = _smtpHost.Trim();
        s.BugReportSmtpPort = int.TryParse(_smtpPort.Trim(), out int port) && port > 0 ? port : 587;
        s.BugReportSmtpEnableSsl = _smtpSsl;
        s.BugReportSmtpUserName = _smtpUser.Trim();
        s.BugReportSmtpPassword = _smtpPass;
        if (!string.IsNullOrWhiteSpace(_smtpTo.Trim()))
            s.BugReportToAddress = _smtpTo.Trim();
        s.Save();
        _error = "";
    }

    private void DoSend()
    {
        if (_sending) return;

        if (string.IsNullOrWhiteSpace(_title) || string.IsNullOrWhiteSpace(_description))
        {
            _error = Loc.Get("bugreport.err_required");
            return;
        }

        var settings = EditorSettings.Instance;
        if (!BugReportMailer.IsConfigured(settings))
        {
            _smtpExpanded = true;
            _error = Loc.Get("bugreport.err_smtp");
            return;
        }

        _sending = true;
        _error = "";

        settings.BugReportUserEmail = _email.Trim();
        settings.Save();

        var payload = new BugReportPayload
        {
            Title = _title.Trim(),
            Category = CategoryLabels()[_category],
            Description = _description.Trim(),
            UserEmail = _email.Trim(),
            AttachLogs = _attachLogs,
            AttachScreenshot = _attachScreenshot,
            CrashFilePath = _crashFile,
        };

        string bundleDir;
        string logsPath;
        string? screenshotPath;
        try
        {
            bundleDir = BugReportBuilder.WriteBundle(payload, out logsPath, out screenshotPath);
        }
        catch (Exception ex)
        {
            _sending = false;
            _error = Loc.Get("bugreport.bundle_failed", new { error = ex.Message });
            return;
        }

        BugReportMailer.SendAsync(payload, bundleDir, logsPath, screenshotPath,
                (ok, message) => OnSendDone(ok, message, bundleDir))
            .Forget();
    }

    private void OnSendDone(bool ok, string message, string bundleDir)
    {
        _sending = false;
        if (ok)
        {
            CloseSelf();
            Toasts.Success(Loc.Get("bugreport.sent"), Loc.Get("bugreport.sent_msg"));
            return;
        }

        _error = Loc.Get("bugreport.send_failed", new { error = message })
                 + "\n" + Loc.Get("bugreport.saved_local", new { path = bundleDir });
        Toasts.Error(Loc.Get("bugreport.send_failed_title"), message);
    }

    private void CloseSelf()
    {
        EditorApplication.Instance?.ClosePanel(this);
    }
}
