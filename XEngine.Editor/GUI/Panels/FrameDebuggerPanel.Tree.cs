// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime.Rendering;
using XEngine.Scribe;
using XEngine.Vector;

namespace XEngine.Editor.GUI.Panels;

public sealed partial class FrameDebuggerPanel
{
    private const float SearchHeight = 25f;
    private const float FilterChipsHeight = 24f;

    private void DrawLeftColumn(Paper paper, FontFile font, float width, float height)
    {
        using (paper.Column("fd_left").Width(width).Height(height).Enter())
        {
            AttachTreePaintRegion(paper);
            using (paper.Row("fd_search_row").Width(width).Height(SearchHeight + 8f).Padding(4, 4, 4, 2).Enter())
            {
                Origami.SearchField(paper, "fd_search", _searchText, v => _searchText = v ?? "")
                    .Placeholder("Search (s:shader m:mat go:obj mesh:…)")
                    .Width(UnitValue.StretchOne)
                    .Show();
            }

            using (paper.Row("fd_filter_row").Width(width).Height(FilterChipsHeight).Padding(4, 4, 1, 3).Enter())
            {
                Origami.ButtonGroup(paper, "fd_kind_filter", _kindFilter, i => _kindFilter = i)
                    .Joined().FullWidth()
                    .Item("All").Item("Draw").Item("Clear").Item("Blit").Item("Compute")
                    .Show();
            }

            float treeH = height - SearchHeight - FilterChipsHeight - 8f;
            FrameCapture? capture = FrameDebugger.LastCapture;
            if (capture == null)
            {
                using (paper.Column("fd_tree_empty").Width(width).Height(treeH).Enter())
                {
                    EditorGUI.EmptyState(paper, "fd_empty",
                        FrameDebugger.IsEnabled
                            ? "Waiting for next frame capture…"
                            : "Enable Frame Debugger to capture the next frame",
                        font);
                }
                return;
            }

            RebuildTreeNodes(capture);
            ApplyPendingExpand();
            using (paper.Box("fd_tree_wrap").Width(width).Height(treeH).Padding(0, 6, 0, 0).Enter())
            {
                Origami.Tree(paper, "fd_tree", MathF.Max(80f, width - 6f), treeH)
                    .Nodes(_treeNodes)
                    .RowHeight(20f)
                    .ExpandStateSink(_expandStates)
                    .IsSelected(n => _selectedGroupId != null
                        ? n.Id == _selectedGroupId
                        : n.UserData is int leaf && leaf == FrameDebugger.SelectedEventIndex)
                    .OnSelect(e =>
                    {
                        if (e.Node.UserData is int leaf)
                            SelectLeaf(leaf);
                        else if (e.Node.UserData is FrameEventNode group)
                            SelectGroup(e.Node.Id, group);
                    })
                    .EmptyMessage("No events match the filter")
                    .Show();
            }
        }
    }

    /// <summary>Rebuilds the flat node list when the capture, search/kind filter, state-event
    /// visibility, or GPU timing rollup changed.</summary>
    private void RebuildTreeNodes(FrameCapture capture)
    {
        bool searching = !string.IsNullOrEmpty(_searchText) || _kindFilter != 0;
        if (ReferenceEquals(_treeCapture, capture)
            && _treeFilterText == _searchText
            && _treeShowState == _showStateEvents
            && _treeKindFilter == _kindFilter
            && _treeGpuTotalMs == capture.TotalGpuTimeMs
            && _treeNodes.Count > 0)
            return;

        _treeCapture = capture;
        _treeFilterText = _searchText;
        _treeShowState = _showStateEvents;
        _treeKindFilter = _kindFilter;
        _treeGpuTotalMs = capture.TotalGpuTimeMs;
        _treeNodes.Clear();
        _leafParentGroupIds.Clear();

        int preorder = 0;
        AppendNode(capture, capture.Root, 0, searching, rootGroupId: null, ref preorder);
    }

    /// <summary>Depth-first append honoring multi-field search (`s:`, `m:`, `go:`, `mesh:`, `rt:`
    /// or free text), event-kind chips, and state-event visibility.</summary>
    private bool AppendNode(
        FrameCapture capture, FrameEventNode node, int depth, bool searching,
        string? rootGroupId, ref int preorder)
    {
        int myPreorder = preorder++;

        if (node.LeafEventIndex is int leafIndex)
        {
            FrameEvent leaf = capture.LeafEvents[leafIndex];
            if (!_showStateEvents && IsStateEvent(leaf.Kind))
                return false;
            if (!MatchesKindFilter(leaf.Kind, _kindFilter))
                return false;
            if (!string.IsNullOrEmpty(_searchText) && !MatchesMultiFieldSearch(leaf, capture, _searchText))
                return false;

            _treeNodes.Add(new TreeNode
            {
                Id = (searching ? "fds_l" : "fdl_") + leafIndex,
                Label = node.Label,
                Depth = depth,
                IsLeaf = true,
                Badge = leaf.GpuTimeMs >= 0f ? $"{leaf.GpuTimeMs:0.00}ms" : null,
                BadgeColor = EditorTheme.InkDim,
                UserData = leafIndex,
            });
            if (rootGroupId != null)
                _leafParentGroupIds[leafIndex] = rootGroupId;
            return true;
        }

        // Group: append tentatively, roll back when no descendant survives the filter.
        string groupId = (searching ? "fds_g" : "fdg_") + myPreorder;
        bool isCameraGroup = node.Label.Contains(".Render: ", StringComparison.Ordinal)
            || node.Label.StartsWith("Camera ", StringComparison.Ordinal);

        string? badge = null;
        if (node.GpuTimeMs >= 0f && node.Badge > 0)
            badge = $"{node.Badge} · {node.GpuTimeMs:0.00}ms";
        else if (node.GpuTimeMs >= 0f)
            badge = $"{node.GpuTimeMs:0.00}ms";
        else if (node.Badge > 0)
            badge = node.Badge.ToString();

        var groupNode = new TreeNode
        {
            Id = groupId,
            Label = node.Label,
            Depth = depth,
            HasChildren = true,
            DefaultExpanded = depth <= 2,
            Icon = isCameraGroup ? EditorIcons.Camera : "",
            Badge = badge,
            BadgeColor = EditorTheme.InkDim,
            UserData = node,
        };
        if (searching)
            groupNode.OverrideExpanded = true;
        int myRow = _treeNodes.Count;
        _treeNodes.Add(groupNode);

        bool any = false;
        for (int i = 0; i < node.Children.Count; i++)
            any |= AppendNode(capture, node.Children[i], depth + 1, searching, groupId, ref preorder);

        if (!any)
        {
            _treeNodes.RemoveAt(myRow);
            return false;
        }
        return true;
    }

    internal static bool MatchesKindFilter(FrameEventKind kind, int filter) => filter switch
    {
        1 => kind is FrameEventKind.Draw or FrameEventKind.DrawInstanced,
        2 => kind == FrameEventKind.Clear,
        3 => kind == FrameEventKind.Blit,
        4 => kind == FrameEventKind.Dispatch,
        _ => true,
    };

    internal static bool MatchesMultiFieldSearch(FrameEvent leaf, FrameCapture capture, string query)
    {
        string trimmed = query.Trim();
        if (trimmed.Length == 0) return true;

        DrawAnnotation? ann = leaf.Annotation;
        string[] tokens = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < tokens.Length; i++)
        {
            string tok = tokens[i];
            int colon = tok.IndexOf(':');
            if (colon > 0 && colon < tok.Length - 1)
            {
                string prefix = tok[..colon].ToLowerInvariant();
                string val = tok[(colon + 1)..];
                bool matched = prefix switch
                {
                    "s" or "shader" => (ann?.ShaderName?.Contains(val, StringComparison.OrdinalIgnoreCase) ?? false)
                        || (ann?.PassName?.Contains(val, StringComparison.OrdinalIgnoreCase) ?? false),
                    "m" or "mat" or "material" => ann?.MaterialName?.Contains(val, StringComparison.OrdinalIgnoreCase) ?? false,
                    "go" or "obj" or "object" => ann?.ObjectName?.Contains(val, StringComparison.OrdinalIgnoreCase) ?? false,
                    "mesh" => ann?.MeshName?.Contains(val, StringComparison.OrdinalIgnoreCase) ?? false,
                    "cb" => leaf.CommandBufferName?.Contains(val, StringComparison.OrdinalIgnoreCase) ?? false,
                    "rt" => MatchesBoundRenderTarget(leaf, capture, val),
                    _ => MatchesAnyField(leaf, ann, tok),
                };
                if (!matched) return false;
            }
            else if (!MatchesAnyField(leaf, ann, tok))
            {
                return false;
            }
        }
        return true;
    }

    private static bool MatchesAnyField(FrameEvent leaf, DrawAnnotation? ann, string needle)
    {
        if (leaf.Label.Contains(needle, StringComparison.OrdinalIgnoreCase)) return true;
        if (leaf.CommandBufferName != null && leaf.CommandBufferName.Contains(needle, StringComparison.OrdinalIgnoreCase)) return true;
        if (ann == null) return false;
        if (ann.ShaderName.Contains(needle, StringComparison.OrdinalIgnoreCase)) return true;
        if (ann.MaterialName.Contains(needle, StringComparison.OrdinalIgnoreCase)) return true;
        if (ann.MeshName.Contains(needle, StringComparison.OrdinalIgnoreCase)) return true;
        if (ann.ObjectName.Contains(needle, StringComparison.OrdinalIgnoreCase)) return true;
        if (ann.BatchBreakReason.Contains(needle, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static bool MatchesBoundRenderTarget(FrameEvent leaf, FrameCapture capture, string val)
    {
        for (int i = Math.Min(leaf.OpIndex, capture.Ops.Count - 1); i >= 0; i--)
        {
            if (capture.Ops[i].RenderTarget is { } rt)
                return rt.Name.Contains(val, StringComparison.OrdinalIgnoreCase);
        }
        return "Backbuffer".Contains(val, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsStateEvent(FrameEventKind kind) =>
        kind is FrameEventKind.SetRenderTarget or FrameEventKind.UpdateResource;

    /// <summary>Clicking a group row selects it and truncates the replay after the group's LAST
    /// event, so the view shows everything the group rendered. Expansion stays on the chevron.</summary>
    private void SelectGroup(string nodeId, FrameEventNode group)
    {
        int lastLeaf = LastLeafIndex(group);
        if (lastLeaf < 0) return;
        SelectLeaf(lastLeaf);
        _selectedGroupId = nodeId;
    }

    private static int LastLeafIndex(FrameEventNode node)
    {
        if (node.LeafEventIndex is int leaf)
            return leaf;
        int last = -1;
        for (int i = 0; i < node.Children.Count; i++)
        {
            int childLast = LastLeafIndex(node.Children[i]);
            if (childLast > last)
                last = childLast;
        }
        return last;
    }

    /// <summary>Expansion writes are deferred one frame (the Tree widget owns element storage
    /// during its pass); applied here on the next rebuild-stable node list.</summary>
    private void ApplyPendingExpand()
    {
        if (_pendingExpandStates.Count == 0) return;
        for (int i = 0; i < _treeNodes.Count; i++)
        {
            if (_pendingExpandStates.TryGetValue(_treeNodes[i].Id, out bool value))
                _treeNodes[i].OverrideExpanded = value;
        }
        _pendingExpandStates.Clear();
    }
}
