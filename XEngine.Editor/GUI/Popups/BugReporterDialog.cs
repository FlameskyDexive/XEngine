// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;

using XEngine.Async;
using XEngine.Editor.Core;
using XEngine.Editor.Core.BugReport;
using XEngine.Editor.Theming;
using XEngine.Editor.Utils;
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
/// Non-blocking Bug &amp; Crash Reporter facade (Help/Report a Bug and Crash Badge).
/// Opens an owned floating <see cref="BugReporterPanel"/> window instead of a full-window modal
/// backdrop so neither interactive editing nor AI/MCP workflows are ever blocked.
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
            else existing.RefreshCrashHistory();
            app.OpenPanel(typeof(BugReporterPanel));
            return;
        }

        var panel = new BugReporterPanel();
        panel.ApplyPrefill(prefill);
        app.OpenPanelInstance(panel, width: 650f, height: 680f);
    }

    public static void Close()
    {
        var app = EditorApplication.Instance;
        if (app?.FindOpenPanel(typeof(BugReporterPanel)) is BugReporterPanel existing)
            app.ClosePanel(existing);
    }
}

/// <summary>
/// Non-blocking scrollable Bug &amp; Crash Reporter panel supporting:
/// <list type="bullet">
/// <item>Crash history selector with live Pending/Sent/Dismissed status and one-click Ignore/Open Log.</item>
/// <item>Zero-config local delivery: System Mail (<c>mailto:</c> + auto-highlighted <c>.zip</c>),
/// <c>.eml</c> draft with embedded <c>.zip</c> attachment, pre-filled GitHub Issue, and Export <c>.zip</c>.</item>
/// <item>One-click online upload via Sentry / GlitchTip / Bugsink Envelope v7 when a public DSN is configured.</item>
/// <item>Collapsed optional Advanced SMTP fallback for custom mail servers.</item>
/// </list>
/// </summary>
public sealed class BugReporterPanel : DockPanel
{
    private const float FooterHeight = 48f;

    private string _title = "";
    private int _category = BugReporterDialog.CategoryBug;
    private string _description = "";
    private string _email = "";
    private bool _attachLogs = true;
    private bool _attachEditorLog = true;
    private bool _attachScreenshot = true;
    private bool _redactPaths = true;

    private string? _crashFile;
    private CrashRecord? _crashRecord;
    private IReadOnlyList<CrashRecord> _crashHistory = Array.Empty<CrashRecord>();
    private string[] _crashPickerLabels = Array.Empty<string>();
    private int _selectedCrashIndex; // 0 = manual bug report (no crash), 1..N = _crashHistory[idx - 1]

    private bool _sending;
    private string _error = "";
    private string _statusNotice = "";
    private string _sysInfoPreview = "";

    private string _dsnInput = "";
    private string _smtpHost = "";
    private string _smtpPort = "587";
    private bool _smtpSsl = true;
    private string _smtpUser = "";
    private string _smtpPass = "";
    private string _smtpTo = "";
    private bool _initialized;

    public override string Title => Loc.Get("bugreport.title");
    public override string Icon => EditorIcons.Bug;
    public override Float2 MinimumSize => new(500f, 460f);

    public void ApplyPrefill(BugReportPrefill? prefill)
    {
        var s = EditorSettings.Instance;
        _crashHistory = CrashHandler.RefreshHistory();
        RebuildCrashPickerLabels();

        _title = prefill?.Title ?? "";
        _category = prefill?.CategoryIndex ?? BugReporterDialog.CategoryBug;
        _description = prefill?.Description ?? "";
        _crashFile = prefill?.CrashFilePath;
        _crashRecord = prefill?.CrashRecord;
        _selectedCrashIndex = 0;

        if (_crashRecord != null)
        {
            _selectedCrashIndex = FindCrashIndex(_crashRecord.Id);
        }
        else if (!string.IsNullOrWhiteSpace(_crashFile))
        {
            _selectedCrashIndex = FindCrashIndexByPath(_crashFile);
            if (_selectedCrashIndex > 0)
                _crashRecord = _crashHistory[_selectedCrashIndex - 1];
        }
        else if (prefill == null && _crashHistory.Count > 0 && _crashHistory[0].Status == CrashReportStatus.Pending)
        {
            // When the user opens Help -> Report a Bug or clicks the Crash Badge while a pending
            // crash exists, preselect the newest pending crash automatically.
            SelectCrashByPickerIndex(1);
        }

        _email = s.BugReportUserEmail;
        _attachLogs = true;
        _attachEditorLog = s.CrashIncludeEditorLogTail;
        _attachScreenshot = _crashRecord == null;
        _redactPaths = s.CrashRedactUserPaths;
        _sending = false;
        _error = "";
        _statusNotice = "";
        _sysInfoPreview = BugReportBuilder.BuildSystemInfo(_redactPaths);
        LoadConfigEditState();
        _initialized = true;
    }

    internal void RefreshCrashHistory()
    {
        _crashHistory = CrashHandler.RefreshHistory();
        RebuildCrashPickerLabels();
        if (_crashRecord != null)
            _selectedCrashIndex = FindCrashIndex(_crashRecord.Id);
    }

    private void EnsureInitialized()
    {
        if (!_initialized)
            ApplyPrefill(CrashHandler.ConsumePendingCrashPrefill());
    }

    private void RebuildCrashPickerLabels()
    {
        int n = _crashHistory.Count;
        var labels = new string[n + 1];
        labels[0] = Loc.Get("bugreport.crash.none");
        for (int i = 0; i < n; i++)
        {
            CrashRecord rec = _crashHistory[i];
            string statusTag = rec.Status switch
            {
                CrashReportStatus.Pending => Loc.Get("bugreport.status.pending"),
                CrashReportStatus.Sent => Loc.Get("bugreport.status.sent"),
                _ => Loc.Get("bugreport.status.dismissed"),
            };
            string time = rec.TimestampUtc.ToLocalTime().ToString("MM-dd HH:mm");
            labels[i + 1] = $"[{statusTag}] {time}  {rec.ShortSummary()}";
        }
        _crashPickerLabels = labels;
    }

    private int FindCrashIndex(string id)
    {
        for (int i = 0; i < _crashHistory.Count; i++)
        {
            if (string.Equals(_crashHistory[i].Id, id, StringComparison.OrdinalIgnoreCase))
                return i + 1;
        }
        return 0;
    }

    private int FindCrashIndexByPath(string path)
    {
        string full = Path.GetFullPath(path);
        for (int i = 0; i < _crashHistory.Count; i++)
        {
            string? candidate = _crashHistory[i].TextPath;
            if (!string.IsNullOrWhiteSpace(candidate) &&
                string.Equals(Path.GetFullPath(candidate), full, StringComparison.OrdinalIgnoreCase))
                return i + 1;
        }
        return 0;
    }

    private void SelectCrashByPickerIndex(int idx)
    {
        _selectedCrashIndex = Math.Clamp(idx, 0, _crashHistory.Count);
        _error = "";
        _statusNotice = "";
        if (_selectedCrashIndex == 0)
        {
            _crashRecord = null;
            _crashFile = null;
            return;
        }

        CrashRecord rec = _crashHistory[_selectedCrashIndex - 1];
        BugReportPrefill prefill = CrashHandler.CreatePrefillForRecord(rec);
        _crashRecord = rec;
        _crashFile = rec.TextPath;
        _title = prefill.Title;
        _category = BugReporterDialog.CategoryCrash;
        _description = prefill.Description;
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
        bool onlineConfigured = SentryEnvelopeTransport.IsConfigured(EditorSettings.Instance);

        using (paper.Column("bug_panel_root")
                   .Width(width).Height(height)
                   .BackgroundColor(EditorTheme.Neutral200)
                   .Clip()
                   .Enter())
        {
            // Scrollable form body so expanding System Info / Cloud / SMTP never clips the footer.
            Origami.ScrollView(paper, "bug_scroll", width, scrollH).Body(() =>
            {
                using (paper.Column("bug_body")
                           .Width(UnitValue.Stretch()).Height(UnitValue.Auto)
                           .Padding(14, 14, 12, 14).ColBetween(8).Enter())
                {
                    if (_crashHistory.Count > 0)
                        DrawCrashHistorySection(paper, font);

                    EditorGUI.Row(paper, "bug_title", Loc.Get("bugreport.title_field"), () =>
                        Origami.TextField(paper, "bug_title_f", _title, v => _title = v)
                            .Placeholder(Loc.Get("bugreport.title_ph")).Width(UnitValue.Stretch()).Show());

                    EditorGUI.Row(paper, "bug_cat", Loc.Get("bugreport.category"), () =>
                        Origami.Dropdown(paper, "bug_cat_f", _category, idx => _category = idx, CategoryLabels())
                            .Width(220).Show());

                    EditorGUI.Row(paper, "bug_email", Loc.Get("bugreport.email"), () =>
                        Origami.TextField(paper, "bug_email_f", _email, v => _email = v)
                            .Placeholder(Loc.Get("bugreport.email_ph")).Width(UnitValue.Stretch()).Show());

                    Origami.TextArea(paper, "bug_desc", _description, v => _description = v, rows: 7)
                        .Placeholder(Loc.Get("bugreport.description_ph")).Width(UnitValue.Stretch()).Show();

                    // Diagnostics & privacy checkboxes (2 aligned columns)
                    using (paper.Row("bug_attach_1").Width(UnitValue.Stretch()).Height(EditorTheme.RowHeight).RowBetween(12).Enter())
                    {
                        using (paper.Box("bug_attach_1a").Width(UnitValue.StretchOne).Height(EditorTheme.RowHeight).Enter())
                            Origami.Checkbox(paper, "bug_logs", _attachLogs, v => _attachLogs = v)
                                .LabelRight(Loc.Get("bugreport.attach_logs")).Show();
                        using (paper.Box("bug_attach_1b").Width(UnitValue.StretchOne).Height(EditorTheme.RowHeight).Enter())
                            Origami.Checkbox(paper, "bug_edlog", _attachEditorLog, v => _attachEditorLog = v)
                                .LabelRight(Loc.Get("bugreport.attach_editor_log")).Show();
                    }

                    using (paper.Row("bug_attach_2").Width(UnitValue.Stretch()).Height(EditorTheme.RowHeight).RowBetween(12).Enter())
                    {
                        using (paper.Box("bug_attach_2a").Width(UnitValue.StretchOne).Height(EditorTheme.RowHeight).Enter())
                            Origami.Checkbox(paper, "bug_shot", _attachScreenshot, v => _attachScreenshot = v)
                                .LabelRight(Loc.Get("bugreport.attach_screenshot")).Show();
                        using (paper.Box("bug_attach_2b").Width(UnitValue.StretchOne).Height(EditorTheme.RowHeight).Enter())
                            Origami.Checkbox(paper, "bug_redact", _redactPaths, v =>
                            {
                                _redactPaths = v;
                                _sysInfoPreview = BugReportBuilder.BuildSystemInfo(_redactPaths);
                            }).LabelRight(Loc.Get("bugreport.redact_paths")).Show();
                    }

                    if (font != null)
                    {
                        paper.Box("bug_delivery_hint")
                            .Width(UnitValue.Stretch()).Height(UnitValue.Auto).MinHeight(16)
                            .Text(onlineConfigured
                                ? Loc.Get("bugreport.delivery.hint_online")
                                : Loc.Get("bugreport.delivery.hint_local"), font)
                            .TextColor(EditorTheme.Ink300)
                            .FontSize(EditorTheme.FontSizeSmall)
                            .Alignment(TextAlignment.Left)
                            .Wrap(Scribe.TextWrapMode.Wrap);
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

                    DrawCloudDsnSection(paper, font, onlineConfigured);
                    DrawSmtpSection(paper, font);

                    if (font != null && _statusNotice.Length > 0)
                    {
                        paper.Box("bug_ok")
                            .Width(UnitValue.Stretch()).Height(UnitValue.Auto).MinHeight(18)
                            .Text(_statusNotice, font)
                            .TextColor(EditorTheme.Green400)
                            .FontSize(EditorTheme.FontSizeSmall)
                            .Alignment(TextAlignment.Left)
                            .Wrap(Scribe.TextWrapMode.Wrap);
                    }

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

            // Pinned zero-config delivery footer bar
            paper.Box("bug_fdiv")
                .Width(width).Height(1)
                .BackgroundColor(EditorTheme.BorderSoft)
                .IsNotInteractable();

            bool narrow = width < 540f;
            float zipW = narrow ? 82f : 96f;
            float ghW = narrow ? 88f : 104f;
            float emlW = narrow ? 74f : 88f;
            float mailW = narrow ? 88f : 104f;
            float onlineW = narrow ? 96f : 112f;

            using (paper.Row("bug_btns")
                       .Width(width).Height(FooterHeight - 1f)
                       .BackgroundColor(EditorTheme.Toolbar)
                       .Padding(12, 12, 9, 9)
                       .RowBetween(6).Enter())
            {
                Origami.Button(paper, "bug_zip", Loc.Get("bugreport.action.export_zip"), DoExportZip)
                    .Width(zipW).Show();

                Origami.Button(paper, "bug_gh", Loc.Get("bugreport.action.github"), DoOpenGitHubIssue)
                    .Width(ghW).Show();

                paper.Box("bug_btn_spacer").Width(UnitValue.StretchOne).IsNotInteractable();

                if (_sending)
                {
                    using (paper.Box("bug_send_busy")
                               .Width(116).Height(EditorTheme.RowHeight).Rounded(3)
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
                    Origami.Button(paper, "bug_eml", Loc.Get("bugreport.action.eml_draft"), DoOpenEmlDraft)
                        .Width(emlW).Show();

                    var mailBtn = Origami.Button(paper, "bug_mailto", Loc.Get("bugreport.action.mail_client"), DoOpenMailClient)
                        .Width(mailW);
                    if (!onlineConfigured) mailBtn.Primary();
                    mailBtn.Show();

                    if (onlineConfigured)
                    {
                        Origami.Button(paper, "bug_send_online", Loc.Get("bugreport.action.send_online"), DoSendOnline)
                            .Primary().Width(onlineW).Show();
                    }
                }
            }
        }
    }

    private void DrawCrashHistorySection(Paper paper, Scribe.FontFile? font)
    {
        using (paper.Column("bug_crash_card")
                   .Width(UnitValue.Stretch()).Height(UnitValue.Auto)
                   .Padding(10, 10, 8, 10).ColBetween(8)
                   .Rounded(EditorTheme.Roundness)
                   .BackgroundColor(EditorTheme.Neutral300)
                   .BorderWidth(1).BorderColor(_crashRecord?.Status == CrashReportStatus.Pending
                       ? EditorTheme.Amber400
                       : EditorTheme.BorderSoft)
                   .Enter())
        {
            EditorGUI.Row(paper, "bug_crash_pick", Loc.Get("bugreport.crash.record"), () =>
                Origami.Dropdown(paper, "bug_crash_pick_f", _selectedCrashIndex, SelectCrashByPickerIndex, _crashPickerLabels)
                    .Width(UnitValue.Stretch()).Show());

            if (_crashRecord != null)
            {
                using (paper.Row("bug_crash_meta").Width(UnitValue.Stretch()).Height(30f).RowBetween(8).Enter())
                {
                    if (font != null)
                    {
                        var statusColor = _crashRecord.Status switch
                        {
                            CrashReportStatus.Pending => EditorTheme.Amber400,
                            CrashReportStatus.Sent => EditorTheme.Green400,
                            _ => EditorTheme.Ink300,
                        };
                        string meta = $"{_crashRecord.Kind}  •  #{_crashRecord.Fingerprint}";
                        if (!string.IsNullOrWhiteSpace(_crashRecord.DeviceFaultBlobPath))
                            meta += "  •  GPU Fault";
                        paper.Box("bug_crash_meta_txt")
                            .Width(UnitValue.StretchOne).Height(30f)
                            .Text(meta, font).TextColor(statusColor)
                            .FontSize(EditorTheme.FontSizeSmall)
                            .Alignment(TextAlignment.MiddleLeft)
                            .TextTruncate();
                    }

                    Origami.Button(paper, "bug_open_log", Loc.Get("bugreport.action.open_log"), () =>
                    {
                        if (!string.IsNullOrWhiteSpace(_crashRecord.TextPath) && File.Exists(_crashRecord.TextPath))
                            EditorUtils.OpenFileSystemPath(_crashRecord.TextPath);
                    }).Width(80).Show();

                    if (_crashRecord.Status == CrashReportStatus.Pending)
                    {
                        Origami.Button(paper, "bug_dismiss_crash", Loc.Get("bugreport.action.dismiss"), () =>
                        {
                            CrashHandler.UpdateCrashStatus(_crashRecord, CrashReportStatus.Dismissed);
                            RefreshCrashHistory();
                            _statusNotice = Loc.Get("bugreport.crash.dismissed_msg");
                        }).Width(74).Show();
                    }
                }
            }
        }
    }

    private void DrawCloudDsnSection(Paper paper, Scribe.FontFile? font, bool configured)
    {
        string header = configured
            ? Loc.Get("bugreport.cloud.title") + " — " + Loc.Get("bugreport.cloud.configured")
            : Loc.Get("bugreport.cloud.title") + " — " + Loc.Get("bugreport.cloud.optional");

        Origami.Foldout(paper, "bug_cloud", header)
            .Body(() =>
            {
                using (paper.Column("bug_cloud_body").Width(UnitValue.Stretch()).ColBetween(6).Enter())
                {
                    EditorGUI.Row(paper, "bug_dsn", Loc.Get("bugreport.cloud.dsn"), () =>
                        Origami.TextField(paper, "bug_dsn_f", _dsnInput, v => _dsnInput = v)
                            .Placeholder("https://<public-key>@<host>/<project-id>")
                            .Width(UnitValue.Stretch()).Show());

                    using (paper.Row("bug_cloud_btns").Width(UnitValue.Stretch()).Height(30f).RowBetween(8).Enter())
                    {
                        Origami.Button(paper, "bug_dsn_save", Loc.Get("bugreport.smtp.save"), SaveCloudSettings)
                            .Primary().Width(90).Show();
                    }

                    if (font != null)
                    {
                        paper.Box("bug_cloud_hint")
                            .Width(UnitValue.Stretch()).Height(UnitValue.Auto).MinHeight(16)
                            .Text(Loc.Get("bugreport.cloud.hint"), font)
                            .TextColor(EditorTheme.Ink300)
                            .FontSize(EditorTheme.FontSizeSmall)
                            .Alignment(TextAlignment.Left)
                            .Wrap(Scribe.TextWrapMode.Wrap);
                    }
                }
            });
    }

    private void DrawSmtpSection(Paper paper, Scribe.FontFile? font)
    {
        bool configured = BugReportMailer.IsConfigured(EditorSettings.Instance);
        string header = configured
            ? Loc.Get("bugreport.smtp.advanced_title")
            : Loc.Get("bugreport.smtp.advanced_title") + " — " + Loc.Get("bugreport.cloud.optional");

        Origami.Foldout(paper, "bug_smtp", header)
            .Body(() =>
            {
                using (paper.Column("bug_smtp_body").Width(UnitValue.Stretch()).ColBetween(6).Enter())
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

                    using (paper.Row("bug_smtp_btns").Width(UnitValue.Stretch()).Height(30f).RowBetween(8).Enter())
                    {
                        Origami.Button(paper, "bug_smtp_save", Loc.Get("bugreport.smtp.save"), SaveSmtpSettings)
                            .Width(90).Show();
                        Origami.Button(paper, "bug_smtp_send", Loc.Get("bugreport.action.send_smtp"), DoSendSmtp)
                            .Width(120).Show();
                    }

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

    private void LoadConfigEditState()
    {
        var s = EditorSettings.Instance;
        _dsnInput = s.BugReportCrashDsn;
        _smtpHost = s.BugReportSmtpHost;
        _smtpPort = s.BugReportSmtpPort.ToString();
        _smtpSsl = s.BugReportSmtpEnableSsl;
        _smtpUser = s.BugReportSmtpUserName;
        _smtpPass = s.BugReportSmtpPassword;
        _smtpTo = s.BugReportToAddress;
    }

    private void SaveCloudSettings()
    {
        string trimmed = _dsnInput.Trim();
        if (trimmed.Length > 0 && !SentryEnvelopeTransport.TryParseDsn(trimmed, out _))
        {
            _error = Loc.Get("bugreport.cloud.invalid_dsn");
            return;
        }
        var s = EditorSettings.Instance;
        s.BugReportCrashDsn = trimmed;
        s.Save();
        _error = "";
        _statusNotice = Loc.Get("bugreport.cloud.saved");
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
        _statusNotice = Loc.Get("bugreport.smtp.saved");
    }

    private bool TryBuildPayloadAndBundle(bool requireDescription, out BugReportPayload payload, out BugReportBundle bundle)
    {
        payload = default!;
        bundle = default!;
        _error = "";
        _statusNotice = "";

        if (requireDescription && (string.IsNullOrWhiteSpace(_title) || string.IsNullOrWhiteSpace(_description)))
        {
            _error = Loc.Get("bugreport.err_required");
            return false;
        }

        var settings = EditorSettings.Instance;
        settings.BugReportUserEmail = _email.Trim();
        settings.CrashRedactUserPaths = _redactPaths;
        settings.CrashIncludeEditorLogTail = _attachEditorLog;
        settings.Save();

        payload = new BugReportPayload
        {
            Title = string.IsNullOrWhiteSpace(_title)
                ? (_crashRecord?.ShortSummary() ?? Loc.Get("bugreport.title"))
                : _title.Trim(),
            Category = CategoryLabels()[_category],
            Description = _description.Trim(),
            UserEmail = _email.Trim(),
            AttachLogs = _attachLogs,
            AttachEditorLog = _attachEditorLog,
            AttachScreenshot = _attachScreenshot,
            RedactUserPaths = _redactPaths,
            CrashFilePath = _crashFile,
            CrashRecord = _crashRecord,
        };

        try
        {
            bundle = BugReportBuilder.WriteBundleFull(payload, createZip: true);
            return true;
        }
        catch (Exception ex)
        {
            _error = Loc.Get("bugreport.bundle_failed", new { error = ex.Message });
            return false;
        }
    }

    private void DoSendOnline()
    {
        if (_sending) return;
        string dsn = SentryEnvelopeTransport.ResolveEffectiveDsn(EditorSettings.Instance);
        if (!SentryEnvelopeTransport.TryParseDsn(dsn, out _))
        {
            _error = Loc.Get("bugreport.cloud.invalid_dsn");
            return;
        }
        if (!TryBuildPayloadAndBundle(requireDescription: true, out BugReportPayload payload, out BugReportBundle bundle))
            return;

        _sending = true;
        SentryEnvelopeTransport.SendAsync(payload, bundle, dsn,
                (ok, msg, eventId) => OnRemoteSendDone(ok, msg, eventId, bundle.ZipArchivePath ?? bundle.DirectoryPath))
            .Forget();
    }

    private void DoOpenMailClient()
    {
        if (_sending) return;
        if (!TryBuildPayloadAndBundle(requireDescription: false, out BugReportPayload payload, out BugReportBundle bundle))
            return;

        LocalDeliveryResult res = LocalReportDelivery.LaunchSystemMail(
            payload, bundle, EditorSettings.Instance.BugReportToAddress);
        HandleLocalDeliveryResult(res, Loc.Get("bugreport.local.mail_opened",
            new { file = Path.GetFileName(bundle.ZipArchivePath ?? bundle.ReportTextPath) }));
    }

    private void DoOpenEmlDraft()
    {
        if (_sending) return;
        if (!TryBuildPayloadAndBundle(requireDescription: false, out BugReportPayload payload, out BugReportBundle bundle))
            return;

        LocalDeliveryResult res = LocalReportDelivery.LaunchEmlDraft(
            payload, bundle, EditorSettings.Instance.BugReportToAddress);
        HandleLocalDeliveryResult(res, Loc.Get("bugreport.local.eml_opened",
            new { file = Path.GetFileName(res.ArtifactPath ?? "") }));
    }

    private void DoOpenGitHubIssue()
    {
        if (_sending) return;
        if (!TryBuildPayloadAndBundle(requireDescription: false, out BugReportPayload payload, out BugReportBundle bundle))
            return;

        LocalDeliveryResult res = LocalReportDelivery.LaunchGitHubIssue(
            payload, bundle, EditorSettings.Instance.BugReportGitHubRepo);
        HandleLocalDeliveryResult(res, Loc.Get("bugreport.local.github_opened",
            new { file = Path.GetFileName(bundle.ZipArchivePath ?? bundle.ReportTextPath) }));
    }

    private void DoExportZip()
    {
        if (_sending) return;
        if (!TryBuildPayloadAndBundle(requireDescription: false, out BugReportPayload payload, out BugReportBundle bundle))
            return;

        LocalDeliveryResult res = LocalReportDelivery.ExportZipAndReveal(payload, bundle);
        HandleLocalDeliveryResult(res, Loc.Get("bugreport.local.zip_exported",
            new { file = Path.GetFileName(bundle.ZipArchivePath ?? bundle.DirectoryPath) }), markCrashSent: false);
    }

    private void DoSendSmtp()
    {
        if (_sending) return;
        var settings = EditorSettings.Instance;
        if (!BugReportMailer.IsConfigured(settings))
        {
            _error = Loc.Get("bugreport.err_smtp");
            return;
        }
        if (!TryBuildPayloadAndBundle(requireDescription: true, out BugReportPayload payload, out BugReportBundle bundle))
            return;

        _sending = true;
        BugReportMailer.SendBundleAsync(payload, bundle,
                (ok, msg) => OnRemoteSendDone(ok, msg, null, bundle.ZipArchivePath ?? bundle.DirectoryPath))
            .Forget();
    }

    private void HandleLocalDeliveryResult(LocalDeliveryResult res, string successMessage, bool markCrashSent = true)
    {
        if (!res.Succeeded)
        {
            _error = Loc.Get("bugreport.send_failed", new { error = res.Message });
            return;
        }

        if (markCrashSent && _crashRecord != null && _crashRecord.Status == CrashReportStatus.Pending)
        {
            CrashHandler.UpdateCrashStatus(_crashRecord, CrashReportStatus.Sent);
            RefreshCrashHistory();
        }

        _statusNotice = successMessage;
        Toasts.Success(Loc.Get("bugreport.title"), successMessage);
    }

    private void OnRemoteSendDone(bool ok, string message, string? eventId, string localArtifactPath)
    {
        _sending = false;
        if (ok)
        {
            if (_crashRecord != null)
            {
                CrashHandler.UpdateCrashStatus(_crashRecord, CrashReportStatus.Sent, eventId);
                RefreshCrashHistory();
            }
            CloseSelf();
            Toasts.Success(Loc.Get("bugreport.sent"), Loc.Get("bugreport.sent_msg"));
            return;
        }

        _error = Loc.Get("bugreport.send_failed", new { error = message })
                 + "\n" + Loc.Get("bugreport.saved_local", new { path = localArtifactPath });
        Toasts.Error(Loc.Get("bugreport.send_failed_title"), message);
    }

    private void CloseSelf()
    {
        EditorApplication.Instance?.ClosePanel(this);
    }
}
