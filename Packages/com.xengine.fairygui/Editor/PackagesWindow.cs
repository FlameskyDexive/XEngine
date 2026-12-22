// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;

using FairyGUI;

using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.Projects;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Scribe;
using XEngine.Vector;

namespace XEngine.FairyGUI.Editor;

/// <summary>
/// Dockable FairyGUI Packages browser: scans the open project for <c>.fui</c> / <c>*_fui.bytes</c>
/// packages, lists exported components, and applies selections directly to the active
/// <see cref="UIPanel"/> or <see cref="UIPainter"/>.
/// </summary>
public sealed class PackagesWindow : DockPanel
{
    private sealed class DiscoveredPackage
    {
        public string FilePath = string.Empty;
        public string PackageId = string.Empty;
        public string PackageName = string.Empty;
        public List<string> Components = new();
    }

    private readonly List<DiscoveredPackage> _packages = new();
    private DateTime _lastScan = DateTime.MinValue;
    private int _selectedPackage = -1;
    private string _selectedPackageName = string.Empty;
    private string _selectedComponentName = string.Empty;
    private string _status = string.Empty;

    public override Float2 MinimumSize => new(480f, 320f);
    public override string Title => "FairyGUI Packages";
    public override string Icon => EditorIcons.WindowMaximize;
    public override float HeaderWidth => 34f;

    public void SetSelection(string? packageName, string? componentName)
    {
        _selectedPackageName = packageName ?? string.Empty;
        _selectedComponentName = componentName ?? string.Empty;
        _lastScan = DateTime.MinValue;
    }

    public override void OnHeaderContent(Paper paper, float width, float height)
        => Origami.Button(paper, "fgui_pkg_refresh", EditorIcons.ArrowsRotate, RefreshScan)
            .Width(MathF.Min(28f, width)).Height(MathF.Min(26f, height))
            .Tooltip("Rescan FairyGUI packages").Show();

    public override void OnGUI(Paper paper, float width, float height)
    {
        FontFile? font = EditorTheme.DefaultFont;
        if (font == null)
            return;

        if (Project.Current == null)
        {
            EditorGUI.EmptyState(paper, "fgui_no_project", "Open a project to browse FairyGUI packages.", font);
            return;
        }

        if ((DateTime.UtcNow - _lastScan).TotalSeconds > 3.0)
            RefreshScan();

        if (_packages.Count == 0)
        {
            EditorGUI.EmptyState(paper, "fgui_no_packages",
                "No FairyGUI packages (.fui or *_fui.bytes) found under Assets/.", font);
            return;
        }

        float colWidth = MathF.Max(180f, (width - 28f) * 0.5f);
        float listHeight = MathF.Max(140f, height - 76f);

        using (paper.Column("fgui_root").Width(width).Height(height).Padding(8, 8, 8, 8).Enter())
        {
            using (paper.Row("fgui_cols").Width(width - 16f).Height(listHeight).Enter())
            {
                using (paper.Column("fgui_pkg_col").Width(colWidth).Height(listHeight).Clip().Enter())
                {
                    Origami.Label(paper, "fgui_pkg_hdr", $"Packages ({_packages.Count})").Show();
                    for (int i = 0; i < _packages.Count; i++)
                    {
                        int idx = i;
                        DiscoveredPackage pkg = _packages[idx];
                        bool isSel = idx == _selectedPackage;
                        string label = isSel ? $"> {pkg.PackageName}" : pkg.PackageName;
                        Origami.Button(paper, $"fgui_pkg_{idx}", label, () =>
                        {
                            _selectedPackage = idx;
                            _selectedPackageName = pkg.PackageName;
                            _selectedComponentName = pkg.Components.Count > 0 ? pkg.Components[0] : string.Empty;
                        }).Width(colWidth - 8f).Show();
                    }
                }

                using (paper.Column("fgui_cmp_col").Width(colWidth).Height(listHeight).Clip().Enter())
                {
                    DiscoveredPackage? active = _selectedPackage >= 0 && _selectedPackage < _packages.Count
                        ? _packages[_selectedPackage]
                        : null;
                    Origami.Label(paper, "fgui_cmp_hdr",
                        active != null ? $"Components ({active.Components.Count})" : "Components").Show();

                    if (active != null)
                    {
                        for (int j = 0; j < active.Components.Count; j++)
                        {
                            string cmp = active.Components[j];
                            bool isSel = string.Equals(_selectedComponentName, cmp, StringComparison.Ordinal);
                            string label = isSel ? $"> {cmp}" : cmp;
                            Origami.Button(paper, $"fgui_cmp_{j}", label, () =>
                            {
                                _selectedComponentName = cmp;
                            }).Width(colWidth - 8f).Show();
                        }
                    }
                }
            }

            using (paper.Row("fgui_footer").Width(width - 16f).Height(32f).Enter())
            {
                Origami.Button(paper, "fgui_apply_btn", "Apply to Selected UIPanel / UIPainter", ApplyToSelection)
                    .Width(240f).Show();
                Origami.Button(paper, "fgui_rescan_btn", "Refresh", RefreshScan)
                    .Width(80f).Show();
            }

            if (!string.IsNullOrEmpty(_status))
                Origami.Label(paper, "fgui_status", _status).Show();
        }
    }

    private void RefreshScan()
    {
        _lastScan = DateTime.UtcNow;
        _packages.Clear();

        Project? project = Project.Current;
        if (project == null || string.IsNullOrEmpty(project.AssetsPath) || !Directory.Exists(project.AssetsPath))
            return;

        try
        {
            ScanDirectory(project.AssetsPath);
        }
        catch (Exception ex)
        {
            _status = $"Scan error: {ex.Message}";
        }

        _selectedPackage = -1;
        for (int i = 0; i < _packages.Count; i++)
        {
            if (string.Equals(_packages[i].PackageName, _selectedPackageName, StringComparison.OrdinalIgnoreCase))
            {
                _selectedPackage = i;
                break;
            }
        }
        if (_selectedPackage < 0 && _packages.Count > 0)
        {
            _selectedPackage = 0;
            _selectedPackageName = _packages[0].PackageName;
        }
    }

    private void ScanDirectory(string rootDir)
    {
        foreach (string file in Directory.EnumerateFiles(rootDir, "*", SearchOption.AllDirectories))
        {
            bool isFui = file.EndsWith(".fui", StringComparison.OrdinalIgnoreCase)
                || file.EndsWith("_fui.bytes", StringComparison.OrdinalIgnoreCase);
            if (!isFui)
                continue;

            try
            {
                byte[] bytes = File.ReadAllBytes(file);
                if (FairyGuiPackageImporter.TryParsePackageHeader(bytes, out string id, out string name, out _, out List<string> components))
                {
                    _packages.Add(new DiscoveredPackage
                    {
                        FilePath = file,
                        PackageId = id,
                        PackageName = name,
                        Components = components,
                    });
                }
            }
            catch
            {
                // Ignore unreadable / non-FairyGUI binary files.
            }
        }
    }

    private void ApplyToSelection()
    {
        if (_selectedPackage < 0 || _selectedPackage >= _packages.Count)
        {
            _status = "Select a FairyGUI package first.";
            return;
        }

        DiscoveredPackage pkg = _packages[_selectedPackage];
        if (string.IsNullOrEmpty(_selectedComponentName))
        {
            _status = "Select an exported component first.";
            return;
        }

        if (Selection.ActiveObject is GameObject go)
        {
            UIPanel? panel = go.GetComponent<UIPanel>();
            if (panel != null)
            {
                panel.packageName = pkg.PackageName;
                panel.packagePath = pkg.FilePath;
                panel.componentName = _selectedComponentName;
                panel.CreateUI();
                _status = $"Applied {pkg.PackageName}/{_selectedComponentName} to UIPanel '{go.Name}'.";
                return;
            }

            UIPainter? painter = go.GetComponent<UIPainter>();
            if (painter != null)
            {
                painter.packageName = pkg.PackageName;
                painter.packagePath = pkg.FilePath;
                painter.componentName = _selectedComponentName;
                painter.CreateUI();
                _status = $"Applied {pkg.PackageName}/{_selectedComponentName} to UIPainter '{go.Name}'.";
                return;
            }
        }

        _status = "Select a GameObject with a UIPanel or UIPainter component.";
    }

    public override bool SerializeState(JsonObject state)
    {
        state["selectedPackage"] = _selectedPackageName;
        state["selectedComponent"] = _selectedComponentName;
        return true;
    }

    public override void RestoreState(JsonObject state)
    {
        if (state["selectedPackage"] is JsonValue pv && pv.TryGetValue<string>(out string? pkg) && pkg != null)
            _selectedPackageName = pkg;
        if (state["selectedComponent"] is JsonValue cv && cv.TryGetValue<string>(out string? cmp) && cmp != null)
            _selectedComponentName = cmp;
    }
}
