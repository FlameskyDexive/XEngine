using XEngine.Editor.Core;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Rosetta;

namespace XEngine.Editor.GUI.Panels;

public partial class ProjectPanel
{
    private ElementHandle _createToolbarHandle;
    private System.Action? _openCreateToolbar;
    private System.Action<ElementHandle>? _captureCreateToolbar;
    internal System.Action? CancelPendingAssetCreation;
    internal long AssetCreationVersion;

    internal void RevealPendingCreation(ContentItem item)
    {
        if (_layout != ProjectLayout.OneColumn) return;
        RebuildOneColumnIfNeeded();
        for (int i = 0; i < _oneColumnNodes.Count; i++)
            if (ReferenceEquals(_oneColumnNodes[i].UserData, item)) { RevealOneColumnNode(i); break; }
    }

    internal bool CanCreateFromToolbar => Projects.Project.Current != null
        && !IsPackagesTreePath(_currentFolder)
        && !(Selection.GetActiveAs<ContentItem>() is { } selected && IsPackagesTreePath(selected.RelativePath));

    private void DrawCreateToolbarButton(Paper paper)
    {
        EditorToolbar.IconButton(paper, "proj_create", ProjectCreateToolbarIcon.Get(paper.DpiScale),
                _openCreateToolbar ??= OpenCreateToolbarMenu, enabled: CanCreateFromToolbar)
            .Width(26).Rounding(0).Tooltip(Loc.Get("project.create"))
            .WithHandle(_captureCreateToolbar ??= CaptureCreateToolbarHandle).Show();
    }

    private void CaptureCreateToolbarHandle(ElementHandle handle) => _createToolbarHandle = handle;

    private void OpenCreateToolbarMenu()
    {
        if (!CanCreateFromToolbar) return;
        Instance = this;
        DockSpace.SetFocusedPanel(this);
        var rect = _createToolbarHandle.Data;
        Origami.ContextMenu(rect.X, rect.Y + rect.LayoutHeight,
            builder => MenuItemAttribute.BuildContextMenu(builder, "Assets/Create"));
    }
}

internal static class ProjectCreateToolbarIcon
{
    /// <summary>IP-A3.5a: the original vector plus glyph (theme ink) — one artwork for every DPI.</summary>
    internal static IOrigamiIcon Get(float dpi) => EditorProjectIcons.Create;
}
