// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;

using XEngine.Async;
using XEngine.Editor.Packaging;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Packages;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Rosetta;
using XEngine.Runtime;

using Color = System.Drawing.Color;
using Texture2D = XEngine.Runtime.Resources.Texture2D;

namespace XEngine.Editor.GUI.Popups;

/// <summary>
/// Format v2 (and Legacy v1) modal dialog for inspecting and importing <c>.xenginepackage</c> archives.
/// Surfaces the 5-layer compatibility banner, missing UPM package installer, 7-state conflict filter
/// tabs, per-asset conflict resolution selector, custom import root / copy-remap mode, per-file
/// ProjectSettings merge controls, and transactional async execution via <see cref="PackageImportExecutor"/>.
/// </summary>
public static class PackageImportDialog
{
    private static readonly ModalHandle _handle = new();

    private static string _packagePath = "";
    private static IPackageArchiveReader? _archive;
    private static PackageCompatibilityReport? _compat;
    private static PackageImportPlan? _plan;

    private static string? _selectedEntryPath;
    private static int _filterTab; // 0=All, 1=New, 2=Updates, 3=Conflicts, 4=Identical
    private static string _searchQuery = "";
    private static string _importRootInput = "";
    private static PackageConflictPolicy _policy = PackageConflictPolicy.Safe;
    private static bool _remapAllGuids;
    private static bool _consentDowngrade;
    private static bool _consentForceIncompatible;
    private static bool _settingsExpanded;
    private static bool _isImporting;

    private static List<TreeNode> _cachedNodes = new();
    private static bool _treeDirty = true;
    private static readonly Dictionary<string, Texture2D?> _thumbCache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly PackageConflictPolicy[] s_allPolicies =
    [
        PackageConflictPolicy.Safe,
        PackageConflictPolicy.Overwrite,
        PackageConflictPolicy.SkipExisting,
        PackageConflictPolicy.ImportAllAsCopy
    ];

    private static readonly PackageSettingsMergeMode[] s_mergeModes =
    [
        PackageSettingsMergeMode.MergeAdditive,
        PackageSettingsMergeMode.Overwrite
    ];

    private const float DialogWidth = 860f;
    private const float DialogHeight = 620f;
    private const float TreeWidth = 420f;
    private const float RowHeight = 22f;

    public static bool IsOpen => _handle.IsOpen;

    public static void Open(string packagePath)
    {
        CloseArchive();
        try
        {
            _packagePath = packagePath;
            _archive = PackageArchive.OpenRead(packagePath);
            _selectedEntryPath = null;
            _filterTab = 0;
            _searchQuery = "";
            _importRootInput = "";
            _policy = PackageConflictPolicy.Safe;
            _remapAllGuids = false;
            _consentDowngrade = false;
            _consentForceIncompatible = false;
            _settingsExpanded = false;
            _isImporting = false;

            Reanalyze();
            _handle.Open(DrawInternal);
        }
        catch (PackageFormatTooNewException ex)
        {
            CloseArchive();
            Origami.Message(Loc.Get("package.compat_incompatible_title"), ex.Message);
        }
        catch (Exception ex)
        {
            CloseArchive();
            Origami.Message(Loc.Get("package.import_error"), Loc.Get("package.err_open", new { message = ex.Message }));
        }
    }

    public static void Close()
    {
        _handle.Close();
        CloseArchive();
        _compat = null;
        _plan = null;
        _selectedEntryPath = null;
        _cachedNodes.Clear();
        _treeDirty = true;
        _isImporting = false;
        foreach (var tex in _thumbCache.Values)
            tex?.Dispose();
        _thumbCache.Clear();
    }

    private static void CloseArchive()
    {
        _archive?.Dispose();
        _archive = null;
    }

    private static void Reanalyze()
    {
        if (_archive == null) return;
        var project = Project.Current;
        var db = EditorAssetBackend.Instance;

        _compat = PackageCompatibilityAnalyzer.Analyze(_archive.Manifest, project);

        if (project != null && db != null)
        {
            string safePrefix = PackagePathSafety.TryNormalizeOptionalRootPrefix(_importRootInput, out string norm, out _)
                ? norm
                : "";
            _plan = PackageConflictAnalyzer.Analyze(_archive, project, db, _compat, new PackageConflictAnalysisOptions
            {
                Policy = _policy,
                ImportRootPrefix = safePrefix,
                RemapAllGuids = _remapAllGuids
            });
        }
        else
        {
            _plan = null;
        }

        _treeDirty = true;
    }

    private static void EnsureTreeCache()
    {
        if (!_treeDirty) return;
        _treeDirty = false;
        _plan?.RecomputeCounts();
        _cachedNodes = BuildFlatNodes();
    }

    // ================================================================
    //  Draw
    // ================================================================

    private static void DrawInternal(Paper paper, int layer)
    {
        if (!_handle.IsOpen) return;
        var font = EditorTheme.DefaultFont;
        if (font == null) return;

        EnsureTreeCache();

        using (paper.Box("pkgimp_overlay")
            .PositionType(PositionType.SelfDirected)
            .Position(0, 0)
            .Size(UnitValue.Stretch(), UnitValue.Stretch())
            .Layer(layer)
            .Enter())
        using (paper.Column("pkgimp_window")
            .Size(DialogWidth, DialogHeight)
            .Margin(UnitValue.StretchOne)
            .BackgroundColor(EditorTheme.Neutral300)
            .BorderColor(EditorTheme.Ink200).BorderWidth(1).Rounded(8)
            .Layer(layer)
            .StopEventPropagation()
            .Enter())
        {
            DrawTitle(paper, font);
            float bannerHeight = DrawCompatibilityBanner(paper, font);
            DrawToolbarAndOptions(paper, font);
            DrawBody(paper, font, bannerHeight);
            DrawBottomBar(paper, font);
        }
    }

    private static void DrawTitle(Paper paper, XEngine.Scribe.FontFile font)
    {
        using (paper.Row("pkgimp_title")
            .Height(34)
            .BackgroundColor(EditorTheme.Neutral200)
            .Rounded(8)
            .ChildLeft(12)
            .Enter())
        {
            string fileName = Path.GetFileName(_packagePath);
            string formatLabel = _archive != null ? $"v{_archive.SourceFormatVersion}" : "";

            paper.Box("pkgimp_title_ico")
                .Size(20, 34)
                .Text(EditorIcons.BoxOpen, font).TextColor(EditorTheme.Purple400)
                .FontSize(EditorTheme.FontSize).Alignment(TextAlignment.MiddleCenter);

            paper.Box("pkgimp_title_text")
                .Height(34).ChildLeft(6)
                .Text($"{Loc.Get("package.import_title", new { file = fileName })}  [{formatLabel}]", font)
                .TextColor(EditorTheme.Ink500)
                .FontSize(EditorTheme.FontSizeLarge)
                .Alignment(TextAlignment.MiddleLeft);

            paper.Box("pkgimp_title_spacer").Width(UnitValue.Stretch());

            paper.Box("pkgimp_close")
                .Size(34)
                .Text(EditorIcons.Xmark, font).TextColor(EditorTheme.Ink400)
                .FontSize(EditorTheme.FontSize).Alignment(TextAlignment.MiddleCenter)
                .Hovered.BackgroundColor(EditorTheme.Ink200).End()
                .Rounded(4)
                .OnClick((_) => Close());
        }
    }

    private static float DrawCompatibilityBanner(Paper paper, XEngine.Scribe.FontFile font)
    {
        if (_compat == null) return 0f;

        bool hasMissingPkgs = _compat.MissingPackages.Count > 0;
        bool needsConsent = _compat.RequiresExplicitForce || _compat.RequiresDowngradeConsent;
        float height = (hasMissingPkgs || needsConsent) ? 40f : 30f;

        Color bgColor = _compat.Level switch
        {
            CompatibilityLevel.Incompatible => EditorTheme.Red200,
            CompatibilityLevel.Warning => EditorTheme.Amber200,
            _ => EditorTheme.Neutral200
        };
        Color fgColor = _compat.Level switch
        {
            CompatibilityLevel.Incompatible => EditorTheme.Red500,
            CompatibilityLevel.Warning => EditorTheme.Amber500,
            _ => EditorTheme.Green400
        };
        string icon = _compat.Level switch
        {
            CompatibilityLevel.Incompatible => EditorIcons.Ban,
            CompatibilityLevel.Warning => EditorIcons.TriangleExclamation,
            _ => EditorIcons.CircleCheck
        };

        string headline = BuildCompatibilityHeadline(_compat);

        using (paper.Row("pkgimp_compat_banner")
            .Height(height)
            .BackgroundColor(bgColor)
            .Padding(12, 12, 4, 4)
            .RowBetween(8)
            .Enter())
        {
            paper.Box("pkgimp_compat_ico")
                .Size(18, height - 8)
                .Text(icon, font).TextColor(fgColor)
                .FontSize(EditorTheme.FontSize).Alignment(TextAlignment.MiddleCenter);

            paper.Box("pkgimp_compat_txt")
                .Width(UnitValue.Stretch()).Height(height - 8)
                .Text(headline, font).TextColor(fgColor)
                .FontSize(EditorTheme.FontSizeSmall)
                .Alignment(TextAlignment.MiddleLeft)
                .Clip();

            if (hasMissingPkgs)
            {
                Origami.Button(paper, "pkgimp_install_pkgs", Loc.Get("package.install_missing_pkgs"), InstallMissingPackages)
                    .Width(136).Show();
            }

            if (_compat.RequiresExplicitForce)
            {
                Origami.Checkbox(paper, "pkgimp_force_chk", _consentForceIncompatible, v => _consentForceIncompatible = v)
                    .LabelRight(Loc.Get("package.force_import")).Show();
            }
            else if (_compat.RequiresDowngradeConsent)
            {
                Origami.Checkbox(paper, "pkgimp_downgrade_chk", _consentDowngrade, v => _consentDowngrade = v)
                    .LabelRight(Loc.Get("package.accept_risk")).Show();
            }
        }

        return height;
    }

    private static string BuildCompatibilityHeadline(PackageCompatibilityReport c)
    {
        string engPart = string.IsNullOrEmpty(c.ExportedEngineVersion)
            ? ""
            : $"Engine {c.ExportedEngineVersion} -> {c.CurrentEngineVersion}";

        if (c.Level == CompatibilityLevel.Incompatible)
            return $"{Loc.Get("package.compat_incompatible")}: {engPart} ({c.Diagnostics.Count} issues)";

        if (c.Level == CompatibilityLevel.Warning)
        {
            string extra = c.MissingPackages.Count > 0
                ? $" · Missing {c.MissingPackages.Count} UPM package(s)"
                : "";
            return $"{Loc.Get("package.compat_warning")}: {engPart}{extra}";
        }

        return c.IsLegacyV1
            ? $"{Loc.Get("package.compat_ok")} · Legacy v1 package (backward-compatible adapter)"
            : $"{Loc.Get("package.compat_ok")} · {engPart}";
    }

    private static void DrawToolbarAndOptions(Paper paper, XEngine.Scribe.FontFile font)
    {
        using (paper.Column("pkgimp_controls")
            .Height(64)
            .Padding(12, 12, 4, 4)
            .ColBetween(4)
            .Enter())
        {
            // Row 1: Filter Tabs + Search
            using (paper.Row("pkgimp_ctrl_r1").Height(26).RowBetween(8).Enter())
            {
                int newCnt = _plan?.NewCount ?? 0;
                int updCnt = _plan?.UpdateCount ?? 0;
                int confCnt = (_plan?.MovedCount ?? 0) + (_plan?.CollisionCount ?? 0) + (_plan?.BlockedCount ?? 0);
                int idCnt = _plan?.IdenticalCount ?? 0;

                Origami.Tabs(paper, "pkgimp_tabs", _filterTab, idx =>
                {
                    if (_filterTab != idx)
                    {
                        _filterTab = idx;
                        _treeDirty = true;
                    }
                })
                .Segmented()
                .Height(24)
                .Tab($"{Loc.Get("package.tab_all")}")
                .Tab($"{Loc.Get("package.tab_new")} ({newCnt})")
                .Tab($"{Loc.Get("package.tab_updates")} ({updCnt})")
                .Tab($"{Loc.Get("package.tab_conflicts")} ({confCnt})")
                .Tab($"{Loc.Get("package.tab_identical")} ({idCnt})")
                .Show();

                paper.Box("pkgimp_ctrl_sp").Width(UnitValue.Stretch());

                Origami.TextField(paper, "pkgimp_search", _searchQuery, v =>
                {
                    if (!string.Equals(_searchQuery, v, StringComparison.Ordinal))
                    {
                        _searchQuery = v;
                        _treeDirty = true;
                    }
                }).Placeholder(Loc.Get("package.search_placeholder")).Width(180).Show();
            }

            // Row 2: Conflict Policy + Import Root + Copy/Remap GUIDs toggle
            using (paper.Row("pkgimp_ctrl_r2").Height(26).RowBetween(8).Enter())
            {
                paper.Box("pkgimp_pol_lbl").Width(44).Height(24)
                    .Text(Loc.Get("package.policy_label"), font).TextColor(EditorTheme.Ink400)
                    .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleRight);

                Origami.Dropdown(paper, "pkgimp_policy", _policy, v =>
                {
                    if (_policy != v)
                    {
                        _policy = v;
                        _remapAllGuids = v == PackageConflictPolicy.ImportAllAsCopy;
                        Reanalyze();
                    }
                }, s_allPolicies)
                .Display(FormatPolicyName)
                .Width(145).Height(24).Show();

                paper.Box("pkgimp_root_lbl").Width(74).Height(24)
                    .Text(Loc.Get("package.import_root_label"), font).TextColor(EditorTheme.Ink400)
                    .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleRight);

                Origami.TextField(paper, "pkgimp_root", _importRootInput, v => _importRootInput = v)
                    .Placeholder("Assets/ (root)").Width(165).Show();

                Origami.Button(paper, "pkgimp_apply_root", Loc.Get("package.apply"), Reanalyze)
                    .Width(62).Show();

                paper.Box("pkgimp_ctrl_sp2").Width(UnitValue.Stretch());

                Origami.Checkbox(paper, "pkgimp_remap", _remapAllGuids, v =>
                {
                    _remapAllGuids = v;
                    if (v) _policy = PackageConflictPolicy.ImportAllAsCopy;
                    else if (_policy == PackageConflictPolicy.ImportAllAsCopy) _policy = PackageConflictPolicy.Safe;
                    Reanalyze();
                }).LabelRight(Loc.Get("package.remap_guids_copy")).Show();
            }
        }
    }

    private static void DrawBody(Paper paper, XEngine.Scribe.FontFile font, float bannerHeight)
    {
        float bodyHeight = DialogHeight - 34f - bannerHeight - 64f - 44f;
        bool hasSettings = _plan != null && _plan.Settings.Count > 0;
        float settingsPanelH = hasSettings ? (_settingsExpanded ? Math.Min(120f, 30f + _plan!.Settings.Count * 26f) : 28f) : 0f;

        using (paper.Row("pkgimp_body")
            .Height(bodyHeight)
            .Enter())
        {
            // Left pane: asset tree + optional ProjectSettings foldout
            using (paper.Column("pkgimp_left").Width(TreeWidth).Height(bodyHeight).Enter())
            {
                float treeH = Math.Max(120f, bodyHeight - settingsPanelH);
                Origami.Tree(paper, "pkgimp_tree", TreeWidth, treeH)
                    .Nodes(_cachedNodes)
                    .Checkboxes()
                    .IsSelected(n => (string?)n.UserData == _selectedEntryPath)
                    .OnSelect(e => _selectedEntryPath = (string?)e.Node.UserData)
                    .OnCheckedChanged((n, v) =>
                    {
                        if (n.Disabled) return;
                        if (n.HasChildren)
                        {
                            ToggleFolderChildren(n, v);
                        }
                        else
                        {
                            string path = (string)n.UserData!;
                            SetItemEnabled(path, v);
                        }
                        _treeDirty = true;
                    })
                    .EmptyMessage(Loc.Get("package.no_assets"))
                    .Show();

                if (hasSettings)
                    DrawSettingsSection(paper, font, settingsPanelH);
            }

            paper.Box("pkgimp_sep").Width(1).BackgroundColor(EditorTheme.Ink200);

            DrawDetailPanel(paper, font, bodyHeight);
        }
    }

    private static void DrawSettingsSection(Paper paper, XEngine.Scribe.FontFile font, float height)
    {
        if (_plan == null) return;
        int enabledCount = 0;
        for (int i = 0; i < _plan.Settings.Count; i++)
            if (_plan.Settings[i].Enabled) enabledCount++;

        using (paper.Column("pkgimp_settings_box")
            .Width(TreeWidth).Height(height)
            .BackgroundColor(EditorTheme.Neutral200)
            .Padding(8, 8, 2, 2)
            .Enter())
        {
            string title = $"{Loc.Get("package.import_settings")} ({enabledCount}/{_plan.Settings.Count})";
            Origami.Foldout(paper, "pkgimp_set_fold", title)
                .AnimateExpansion(false)
                .Expanded(_settingsExpanded, v => _settingsExpanded = v)
                .Body(() =>
                {
                    for (int i = 0; i < _plan.Settings.Count; i++)
                    {
                        var choice = _plan.Settings[i];
                        using (paper.Row($"pkgimp_srow_{i}").Height(24).RowBetween(6).Enter())
                        {
                            Origami.Checkbox(paper, $"pkgimp_schk_{i}", choice.Enabled, v => choice.Enabled = v)
                                .LabelRight(choice.Settings.Name).Show();

                            paper.Box($"pkgimp_ssp_{i}").Width(UnitValue.Stretch());

                            if (string.Equals(choice.Settings.FileName, "Tags & Layers.yaml", StringComparison.OrdinalIgnoreCase))
                            {
                                Origami.Dropdown(paper, $"pkgimp_smode_{i}", choice.MergeMode, m => choice.MergeMode = m, s_mergeModes)
                                    .Display(m => m == PackageSettingsMergeMode.MergeAdditive ? "Merge" : "Overwrite")
                                    .Width(96).Height(22).Show();
                            }
                        }
                    }
                });
        }
    }

    private static void DrawDetailPanel(Paper paper, XEngine.Scribe.FontFile font, float height)
    {
        float detailWidth = DialogWidth - TreeWidth - 1f;

        Origami.ScrollView(paper, "pkgimp_detail_sv", detailWidth, height)
            .Body(_ =>
            {
                using (paper.Column("pkgimp_detail")
                    .Width(detailWidth - 16)
                    .Padding(14, 14, 12, 12)
                    .ColBetween(6)
                    .Enter())
                {
                    if (_plan == null || _archive == null) return;

                    PackageImportPlanItem? selectedItem = FindPlanItem(_selectedEntryPath);
                    if (selectedItem == null)
                    {
                        DrawPackageOverview(paper, font);
                        return;
                    }

                    var entry = selectedItem.Entry;

                    // Thumbnail
                    var thumbTex = GetPackageThumbnail(entry);
                    if (thumbTex != null)
                    {
                        float thumbSize = Math.Min(detailWidth - 48, 120);
                        paper.Box("pkgimp_thumb")
                            .Size(thumbSize, thumbSize)
                            .Rounded(4)
                            .BackgroundColor(EditorTheme.Neutral200)
                            .OnPostLayout((handle, rect) => paper.Draw(ref handle, (canvas, r) =>
                            {
                                canvas.DrawImage(thumbTex,
                                    (float)r.Min.X, (float)r.Min.Y,
                                    (float)r.Size.X, (float)r.Size.Y);
                            }));
                    }

                    DetailRow(paper, font, "pkgimp_d_name", Loc.Get("inspector.name"), Path.GetFileName(entry.Path));
                    DetailRow(paper, font, "pkgimp_d_pkgpath", Loc.Get("package.pkg_path"), entry.Path);
                    DetailRow(paper, font, "pkgimp_d_dstpath", Loc.Get("package.target_path"), selectedItem.TargetPath,
                        selectedItem.TargetPath != entry.Path ? EditorTheme.Blue400 : null);

                    if (!string.IsNullOrEmpty(selectedItem.ExistingPath))
                        DetailRow(paper, font, "pkgimp_d_expath", Loc.Get("package.existing_path"), selectedItem.ExistingPath, EditorTheme.Amber400);

                    DetailRow(paper, font, "pkgimp_d_type", Loc.Get("inspector.type"), ShortTypeName(entry.MainAssetType));
                    DetailRow(paper, font, "pkgimp_d_imp", Loc.Get("package.importer_label"), $"{entry.ImporterType} (v{entry.ImporterVersion})");
                    DetailRow(paper, font, "pkgimp_d_guid", Loc.Get("inspector.guid"), entry.Guid);
                    DetailRow(paper, font, "pkgimp_d_size", Loc.Get("inspector.size"), FormatSize(entry.FileSize));

                    if (entry.Companions.Count > 0)
                        DetailRow(paper, font, "pkgimp_d_comp", Loc.Get("package.companions_label"), $"{entry.Companions.Count} file(s)");

                    DetailRow(paper, font, "pkgimp_d_status", Loc.Get("package.status"),
                        FormatStatusDescription(selectedItem), GetStatusColor(selectedItem.Status));

                    if (!string.IsNullOrEmpty(selectedItem.BlockReason))
                    {
                        paper.Box("pkgimp_d_block")
                            .Width(UnitValue.Stretch()).Height(36)
                            .BackgroundColor(EditorTheme.Red200).Rounded(4).Padding(8, 8, 4, 4)
                            .Text(selectedItem.BlockReason, font).TextColor(EditorTheme.Red500)
                            .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft);
                    }
                    else if (selectedItem.AvailableResolutions.Count > 1)
                    {
                        using (paper.Row("pkgimp_d_res_row").Height(26).RowBetween(8).Enter())
                        {
                            paper.Box("pkgimp_d_res_lbl").Width(82).Height(24)
                                .Text(Loc.Get("package.resolution_label"), font).TextColor(EditorTheme.Ink400)
                                .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft);

                            Origami.Dropdown(paper, "pkgimp_d_res", selectedItem.Resolution, newRes =>
                            {
                                string prefix = _plan.ImportRootPrefix;
                                string pkgPrefixed = string.IsNullOrEmpty(prefix) ? entry.Path : prefix + "/" + entry.Path;
                                selectedItem.ApplyResolution(newRes, pkgPrefixed, MakeUniqueCopyPath);
                                _treeDirty = true;
                            }, selectedItem.AvailableResolutions)
                            .Display(FormatResolutionName)
                            .Width(UnitValue.Stretch()).Height(24).Show();
                        }
                    }
                }
            });
    }

    private static void DrawPackageOverview(Paper paper, XEngine.Scribe.FontFile font)
    {
        if (_archive == null || _compat == null) return;
        var m = _archive.Manifest;

        paper.Box("pkgimp_ov_title").Height(24)
            .Text(m.DisplayName ?? Path.GetFileNameWithoutExtension(_packagePath), font)
            .TextColor(EditorTheme.Ink500).FontSize(EditorTheme.FontSizeLarge).Alignment(TextAlignment.MiddleLeft);

        if (!string.IsNullOrEmpty(m.Description))
        {
            paper.Box("pkgimp_ov_desc")
                .Width(UnitValue.Stretch()).Height(24)
                .Text(m.Description, font).TextColor(EditorTheme.Ink400)
                .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft)
                .Clip();
        }

        DetailRow(paper, font, "pkgimp_ov_fmt", Loc.Get("package.format_label"), $"v{m.FormatVersion} (min reader v{m.MinReaderFormatVersion})");
        DetailRow(paper, font, "pkgimp_ov_ver", Loc.Get("package.meta_version"), m.PackageVersion ?? "-");
        DetailRow(paper, font, "pkgimp_ov_eng", Loc.Get("package.exported_engine"), m.Engine?.ExportedVersion ?? "-");
        DetailRow(paper, font, "pkgimp_ov_min", Loc.Get("package.meta_min_engine"), m.Engine?.MinEngineVersion ?? "-");
        if (!string.IsNullOrEmpty(m.Author))
            DetailRow(paper, font, "pkgimp_ov_auth", Loc.Get("package.meta_author"), m.Author);

        // Compatibility diagnostics list
        if (_compat.Diagnostics.Count > 0)
        {
            paper.Box("pkgimp_ov_diag_hdr").Height(24)
                .Text($"{Loc.Get("package.compat_diagnostics")} ({_compat.Diagnostics.Count})", font)
                .TextColor(EditorTheme.Ink500).FontSize(EditorTheme.FontSize).Alignment(TextAlignment.MiddleLeft);

            for (int i = 0; i < _compat.Diagnostics.Count; i++)
            {
                var d = _compat.Diagnostics[i];
                Color col = d.Severity switch
                {
                    CompatibilityDiagnosticSeverity.Error => EditorTheme.Red400,
                    CompatibilityDiagnosticSeverity.Warning => EditorTheme.Amber400,
                    _ => EditorTheme.Blue400
                };
                paper.Box($"pkgimp_ov_diag_{i}")
                    .Width(UnitValue.Stretch()).Height(22)
                    .Text($"[{d.Code}] {d.Message}", font).TextColor(col)
                    .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft)
                    .Clip();
            }
        }
    }

    private static void DetailRow(Paper paper, XEngine.Scribe.FontFile font, string id, string label, string value, Color? valueColor = null)
    {
        using (paper.Row(id).Height(RowHeight).RowBetween(8).Enter())
        {
            paper.Box($"{id}_lbl")
                .Width(104).Height(RowHeight)
                .Text(label, font).TextColor(EditorTheme.Ink400)
                .FontSize(EditorTheme.FontSizeSmall)
                .Alignment(TextAlignment.MiddleLeft);

            paper.Box($"{id}_val")
                .Width(UnitValue.Stretch()).Height(RowHeight)
                .Text(value, font).TextColor(valueColor ?? EditorTheme.Ink500)
                .FontSize(EditorTheme.FontSizeSmall)
                .Alignment(TextAlignment.MiddleLeft)
                .Clip();
        }
    }

    private static void DrawBottomBar(Paper paper, XEngine.Scribe.FontFile font)
    {
        using (paper.Row("pkgimp_bottom")
            .Height(44)
            .ChildLeft(12).ChildRight(12).ChildBottom(10).ChildTop(10)
            .RowBetween(8)
            .Enter())
        {
            int enabledAssets = _plan?.EnabledCount ?? 0;
            int totalAssets = _plan?.Items.Count ?? 0;
            int enabledSettings = 0;
            if (_plan != null)
            {
                for (int i = 0; i < _plan.Settings.Count; i++)
                    if (_plan.Settings[i].Enabled) enabledSettings++;
            }

            string summary = _plan != null
                ? $"{enabledAssets}/{totalAssets} assets · +{_plan.NewCount} new · {_plan.UpdateCount} upd · {_plan.MovedCount} moved · {_plan.CollisionCount} col · {_plan.BlockedCount} blocked"
                : "";

            paper.Box("pkgimp_count")
                .Height(24)
                .Text(summary, font)
                .TextColor(EditorTheme.Ink400)
                .FontSize(EditorTheme.FontSizeSmall)
                .Alignment(TextAlignment.MiddleLeft);

            paper.Box("pkgimp_spacer").Width(UnitValue.Stretch());

            Origami.Button(paper, "pkgimp_cancel", Loc.Get("common.cancel"), Close).Width(84).Show();

            bool blockedByCompat = _compat != null && (
                (_compat.RequiresExplicitForce && !_consentForceIncompatible)
                || (!_compat.RequiresExplicitForce && _compat.RequiresDowngradeConsent && !_consentDowngrade));

            Origami.Button(paper, "pkgimp_import", Loc.Get("pref.import"), DoImport)
                .Primary()
                .Disabled(_isImporting || blockedByCompat || (enabledAssets == 0 && enabledSettings == 0))
                .Width(96).Show();
        }
    }

    // ================================================================
    //  Actions
    // ================================================================

    private static void InstallMissingPackages()
    {
        var project = Project.Current;
        if (project == null || _compat == null) return;

        int installed = 0;
        var failures = new List<string>();
        for (int i = 0; i < _compat.PackageDependencyChecks.Count; i++)
        {
            var dep = _compat.PackageDependencyChecks[i];
            if (dep.Status == PackageDepStatus.Satisfied) continue;
            string spec = !string.IsNullOrWhiteSpace(dep.ExportedVersion) ? dep.ExportedVersion : (dep.RequiredRange ?? "*");
            var res = PackageOperations.Install(project, dep.PackageName, spec);
            if (res.Success) installed++;
            else failures.Add($"{dep.PackageName}: {res.Message}");
        }

        if (installed > 0)
            Toasts.Success("Packages Installed", $"Installed/updated {installed} required package(s).");
        if (failures.Count > 0)
            Origami.Message("Package Installation Issues", string.Join("\n", failures));

        Reanalyze();
    }

    private static void DoImport()
    {
        if (_archive == null || _plan == null) return;
        var project = Project.Current;
        var db = EditorAssetBackend.Instance;
        if (project == null || db == null) return;

        // Transfer archive ownership to the async import task so Close() doesn't dispose it mid-import.
        IPackageArchiveReader ownedArchive = _archive;
        PackageImportPlan plan = _plan;
        _archive = null;

        var execOptions = new PackageImportExecutionOptions
        {
            AllowNewerEngine = _consentDowngrade || _consentForceIncompatible,
            ForceIncompatible = _consentForceIncompatible,
            VerifyChecksums = true,
            RecompileScriptsBeforeDependentImport = true
        };

        _isImporting = true;
        Close();
        RunImportAsync(ownedArchive, plan, project, db, execOptions).Forget();
    }

    private static async XTaskVoid RunImportAsync(
        IPackageArchiveReader archive,
        PackageImportPlan plan,
        Project project,
        EditorAssetBackend db,
        PackageImportExecutionOptions options)
    {
        try
        {
            using (archive)
            {
                PackageImportReport report = await PackageImportExecutor.ExecuteAsync(archive, plan, project, db, options);
                int totalApplied = report.ImportedCount + report.UpdatedCount + report.MovedCount + report.CopiedCount;
                if (report.Success)
                {
                    string msg = Loc.Get("package.imported_msg", new { count = totalApplied });
                    if (report.SettingsAppliedCount > 0)
                        msg += $" (+{report.SettingsAppliedCount} settings)";
                    Toasts.Success(Loc.Get("package.imported_title"), msg);
                }
                else if (report.RolledBack)
                {
                    Origami.Message(Loc.Get("package.import_error"),
                        "Import failed and was rolled back:\n" + string.Join("\n", report.Errors));
                }
                else if (!report.Cancelled)
                {
                    string msg = Loc.Get("package.imported_msg_failed", new { count = totalApplied, failed = report.FailedCount });
                    Toasts.Warning(Loc.Get("package.imported_title"), msg);
                }
            }
        }
        catch (Exception ex)
        {
            Origami.Message(Loc.Get("package.import_error"), ex.Message);
        }
    }

    // ================================================================
    //  Tree building & helpers (zero LINQ)
    // ================================================================

    private static List<TreeNode> BuildFlatNodes()
    {
        var result = new List<TreeNode>();
        if (_plan == null) return result;

        string query = _searchQuery.Trim();
        bool hasQuery = query.Length > 0;

        var visibleItems = new List<PackageImportPlanItem>();
        for (int i = 0; i < _plan.Items.Count; i++)
        {
            var item = _plan.Items[i];
            if (item.Entry.IsFolder) continue;
            if (!MatchesFilterTab(item.Status, _filterTab)) continue;
            if (hasQuery && !item.Entry.Path.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !item.TargetPath.Contains(query, StringComparison.OrdinalIgnoreCase))
                continue;
            visibleItems.Add(item);
        }

        var folderChildren = new Dictionary<string, List<(string Name, string FullPath, bool IsFolder, PackageImportPlanItem? Item)>>(StringComparer.OrdinalIgnoreCase);
        var allFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void EnsureFolder(string folderPath)
        {
            if (string.IsNullOrEmpty(folderPath) || !allFolders.Add(folderPath)) return;
            string parent = Path.GetDirectoryName(folderPath)?.Replace('\\', '/') ?? "";
            EnsureFolder(parent);
            if (!folderChildren.TryGetValue(parent, out var pList))
            {
                pList = new();
                folderChildren[parent] = pList;
            }
            pList.Add((Path.GetFileName(folderPath), folderPath, true, null));
            if (!folderChildren.ContainsKey(folderPath))
                folderChildren[folderPath] = new();
        }

        for (int i = 0; i < visibleItems.Count; i++)
        {
            var item = visibleItems[i];
            string dir = Path.GetDirectoryName(item.Entry.Path)?.Replace('\\', '/') ?? "";
            EnsureFolder(dir);
            if (!folderChildren.TryGetValue(dir, out var list))
            {
                list = new();
                folderChildren[dir] = list;
            }
            list.Add((Path.GetFileName(item.Entry.Path), item.Entry.Path, false, item));
        }

        foreach (var list in folderChildren.Values)
        {
            list.Sort((a, b) =>
            {
                if (a.IsFolder != b.IsFolder) return a.IsFolder ? -1 : 1;
                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });
        }

        void CountDescendants(string folderPath, ref int total, ref int enabled)
        {
            if (!folderChildren.TryGetValue(folderPath, out var children)) return;
            for (int i = 0; i < children.Count; i++)
            {
                var c = children[i];
                if (c.IsFolder) CountDescendants(c.FullPath, ref total, ref enabled);
                else if (c.Item != null && c.Item.Status != PackageImportStatus.Blocked)
                {
                    total++;
                    if (c.Item.Enabled) enabled++;
                }
            }
        }

        void Flatten(string parentPath, int depth)
        {
            if (!folderChildren.TryGetValue(parentPath, out var children)) return;
            for (int i = 0; i < children.Count; i++)
            {
                var (name, fullPath, isFolder, item) = children[i];
                if (isFolder)
                {
                    int total = 0, enabled = 0;
                    CountDescendants(fullPath, ref total, ref enabled);
                    result.Add(new TreeNode
                    {
                        Id = "f_" + fullPath,
                        Label = name,
                        Icon = EditorIcons.Folder,
                        IconColor = EditorTheme.Amber400,
                        HasChildren = true,
                        DefaultExpanded = true,
                        Depth = depth,
                        Checked = total > 0 && enabled == total,
                        Indeterminate = enabled > 0 && enabled < total,
                        UserData = fullPath
                    });
                    Flatten(fullPath, depth + 1);
                }
                else if (item != null)
                {
                    Color col = GetStatusColor(item.Status);
                    result.Add(new TreeNode
                    {
                        Id = "a_" + fullPath,
                        Label = name,
                        Icon = EditorRegistries.GetFileIcon(name),
                        IconColor = col,
                        LabelColor = item.Enabled ? col : EditorTheme.Ink300,
                        IsLeaf = true,
                        Depth = depth,
                        Checked = item.Enabled,
                        Disabled = item.Status == PackageImportStatus.Blocked,
                        Badge = GetStatusBadge(item.Status),
                        BadgeColor = col,
                        UserData = fullPath
                    });
                }
            }
        }

        Flatten("", 0);
        return result;
    }

    private static bool MatchesFilterTab(PackageImportStatus status, int tab) => tab switch
    {
        1 => status == PackageImportStatus.New,
        2 => status is PackageImportStatus.UpdateAsset or PackageImportStatus.UpdateMetaOnly,
        3 => status is PackageImportStatus.Moved or PackageImportStatus.PathCollision or PackageImportStatus.Blocked,
        4 => status == PackageImportStatus.Identical,
        _ => true
    };

    private static void ToggleFolderChildren(TreeNode folder, bool enabled)
    {
        int idx = _cachedNodes.IndexOf(folder);
        if (idx < 0) return;
        for (int i = idx + 1; i < _cachedNodes.Count; i++)
        {
            if (_cachedNodes[i].Depth <= folder.Depth) break;
            if (_cachedNodes[i].IsLeaf && !_cachedNodes[i].Disabled)
                SetItemEnabled((string)_cachedNodes[i].UserData!, enabled);
        }
    }

    private static void SetItemEnabled(string entryPath, bool enabled)
    {
        var item = FindPlanItem(entryPath);
        if (item == null || item.Status == PackageImportStatus.Blocked) return;
        item.Enabled = enabled;
        if (!enabled)
            item.Resolution = PackageConflictResolution.Skip;
        else if (item.Resolution == PackageConflictResolution.Skip && item.AvailableResolutions.Count > 0)
        {
            for (int i = 0; i < item.AvailableResolutions.Count; i++)
            {
                if (item.AvailableResolutions[i] != PackageConflictResolution.Skip)
                {
                    item.Resolution = item.AvailableResolutions[i];
                    break;
                }
            }
        }
    }

    private static PackageImportPlanItem? FindPlanItem(string? entryPath)
    {
        if (string.IsNullOrEmpty(entryPath) || _plan == null) return null;
        for (int i = 0; i < _plan.Items.Count; i++)
            if (_plan.Items[i].Entry.Path.Equals(entryPath, StringComparison.OrdinalIgnoreCase))
                return _plan.Items[i];
        return null;
    }

    private static string MakeUniqueCopyPath(string relPath)
    {
        var project = Project.Current;
        if (project == null) return relPath;
        string assetsRoot = project.AssetsPath;
        string dir = Path.GetDirectoryName(relPath)?.Replace('\\', '/') ?? "";
        string name = Path.GetFileName(relPath);
        string ext = Path.GetExtension(name);
        string stem = name[..(name.Length - ext.Length)];
        string uniqueStem = Utils.UniqueNames.MakeUnique(stem, cand =>
        {
            string test = dir.Length == 0 ? cand + ext : dir + "/" + cand + ext;
            string abs = Path.Combine(assetsRoot, test.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(abs) || File.Exists(abs + ".meta");
        }, openSeparator: " ", closeSeparator: "", stripExistingSuffix: false);
        return dir.Length == 0 ? uniqueStem + ext : dir + "/" + uniqueStem + ext;
    }

    private static Color GetStatusColor(PackageImportStatus status) => status switch
    {
        PackageImportStatus.New => EditorTheme.Green400,
        PackageImportStatus.UpdateAsset => EditorTheme.Amber400,
        PackageImportStatus.UpdateMetaOnly => EditorTheme.Amber500,
        PackageImportStatus.Moved => EditorTheme.Blue400,
        PackageImportStatus.PathCollision => EditorTheme.Red400,
        PackageImportStatus.Blocked => EditorTheme.Red500,
        PackageImportStatus.Identical => EditorTheme.Ink300,
        _ => EditorTheme.Ink400
    };

    private static string GetStatusBadge(PackageImportStatus status) => status switch
    {
        PackageImportStatus.New => Loc.Get("package.badge_add"),
        PackageImportStatus.UpdateAsset => Loc.Get("package.badge_replace"),
        PackageImportStatus.UpdateMetaOnly => Loc.Get("package.badge_meta"),
        PackageImportStatus.Moved => Loc.Get("package.badge_moved"),
        PackageImportStatus.PathCollision => Loc.Get("package.badge_collision"),
        PackageImportStatus.Blocked => Loc.Get("package.badge_blocked"),
        PackageImportStatus.Identical => Loc.Get("package.badge_identical"),
        _ => ""
    };

    private static string FormatStatusDescription(PackageImportPlanItem item) => item.Status switch
    {
        PackageImportStatus.New => Loc.Get("package.status_add"),
        PackageImportStatus.UpdateAsset => Loc.Get("package.status_replace"),
        PackageImportStatus.UpdateMetaOnly => Loc.Get("package.status_meta_only"),
        PackageImportStatus.Moved => Loc.Get("package.status_moved"),
        PackageImportStatus.PathCollision => Loc.Get("package.status_collision"),
        PackageImportStatus.Blocked => Loc.Get("package.status_blocked"),
        PackageImportStatus.Identical => Loc.Get("package.status_skip"),
        _ => "-"
    };

    private static string FormatPolicyName(PackageConflictPolicy p) => p switch
    {
        PackageConflictPolicy.Safe => "Safe (Default)",
        PackageConflictPolicy.Overwrite => "Overwrite",
        PackageConflictPolicy.SkipExisting => "Skip Existing",
        PackageConflictPolicy.ImportAllAsCopy => "Import All As Copy",
        _ => p.ToString()
    };

    private static string FormatResolutionName(PackageConflictResolution r) => r switch
    {
        PackageConflictResolution.Import => "Import / Overwrite",
        PackageConflictResolution.Skip => "Skip",
        PackageConflictResolution.OverwriteAssetKeepLocalMeta => "Update Asset (Keep Local .meta)",
        PackageConflictResolution.UpdateInPlace => "Update In Place (Keep Path)",
        PackageConflictResolution.UpdateInPlaceKeepLocalMeta => "Update In Place (Keep .meta)",
        PackageConflictResolution.MoveToPackagePath => "Move to Package Path",
        PackageConflictResolution.ImportAsCopy => "Import as Copy (New GUID)",
        PackageConflictResolution.OverwriteReplaceGuid => "Overwrite (Use Package GUID)",
        PackageConflictResolution.OverwriteKeepTargetGuid => "Overwrite (Keep Target GUID)",
        _ => r.ToString()
    };

    private static string ShortTypeName(string fullName)
    {
        if (string.IsNullOrEmpty(fullName)) return Loc.Get("inspector.unknown");
        int comma = fullName.IndexOf(',');
        if (comma > 0) fullName = fullName[..comma];
        int dot = fullName.LastIndexOf('.');
        if (dot >= 0) fullName = fullName[(dot + 1)..];
        return fullName.Length > 0 ? fullName : Loc.Get("inspector.unknown");
    }

    private static Texture2D? GetPackageThumbnail(PackageEntryV2 entry)
    {
        if (_archive == null) return null;
        if (_thumbCache.TryGetValue(entry.Path, out var cached))
            return cached;

        try
        {
            byte[]? data = _archive.ReadThumbnailBytes(entry);
            if (data == null || data.Length <= 8)
            {
                _thumbCache[entry.Path] = null;
                return null;
            }

            int w = BitConverter.ToInt32(data, 0);
            int h = BitConverter.ToInt32(data, 4);
            if (w <= 0 || h <= 0 || data.Length != 8 + w * h * 4)
            {
                _thumbCache[entry.Path] = null;
                return null;
            }

            byte[] pixels = new byte[data.Length - 8];
            Buffer.BlockCopy(data, 8, pixels, 0, pixels.Length);
            var tex = new Texture2D((uint)w, (uint)h, false, TextureImageFormat.Color4b);
            tex.SetData<byte>(pixels);
            tex.SetTextureFilters(TextureMin.Linear, TextureMag.Linear);
            _thumbCache[entry.Path] = tex;
            return tex;
        }
        catch
        {
            _thumbCache[entry.Path] = null;
            return null;
        }
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024 * 1024 * 1024) return $"{bytes / (1024.0 * 1024):F1} MB";
        return $"{bytes / (1024.0 * 1024 * 1024):F2} GB";
    }
}
