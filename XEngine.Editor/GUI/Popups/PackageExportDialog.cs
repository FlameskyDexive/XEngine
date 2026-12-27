// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;

using XEngine.Async;
using XEngine.Editor.Core;
using XEngine.Editor.Packaging;
using XEngine.Editor.Projects;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Rosetta;

using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.Popups;

/// <summary>
/// Format v2 modal dialog for exporting project assets (plus dependencies, scripts, metadata,
/// UPM dependency declarations, and whitelisted ProjectSettings) into a <c>.xenginepackage</c>.
/// Caches its flattened tree nodes so per-frame painting allocates nothing.
/// </summary>
public static class PackageExportDialog
{
    private static readonly ModalHandle _handle = new();

    private static List<string> _explicitInputs = new();
    private static PackageDependencyCollection? _collection;
    private static readonly HashSet<string> _enabledPaths = new(StringComparer.OrdinalIgnoreCase);

    private static bool _includeDependencies = true;
    private static bool _includeScripts = true;
    private static bool _includeThumbnails = true;
    private static string _searchQuery = "";
    private static string _outputPath = "";

    // Package metadata fields
    private static bool _metadataExpanded;
    private static string _displayName = "";
    private static string _packageVersion = "1.0.0";
    private static string _author = "";
    private static string _minEngineVersion = "";
    private static string _description = "";

    // Shareable ProjectSettings checklist
    private static bool _settingsExpanded;
    private static List<ExportableSettingsFile> _availableSettings = new();
    private static readonly HashSet<string> _enabledSettings = new(StringComparer.OrdinalIgnoreCase);

    // Cached Origami Tree nodes (rebuilt only when _treeDirty is true)
    private static List<TreeNode> _cachedNodes = new();
    private static bool _treeDirty = true;
    private static int _cachedEnabledFileCount;
    private static int _cachedTotalFileCount;
    private static long _cachedEnabledBytes;
    private static bool _isExporting;

    private const float DialogWidth = 680f;
    private const float DialogHeight = 590f;

    public static bool IsOpen => _handle.IsOpen;

    public static void Open(List<string> selectedAssetPaths)
    {
        _explicitInputs = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (selectedAssetPaths != null)
        {
            for (int i = 0; i < selectedAssetPaths.Count; i++)
            {
                string p = (selectedAssetPaths[i] ?? "").Replace('\\', '/').Trim('/');
                if (p.Length > 0 && seen.Add(p))
                    _explicitInputs.Add(p);
            }
        }
        _explicitInputs.Sort(StringComparer.OrdinalIgnoreCase);

        _includeDependencies = true;
        _includeScripts = true;
        _includeThumbnails = true;
        _searchQuery = "";
        _metadataExpanded = false;
        _settingsExpanded = false;
        _isExporting = false;

        var project = Project.Current;
        if (project != null)
        {
            _outputPath = Path.Combine(project.PackagesPath, project.Name + PackageFormatConstants.DefaultExtension);
            _displayName = project.Name;
            _availableSettings = ProjectSettingsMerger.EnumerateExportableSettings(project.ProjectSettingsPath);
        }
        else
        {
            _outputPath = "";
            _displayName = "Package";
            _availableSettings = new List<ExportableSettingsFile>();
        }

        _packageVersion = "1.0.0";
        _author = Environment.UserName ?? "";
        _description = "";
        _minEngineVersion = PackageSchemaRegistry.CreateCurrentEngineInfo().MinEngineVersion ?? "";
        _enabledSettings.Clear();

        RecollectDependencies(resetEnabled: true);
        _handle.Open(DrawInternal);
    }

    public static void Close()
    {
        _handle.Close();
        _explicitInputs.Clear();
        _collection = null;
        _enabledPaths.Clear();
        _enabledSettings.Clear();
        _availableSettings.Clear();
        _cachedNodes.Clear();
        _treeDirty = true;
        _isExporting = false;
    }

    private static void RecollectDependencies(bool resetEnabled)
    {
        var project = Project.Current;
        var db = EditorAssetBackend.Instance;
        if (project == null || db == null)
        {
            _collection = new PackageDependencyCollection();
            _enabledPaths.Clear();
            _treeDirty = true;
            return;
        }

        _collection = PackageDependencyCollector.Collect(project, db, _explicitInputs, new PackageDependencyOptions
        {
            IncludeDependencies = _includeDependencies,
            IncludeScriptDependencies = _includeDependencies && _includeScripts,
            IncludeAsmDefClosure = _includeDependencies && _includeScripts,
            IncludeFolderMetas = true,
            IncludeEmptySelectedFolders = true
        });

        if (resetEnabled)
        {
            _enabledPaths.Clear();
            for (int i = 0; i < _collection.Nodes.Count; i++)
            {
                var n = _collection.Nodes[i];
                if (!n.IsFolder || n.IsExplicit)
                    _enabledPaths.Add(n.Path);
            }
        }
        else
        {
            // Keep existing selection where possible, auto-enabling newly added dependency nodes.
            var validPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < _collection.Nodes.Count; i++)
            {
                var n = _collection.Nodes[i];
                validPaths.Add(n.Path);
                if (!n.IsFolder)
                    _enabledPaths.Add(n.Path);
            }
            _enabledPaths.IntersectWith(validPaths);
        }

        _treeDirty = true;
    }

    private static void EnsureTreeCache()
    {
        if (!_treeDirty) return;
        _treeDirty = false;
        _cachedNodes = BuildFlatNodeList();
        RecomputeSelectionStats();
    }

    private static void RecomputeSelectionStats()
    {
        int enabledFiles = 0;
        int totalFiles = 0;
        long bytes = 0;
        if (_collection != null)
        {
            for (int i = 0; i < _collection.Nodes.Count; i++)
            {
                var n = _collection.Nodes[i];
                if (n.IsFolder) continue;
                totalFiles++;
                if (_enabledPaths.Contains(n.Path))
                {
                    enabledFiles++;
                    bytes += n.FileSize;
                }
            }
        }
        _cachedEnabledFileCount = enabledFiles;
        _cachedTotalFileCount = totalFiles;
        _cachedEnabledBytes = bytes;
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

        using (paper.Box("pkgexp_overlay")
            .PositionType(PositionType.SelfDirected)
            .Position(0, 0)
            .Size(UnitValue.Stretch(), UnitValue.Stretch())
            .Layer(layer)
            .Enter())
        using (paper.Column("pkgexp_window")
            .Size(DialogWidth, DialogHeight)
            .Margin(UnitValue.StretchOne)
            .BackgroundColor(EditorTheme.Neutral300)
            .BorderColor(EditorTheme.Ink200).BorderWidth(1).Rounded(8)
            .Layer(layer)
            .StopEventPropagation()
            .Enter())
        {
            DrawTitle(paper, font);
            DrawTopToolbar(paper, font);
            DrawUpmDependenciesStrip(paper, font);
            DrawFileTree(paper, font);
            DrawCollapsibleMetadataAndSettings(paper, font);
            DrawOutputPathRow(paper, font);
            DrawBottomBar(paper, font);
        }
    }

    private static void DrawTitle(Paper paper, XEngine.Scribe.FontFile font)
    {
        using (paper.Row("pkgexp_title")
            .Height(34)
            .BackgroundColor(EditorTheme.Neutral200)
            .Rounded(8)
            .ChildLeft(12)
            .Enter())
        {
            paper.Box("pkgexp_title_ico")
                .Size(20, 34)
                .Text(EditorIcons.FileZipper, font).TextColor(EditorTheme.Purple400)
                .FontSize(EditorTheme.FontSize).Alignment(TextAlignment.MiddleCenter);

            paper.Box("pkgexp_title_text")
                .Height(34).ChildLeft(6)
                .Text($"{Loc.Get("package.export_title")}  (Format v{PackageFormatConstants.CurrentFormatVersion} · {EditorApplication.EngineVersion})", font)
                .TextColor(EditorTheme.Ink500)
                .FontSize(EditorTheme.FontSizeLarge)
                .Alignment(TextAlignment.MiddleLeft);

            paper.Box("pkgexp_title_spacer").Width(UnitValue.Stretch());

            paper.Box("pkgexp_close")
                .Size(34)
                .Text(EditorIcons.Xmark, font).TextColor(EditorTheme.Ink400)
                .FontSize(EditorTheme.FontSize).Alignment(TextAlignment.MiddleCenter)
                .Hovered.BackgroundColor(EditorTheme.Ink200).End()
                .Rounded(4)
                .OnClick((_) => Close());
        }
    }

    private static void DrawTopToolbar(Paper paper, XEngine.Scribe.FontFile font)
    {
        using (paper.Row("pkgexp_toolbar")
            .Height(32)
            .Padding(12, 12, 4, 4)
            .RowBetween(8)
            .Enter())
        {
            Origami.TextField(paper, "pkgexp_search", _searchQuery, v =>
            {
                if (!string.Equals(_searchQuery, v, StringComparison.Ordinal))
                {
                    _searchQuery = v;
                    _treeDirty = true;
                }
            }).Placeholder(Loc.Get("package.search_placeholder")).Width(210).Show();

            Origami.Button(paper, "pkgexp_all", Loc.Get("package.select_all"), () =>
            {
                if (_collection != null)
                {
                    for (int i = 0; i < _collection.Nodes.Count; i++)
                        if (!_collection.Nodes[i].IsFolder)
                            _enabledPaths.Add(_collection.Nodes[i].Path);
                    _treeDirty = true;
                }
            }).Width(56).Show();

            Origami.Button(paper, "pkgexp_none", Loc.Get("package.select_none"), () =>
            {
                _enabledPaths.Clear();
                _treeDirty = true;
            }).Width(56).Show();

            paper.Box("pkgexp_tb_sp").Width(UnitValue.Stretch());

            Origami.Checkbox(paper, "pkgexp_deps", _includeDependencies, v =>
            {
                _includeDependencies = v;
                RecollectDependencies(resetEnabled: false);
            }).LabelRight(Loc.Get("package.include_deps")).Show();

            Origami.Checkbox(paper, "pkgexp_scripts", _includeScripts, v =>
            {
                _includeScripts = v;
                RecollectDependencies(resetEnabled: false);
            }).LabelRight(Loc.Get("package.include_scripts")).Show();
        }
    }

    private static void DrawUpmDependenciesStrip(Paper paper, XEngine.Scribe.FontFile font)
    {
        if (_collection == null || _collection.PackageDependencies.Count == 0)
            return;

        string summary = "";
        for (int i = 0; i < _collection.PackageDependencies.Count; i++)
        {
            var dep = _collection.PackageDependencies[i];
            if (i > 0) summary += ", ";
            summary += dep.Name;
            if (!string.IsNullOrEmpty(dep.VersionRange))
                summary += $" ({dep.VersionRange})";
        }

        using (paper.Row("pkgexp_upm_bar")
            .Height(26)
            .BackgroundColor(EditorTheme.Neutral200)
            .Padding(12, 12, 2, 2)
            .RowBetween(6)
            .Enter())
        {
            paper.Box("pkgexp_upm_ico")
                .Size(16, 22)
                .Text(EditorIcons.BoxOpen, font).TextColor(EditorTheme.Blue400)
                .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleCenter);

            paper.Box("pkgexp_upm_txt")
                .Width(UnitValue.Stretch()).Height(22)
                .Text($"{Loc.Get("package.upm_deps_label")}: {summary}", font)
                .TextColor(EditorTheme.Blue400)
                .FontSize(EditorTheme.FontSizeSmall)
                .Alignment(TextAlignment.MiddleLeft)
                .Clip();
        }
    }

    private static void DrawFileTree(Paper paper, XEngine.Scribe.FontFile font)
    {
        float extraHeight = (_collection != null && _collection.PackageDependencies.Count > 0 ? 26f : 0f)
            + (_metadataExpanded ? 114f : 26f)
            + (_settingsExpanded ? Math.Min(110f, 28f + _availableSettings.Count * 22f) : 26f);

        float treeHeight = Math.Max(140f, DialogHeight - 34f - 32f - 34f - 44f - extraHeight - 16f);

        Origami.Tree(paper, "pkgexp_tree", DialogWidth - 16, treeHeight)
            .Nodes(_cachedNodes)
            .Checkboxes()
            .OnCheckedChanged((node, isChecked) =>
            {
                string path = (string)node.UserData!;
                if (node.HasChildren)
                {
                    int folderIndex = _cachedNodes.IndexOf(node);
                    for (int i = folderIndex + 1; i < _cachedNodes.Count; i++)
                    {
                        if (_cachedNodes[i].Depth <= node.Depth) break;
                        if (_cachedNodes[i].IsLeaf)
                        {
                            string childPath = (string)_cachedNodes[i].UserData!;
                            if (isChecked) _enabledPaths.Add(childPath);
                            else _enabledPaths.Remove(childPath);
                        }
                    }
                }
                else
                {
                    if (isChecked) _enabledPaths.Add(path);
                    else _enabledPaths.Remove(path);
                }
                _treeDirty = true;
            })
            .EmptyMessage(Loc.Get("package.no_assets_export"))
            .Show();
    }

    private static void DrawCollapsibleMetadataAndSettings(Paper paper, XEngine.Scribe.FontFile font)
    {
        using (paper.Column("pkgexp_collapsibles")
            .Padding(12, 12, 4, 4)
            .ColBetween(4)
            .Enter())
        {
            // 1. Metadata foldout
            Origami.Foldout(paper, "pkgexp_meta_fold", Loc.Get("package.metadata_section"))
                .AnimateExpansion(false)
                .Expanded(_metadataExpanded, v => _metadataExpanded = v)
                .Body(() =>
                {
                    using (paper.Column("pkgexp_meta_body").ColBetween(4).Padding(4, 4, 2, 2).Enter())
                    {
                        using (paper.Row("pkgexp_m_r1").Height(24).RowBetween(8).Enter())
                        {
                            LabelBox(paper, font, "pkgexp_m_name_l", Loc.Get("package.meta_name"), 68);
                            Origami.TextField(paper, "pkgexp_m_name", _displayName, v => _displayName = v).Width(170).Show();
                            LabelBox(paper, font, "pkgexp_m_ver_l", Loc.Get("package.meta_version"), 52);
                            Origami.TextField(paper, "pkgexp_m_ver", _packageVersion, v => _packageVersion = v).Width(90).Show();
                            LabelBox(paper, font, "pkgexp_m_min_l", Loc.Get("package.meta_min_engine"), 76);
                            Origami.TextField(paper, "pkgexp_m_min", _minEngineVersion, v => _minEngineVersion = v).Width(UnitValue.Stretch()).Show();
                        }
                        using (paper.Row("pkgexp_m_r2").Height(24).RowBetween(8).Enter())
                        {
                            LabelBox(paper, font, "pkgexp_m_auth_l", Loc.Get("package.meta_author"), 68);
                            Origami.TextField(paper, "pkgexp_m_auth", _author, v => _author = v).Width(170).Show();
                            LabelBox(paper, font, "pkgexp_m_desc_l", Loc.Get("package.meta_desc"), 52);
                            Origami.TextField(paper, "pkgexp_m_desc", _description, v => _description = v).Width(UnitValue.Stretch()).Show();
                        }
                        using (paper.Row("pkgexp_m_r3").Height(22).RowBetween(12).Enter())
                        {
                            Origami.Checkbox(paper, "pkgexp_thumbs", _includeThumbnails, v => _includeThumbnails = v)
                                .LabelRight(Loc.Get("package.include_thumbnails")).Show();
                        }
                    }
                });

            // 2. Shareable ProjectSettings foldout
            string settingsTitle = _enabledSettings.Count > 0
                ? $"{Loc.Get("package.include_settings")} ({_enabledSettings.Count}/{_availableSettings.Count})"
                : $"{Loc.Get("package.include_settings")} (0/{_availableSettings.Count})";

            Origami.Foldout(paper, "pkgexp_set_fold", settingsTitle)
                .AnimateExpansion(false)
                .Expanded(_settingsExpanded, v => _settingsExpanded = v)
                .Body(() =>
                {
                    if (_availableSettings.Count == 0)
                    {
                        paper.Box("pkgexp_set_none").Height(22)
                            .Text(Loc.Get("package.no_shareable_settings"), font)
                            .TextColor(EditorTheme.Ink300).FontSize(EditorTheme.FontSizeSmall)
                            .Alignment(TextAlignment.MiddleLeft);
                        return;
                    }

                    float svH = Math.Min(80f, _availableSettings.Count * 22f + 4f);
                    Origami.ScrollView(paper, "pkgexp_set_sv", DialogWidth - 40, svH)
                        .Body(_ =>
                        {
                            for (int i = 0; i < _availableSettings.Count; i++)
                            {
                                var sf = _availableSettings[i];
                                bool isOn = _enabledSettings.Contains(sf.FileName);
                                string modeTag = sf.DefaultMergeMode == PackageSettingsMergeMode.MergeAdditive ? " [Merge]" : "";
                                Origami.Checkbox(paper, $"pkgexp_set_{i}", isOn, v =>
                                {
                                    if (v) _enabledSettings.Add(sf.FileName);
                                    else _enabledSettings.Remove(sf.FileName);
                                }).LabelRight(sf.Name + modeTag).Show();
                            }
                        });
                });
        }
    }

    private static void DrawOutputPathRow(Paper paper, XEngine.Scribe.FontFile font)
    {
        using (paper.Row("pkgexp_path_row")
            .Height(30)
            .Padding(12, 12, 2, 2)
            .RowBetween(6)
            .Enter())
        {
            LabelBox(paper, font, "pkgexp_path_lbl", Loc.Get("package.save_to"), 64);

            Origami.TextField(paper, "pkgexp_path", _outputPath, v => _outputPath = v)
                .Width(UnitValue.Stretch()).Show();

            Origami.Button(paper, "pkgexp_browse", "...", () =>
            {
                EditorApplication.OpenFileDialog(FileDialogMode.Save, path =>
                {
                    if (path != null)
                    {
                        if (!path.EndsWith(PackageFormatConstants.DefaultExtension, StringComparison.OrdinalIgnoreCase))
                            path += PackageFormatConstants.DefaultExtension;
                        _outputPath = path;
                    }
                },
                startPath: Path.GetDirectoryName(_outputPath),
                filters: new[] { "*" + PackageFormatConstants.DefaultExtension },
                filterLabels: new[] { Loc.Get("editor.filter_package") });
            }).Width(32).Show();
        }
    }

    private static void DrawBottomBar(Paper paper, XEngine.Scribe.FontFile font)
    {
        using (paper.Row("pkgexp_bottom")
            .Height(42)
            .ChildLeft(12).ChildRight(12).ChildBottom(8).ChildTop(8)
            .RowBetween(8)
            .Enter())
        {
            string countText = Loc.Get("package.selected_count", new { enabled = _cachedEnabledFileCount, total = _cachedTotalFileCount })
                + $"  ({FormatSize(_cachedEnabledBytes)})";

            paper.Box("pkgexp_count")
                .Height(26)
                .Text(countText, font)
                .TextColor(EditorTheme.Ink400)
                .FontSize(EditorTheme.FontSizeSmall)
                .Alignment(TextAlignment.MiddleLeft);

            paper.Box("pkgexp_spacer").Width(UnitValue.Stretch());

            Origami.Button(paper, "pkgexp_cancel", Loc.Get("common.cancel"), Close).Width(84).Show();

            Origami.Button(paper, "pkgexp_export", Loc.Get("pref.export"), DoExport)
                .Primary()
                .Disabled(_isExporting || _enabledPaths.Count == 0)
                .Width(96).Show();
        }
    }

    private static void LabelBox(Paper paper, XEngine.Scribe.FontFile font, string id, string text, float width)
    {
        paper.Box(id)
            .Width(width).Height(22)
            .Text(text, font).TextColor(EditorTheme.Ink400)
            .FontSize(EditorTheme.FontSizeSmall)
            .Alignment(TextAlignment.MiddleRight);
    }

    private static void DoExport()
    {
        if (string.IsNullOrWhiteSpace(_outputPath))
        {
            Origami.Message(Loc.Get("package.export_error"), Loc.Get("package.err_no_path"));
            return;
        }
        if (_enabledPaths.Count == 0)
        {
            Origami.Message(Loc.Get("package.export_error"), Loc.Get("package.err_no_assets"));
            return;
        }

        var project = Project.Current;
        var db = EditorAssetBackend.Instance;
        if (project == null || db == null) return;

        string outputPath = _outputPath;
        var collection = _collection;
        var enabledCopy = new HashSet<string>(_enabledPaths, StringComparer.OrdinalIgnoreCase);
        var options = new PackageExportOptions
        {
            DisplayName = _displayName,
            PackageVersion = _packageVersion,
            Author = _author,
            MinEngineVersion = _minEngineVersion,
            Description = _description,
            IncludeDependencies = _includeDependencies,
            IncludeScriptDependencies = _includeDependencies && _includeScripts,
            IncludeAsmDefClosure = _includeDependencies && _includeScripts,
            IncludeThumbnails = _includeThumbnails,
            IncludedSettingsFiles = _enabledSettings.Count > 0 ? new HashSet<string>(_enabledSettings, StringComparer.OrdinalIgnoreCase) : null
        };

        _isExporting = true;
        Close();
        RunExportAsync(project, db, outputPath, collection, enabledCopy, options).Forget();
    }

    private static async XTaskVoid RunExportAsync(
        Project project,
        EditorAssetBackend db,
        string outputPath,
        PackageDependencyCollection? collection,
        HashSet<string> enabledCopy,
        PackageExportOptions options)
    {
        var report = await PackageExporter.ExportAsync(
            project, db, outputPath, enabledCopy, options,
            precomputedCollection: collection,
            enabledPathsFilter: enabledCopy);

        if (report.Success)
        {
            Toasts.Success(Loc.Get("package.exported_title"),
                Loc.Get("package.exported_msg", new { count = report.AssetCount }));
        }
        else if (!report.Cancelled)
        {
            Origami.Message(Loc.Get("package.export_failed"), report.Error ?? "Unknown error.");
        }
    }

    // ================================================================
    //  Flat Tree Builder (zero LINQ, cached)
    // ================================================================

    private static List<TreeNode> BuildFlatNodeList()
    {
        var result = new List<TreeNode>();
        if (_collection == null || _collection.Nodes.Count == 0)
            return result;

        string query = _searchQuery.Trim();
        bool hasQuery = query.Length > 0;

        var visibleFiles = new List<PackageDependencyNode>();
        for (int i = 0; i < _collection.Nodes.Count; i++)
        {
            var n = _collection.Nodes[i];
            if (n.IsFolder && !n.IsExplicit) continue;
            if (hasQuery && !n.Path.Contains(query, StringComparison.OrdinalIgnoreCase))
                continue;
            visibleFiles.Add(n);
        }

        var folderSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var childFolders = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var childFiles = new Dictionary<string, List<PackageDependencyNode>>(StringComparer.OrdinalIgnoreCase);

        void EnsureFolder(string folder)
        {
            if (string.IsNullOrEmpty(folder) || !folderSet.Add(folder)) return;
            string parent = Path.GetDirectoryName(folder)?.Replace('\\', '/') ?? "";
            EnsureFolder(parent);
            if (!childFolders.TryGetValue(parent, out var list))
            {
                list = new List<string>();
                childFolders[parent] = list;
            }
            list.Add(folder);
        }

        for (int i = 0; i < visibleFiles.Count; i++)
        {
            var n = visibleFiles[i];
            if (n.IsFolder)
            {
                EnsureFolder(n.Path);
            }
            else
            {
                string parent = Path.GetDirectoryName(n.Path)?.Replace('\\', '/') ?? "";
                EnsureFolder(parent);
                if (!childFiles.TryGetValue(parent, out var list))
                {
                    list = new List<PackageDependencyNode>();
                    childFiles[parent] = list;
                }
                list.Add(n);
            }
        }

        void CheckDescendants(string folderPath, ref bool allChecked, ref bool anyChecked)
        {
            if (childFiles.TryGetValue(folderPath, out var files))
            {
                for (int i = 0; i < files.Count; i++)
                {
                    if (_enabledPaths.Contains(files[i].Path)) anyChecked = true;
                    else allChecked = false;
                }
            }
            if (childFolders.TryGetValue(folderPath, out var subs))
            {
                for (int i = 0; i < subs.Count; i++)
                    CheckDescendants(subs[i], ref allChecked, ref anyChecked);
            }
        }

        void Emit(string parentKey, int depth)
        {
            if (childFolders.TryGetValue(parentKey, out var folders))
            {
                folders.Sort(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < folders.Count; i++)
                {
                    string folderPath = folders[i];
                    bool allChecked = true;
                    bool anyChecked = false;
                    CheckDescendants(folderPath, ref allChecked, ref anyChecked);
                    if (!anyChecked && !allChecked) allChecked = false;
                    bool leafEmptyFolder = !childFiles.ContainsKey(folderPath) && !childFolders.ContainsKey(folderPath);
                    if (leafEmptyFolder)
                    {
                        allChecked = _enabledPaths.Contains(folderPath);
                        anyChecked = allChecked;
                    }

                    result.Add(new TreeNode
                    {
                        Id = "f_" + folderPath,
                        Label = Path.GetFileName(folderPath),
                        Icon = EditorIcons.Folder,
                        IconColor = EditorTheme.Amber400,
                        HasChildren = !leafEmptyFolder,
                        IsLeaf = leafEmptyFolder,
                        DefaultExpanded = true,
                        Depth = depth,
                        Checked = allChecked,
                        Indeterminate = !allChecked && anyChecked,
                        UserData = folderPath
                    });

                    if (!leafEmptyFolder)
                        Emit(folderPath, depth + 1);
                }
            }

            if (childFiles.TryGetValue(parentKey, out var files))
            {
                files.Sort((a, b) => string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase));
                for (int i = 0; i < files.Count; i++)
                {
                    var node = files[i];
                    bool enabled = _enabledPaths.Contains(node.Path);
                    (string? badge, Color? badgeColor) = GetDependencyBadge(node.DependencyKind);

                    result.Add(new TreeNode
                    {
                        Id = "a_" + node.Path,
                        Label = Path.GetFileName(node.Path),
                        Icon = EditorRegistries.GetFileIcon(node.Path),
                        IconColor = badgeColor,
                        LabelColor = enabled ? badgeColor : EditorTheme.Ink300,
                        Badge = badge,
                        BadgeColor = badgeColor,
                        HasChildren = false,
                        IsLeaf = true,
                        Depth = depth,
                        Checked = enabled,
                        UserData = node.Path
                    });
                }
            }
        }

        Emit("", 0);
        return result;
    }

    private static (string? Badge, Color? Color) GetDependencyBadge(PackageDependencyKind kind) => kind switch
    {
        PackageDependencyKind.AssetDependency => ("dep", EditorTheme.Blue400),
        PackageDependencyKind.SubAssetDependency => ("sub-dep", EditorTheme.Blue400),
        PackageDependencyKind.MetaDependency => ("meta-dep", EditorTheme.Blue500),
        PackageDependencyKind.ScriptDependency => ("script", EditorTheme.Purple400),
        _ => (null, null)
    };

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024 * 1024 * 1024) return $"{bytes / (1024.0 * 1024):F1} MB";
        return $"{bytes / (1024.0 * 1024 * 1024):F2} GB";
    }
}
