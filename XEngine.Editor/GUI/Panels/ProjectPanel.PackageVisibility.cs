using System;
using System.Collections.Generic;
using XEngine.Editor.Core;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Packages;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Rosetta;
using XEngine.Editor.Theming;
using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.Panels;

public partial class ProjectPanel
{
    private bool _skipHiddenPackages;
    private Project? _visibilityProject;
    private IReadOnlyList<ResolvedPackage>? _visibilityPackages;
    private readonly HashSet<string> _optionalHiddenPackages = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _alwaysHiddenPackages = new(StringComparer.OrdinalIgnoreCase);
    private long _packageVisibilityRevision;
    private string _hiddenPackageCountText = "0";
    private Action? _togglePackageVisibility;
    private Action<ElementHandle>? _capturePackageVisibility;
    private ElementHandle _packageVisibilityHandle;
    private Paper? _packageVisibilityPaper;
    private Action? _drawPackageVisibility;

    internal int HiddenPackageCount { get { RefreshPackageVisibility(); return _optionalHiddenPackages.Count; } }

    private void RefreshPackageVisibility()
    {
        var project = Project.Current;
        var packages = project != null ? PackageManager.PeekCached(project) : null;
        if (ReferenceEquals(project, _visibilityProject) && ReferenceEquals(packages, _visibilityPackages)) return;
        _visibilityProject = project; _visibilityPackages = packages;
        _optionalHiddenPackages.Clear(); _alwaysHiddenPackages.Clear();
        if (packages != null)
            for (int i = 0; i < packages.Count; i++)
            {
                var package = packages[i];
                if (package.Source == PackageSource.Embed) continue;
                if (package.AlwaysHiddenInProject) _alwaysHiddenPackages.Add(package.Name);
                else if (package.HideInEditor) _optionalHiddenPackages.Add(package.Name);
            }
        _hiddenPackageCountText = _optionalHiddenPackages.Count > 999 ? "999+" : _optionalHiddenPackages.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _packageVisibilityRevision++;
        // The backend's cached package folder labels must also follow same-count replacement.
        if (project != null && EditorAssetBackend.Instance is { } db && db.IsForProject(project)) db.InvalidateFolderIndex();
    }

    private static ReadOnlySpan<char> PackageNameSpan(string path)
    {
        if (!IsPackagePath(path)) return default;
        var name = path.AsSpan("Packages/".Length);
        int end = name.IndexOfAny('/', '#');
        return end < 0 ? name : name[..end];
    }

    internal bool IsProjectPackagePathVisible(string path)
    {
        RefreshPackageVisibility();
        var name = PackageNameSpan(path);
        return name.IsEmpty || (!_alwaysHiddenPackages.GetAlternateLookup<ReadOnlySpan<char>>().Contains(name)
            && (!_skipHiddenPackages || !_optionalHiddenPackages.GetAlternateLookup<ReadOnlySpan<char>>().Contains(name)));
    }

    internal void SetSkipHiddenPackages(bool skip)
    {
        if (_skipHiddenPackages == skip) return;
        EndOwnedProjectRename();
        _skipHiddenPackages = skip;
        _packageVisibilityRevision++;
        EnsureVisiblePackageFolder();
        EditorApplication.Instance?.InvalidateSurface(EditorSurfaceDirtyReason.AssetData);
    }

    private bool RetainHiddenPackageExpansion(EditorAssetBackend db, string id)
    {
        if (!_skipHiddenPackages) return false;
        string? path = null;
        if (id.StartsWith("asset:", StringComparison.Ordinal) && Guid.TryParseExact(id.AsSpan(6), "N", out var guid))
            path = db.GuidToPath(guid);
        else if (id.StartsWith("path:", StringComparison.Ordinal))
        {
            string candidate = id[5..];
            if (db.FolderExists(candidate)) path = candidate;
        }
        return path != null && !IsProjectPackagePathVisible(path);
    }

    private void EnsureVisiblePackageFolder()
    {
        if (!IsProjectPackagePathVisible(_currentFolder)) _currentFolder = "Packages";
    }

    private string RevealProjectPackageFolder(string folder)
    {
        RefreshPackageVisibility();
        var name = PackageNameSpan(folder);
        if (!name.IsEmpty && _alwaysHiddenPackages.GetAlternateLookup<ReadOnlySpan<char>>().Contains(name)) return "Packages";
        if (_skipHiddenPackages && !name.IsEmpty && _optionalHiddenPackages.GetAlternateLookup<ReadOnlySpan<char>>().Contains(name))
            SetSkipHiddenPackages(false);
        return folder;
    }

    private void DrawPackageVisibilityButton(Paper paper)
    {
        RefreshPackageVisibility();
        _packageVisibilityPaper = paper;
        Origami.Button(paper, "proj_package_visibility", "",
                _togglePackageVisibility ??= () => SetSkipHiddenPackages(!_skipHiddenPackages))
            .CustomContent(_drawPackageVisibility ??= DrawPackageVisibilityContent)
            .Width(50).Height(EditorToolbar.ButtonHeight).Ghost().Rounding(0)
            .Tooltip(Loc.Get(_skipHiddenPackages ? "project.show_hidden_packages" : "project.hide_hidden_packages"))
            .WithHandle(_capturePackageVisibility ??= handle => _packageVisibilityHandle = handle).Show();
    }

    private void DrawPackageVisibilityContent()
    {
        var paper = _packageVisibilityPaper!;
        // IP-A3.5a: theme-ink eye / slashed-eye vectors replace the extracted bitmaps.
        var icon = _skipHiddenPackages ? EditorProjectIcons.PackagesHidden : EditorProjectIcons.PackagesVisible;
        using (paper.Row("proj_package_visibility_content").Width(44).Height(20).Margin(3, 0, 0, 0).RowBetween(2).IsNotInteractable().Enter())
        {
            paper.Box("proj_package_visibility_icon").Width(16).Height(20).Icon(paper, icon, Color.White, size: 16);
            paper.Box("proj_package_visibility_count").Width(26).Height(20)
                .Text(_hiddenPackageCountText, Origami.Current.Font).FontSize(11)
                .TextColor(EditorTheme.Ink500).Alignment(TextAlignment.MiddleLeft);
        }
    }
}
