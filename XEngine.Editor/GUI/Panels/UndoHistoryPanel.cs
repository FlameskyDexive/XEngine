// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Globalization;

using XEngine.Editor.Core;
using XEngine.Editor.Theming;
using XEngine.Editor.UI;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Scribe;
using XEngine.Vector;

using Color = System.Drawing.Color;
using TextAlignment = XEngine.PaperUI.TextAlignment;

namespace XEngine.Editor.GUI.Panels;

/// <summary>
/// Dockable Undo History inspector (<c>Window/General/Undo History</c>).
/// Displays the full chronological Undo and Redo stacks with integer group IDs, record counts,
/// per-step memory usage, clean save-point badges, search filtering, and one-click jump to any
/// historical state.
/// </summary>
public sealed class UndoHistoryPanel : DockPanel
{
    [MenuItem("Window/General/Undo History", priority: 9)]
    private static void Open() => EditorApplication.Instance?.OpenPanel(typeof(UndoHistoryPanel));

    public override string Title => "Undo History";
    public override string Icon => EditorIcons.RotateLeft;
    public override Float2 MinimumSize => new(320f, 220f);

    private string _search = string.Empty;

    private const float ToolbarHeight = 32f;
    private const float StatusBarHeight = 24f;
    private const float RowHeight = 26f;

    public override void OnGUI(Paper paper, float width, float height)
    {
        FontFile? font = EditorTheme.DefaultFont;
        FontFile? mono = EditorTheme.FontMono ?? font;
        if (font == null) return;

        IReadOnlyList<UndoStepInfo> undoList = Undo.GetUndoList();
        IReadOnlyList<UndoStepInfo> redoList = Undo.GetRedoList();

        using (paper.Column("uh_root").Size(width, height).BackgroundColor(EditorTheme.Neutral200).Enter())
        {
            DrawToolbar(paper, font, width);
            paper.Box("uh_sep_top").Width(width).Height(1).BackgroundColor(EditorTheme.BorderSoft).IsNotInteractable();

            float listHeight = MathF.Max(60f, height - ToolbarHeight - StatusBarHeight - 2f);
            DrawHistoryList(paper, font, mono!, width, listHeight, undoList, redoList);

            paper.Box("uh_sep_bot").Width(width).Height(1).BackgroundColor(EditorTheme.BorderSoft).IsNotInteractable();
            DrawStatusBar(paper, font, mono!, width, undoList.Count, redoList.Count);
        }
    }

    private void DrawToolbar(Paper paper, FontFile font, float width)
    {
        using (paper.Row("uh_tb").Width(width).Height(ToolbarHeight).Padding(8, 8, 4, 4).RowBetween(6)
            .BackgroundColor(EditorTheme.Neutral400).Enter())
        {
            Origami.Button(paper, "uh_undo", $"{EditorIcons.RotateLeft} Undo", Undo.PerformUndo)
                .Width(68).Height(22).Disabled(!Undo.CanUndo).Tooltip(Undo.UndoDescription).Show();
            Origami.Button(paper, "uh_redo", $"{EditorIcons.RotateRight} Redo", Undo.PerformRedo)
                .Width(68).Height(22).Disabled(!Undo.CanRedo).Tooltip(Undo.RedoDescription).Show();

            float searchW = MathF.Max(80f, width - 230f);
            Origami.TextField(paper, "uh_search", _search, v => _search = v ?? string.Empty)
                .Placeholder("Filter history…")
                .Width(searchW).Height(22).Show();

            Origami.Button(paper, "uh_clear", "Clear", Undo.Clear)
                .Ghost().Width(52).Height(22).Disabled(!Undo.CanUndo && !Undo.CanRedo)
                .Tooltip("Clear all Undo and Redo history").Show();
        }
    }

    private void DrawHistoryList(
        Paper paper, FontFile font, FontFile mono,
        float width, float height,
        IReadOnlyList<UndoStepInfo> undoList,
        IReadOnlyList<UndoStepInfo> redoList)
    {
        string filter = _search.Trim();
        bool hasFilter = filter.Length > 0;
        int currentIndex = undoList.Count;

        Origami.ScrollView(paper, "uh_list", width, height).Padding(6, 6, 4, 4).Body(() =>
        {
            float rowW = MathF.Max(180f, width - 20f);

            // Baseline row (jump to undo count 0)
            if (!hasFilter || "initial baseline".Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                bool isCurrent = currentIndex == 0;
                DrawRow(paper, font, mono, "uh_row_0", rowW,
                    indexLabel: "0",
                    groupLabel: "BASE",
                    name: "(Initial Baseline State)",
                    meta: "Start",
                    isCurrent: isCurrent,
                    isRedo: false,
                    isCleanPoint: false,
                    isAssetOnly: false,
                    onClick: () => Undo.JumpToUndoIndex(0));
            }

            // Undo stack (chronological: oldest -> newest)
            for (int i = 0; i < undoList.Count; i++)
            {
                UndoStepInfo step = undoList[i];
                if (hasFilter && !MatchesFilter(step, filter)) continue;

                int targetIdx = step.Index;
                bool isCurrent = (i == undoList.Count - 1);
                DrawRow(paper, font, mono, $"uh_u_{i}", rowW,
                    indexLabel: step.Index.ToString(CultureInfo.InvariantCulture),
                    groupLabel: $"G{step.Group}",
                    name: step.Name,
                    meta: $"{step.RecordCount} op{(step.RecordCount == 1 ? "" : "s")} · {FormatBytes(step.EstimatedBytes)}",
                    isCurrent: isCurrent,
                    isRedo: false,
                    isCleanPoint: step.IsCleanPoint,
                    isAssetOnly: !step.AffectsScene,
                    onClick: () => Undo.JumpToUndoIndex(targetIdx));
            }

            // Redo stack (dimmed future states)
            for (int i = 0; i < redoList.Count; i++)
            {
                UndoStepInfo step = redoList[i];
                if (hasFilter && !MatchesFilter(step, filter)) continue;

                int targetIdx = step.Index;
                DrawRow(paper, font, mono, $"uh_r_{i}", rowW,
                    indexLabel: step.Index.ToString(CultureInfo.InvariantCulture),
                    groupLabel: $"G{step.Group}",
                    name: step.Name,
                    meta: $"{step.RecordCount} op{(step.RecordCount == 1 ? "" : "s")} · {FormatBytes(step.EstimatedBytes)}",
                    isCurrent: false,
                    isRedo: true,
                    isCleanPoint: step.IsCleanPoint,
                    isAssetOnly: !step.AffectsScene,
                    onClick: () => Undo.JumpToUndoIndex(targetIdx));
            }

            if (undoList.Count == 0 && redoList.Count == 0)
            {
                paper.Box("uh_empty_hint").Width(rowW).Height(36).Padding(8, 8, 8, 0)
                    .Text("No edits recorded yet. Edit the scene or an asset to populate history.", font)
                    .TextColor(EditorTheme.Ink300).FontSize(EditorTheme.FontSizeSmall)
                    .Alignment(TextAlignment.MiddleLeft).TextTruncate().IsNotInteractable();
            }
        });
    }

    private static void DrawRow(
        Paper paper, FontFile font, FontFile mono,
        string id, float width,
        string indexLabel, string groupLabel, string name, string meta,
        bool isCurrent, bool isRedo, bool isCleanPoint, bool isAssetOnly,
        Action onClick)
    {
        Color bg = isCurrent
            ? EditorTheme.Selected
            : Color.Transparent;
        Color nameColor = isCurrent
            ? Color.White
            : isRedo ? EditorTheme.Ink300 : EditorTheme.Ink400;
        Color subColor = isCurrent
            ? Color.FromArgb(225, 255, 255, 255)
            : EditorTheme.Ink300;
        Color pillBg = isCurrent
            ? Color.FromArgb(64, 0, 0, 0)
            : EditorTheme.Neutral400;

        using (paper.Row(id).Width(width).Height(RowHeight).Margin(0, 0, 1, 1).Rounded(4).Padding(6, 6, 0, 0).RowBetween(6)
            .BackgroundColor(bg)
            .Hovered.BackgroundColor(isCurrent ? EditorTheme.Selected : EditorTheme.Hover).End()
            .OnClick(_ => onClick())
            .Enter())
        {
            paper.Box($"{id}_idx").Width(24).Height(RowHeight)
                .Text(indexLabel, mono).TextColor(subColor).FontSize(EditorTheme.FontSizeSmall)
                .Alignment(TextAlignment.MiddleRight).IsNotInteractable();

            paper.Box($"{id}_grp").Width(38).Height(18).Margin(0, 0, 4, 4).Rounded(3)
                .BackgroundColor(pillBg)
                .Text(groupLabel, mono)
                .TextColor(isCurrent ? Color.White : EditorTheme.Ink300)
                .FontSize(10f).Alignment(TextAlignment.MiddleCenter).IsNotInteractable();

            float badgesW = (isCleanPoint ? 48f : 0f) + (isAssetOnly ? 44f : 0f) + (isCurrent ? 52f : 0f);
            float nameW = MathF.Max(80f, width - 24f - 38f - 118f - badgesW - 30f);
            paper.Box($"{id}_name").Width(nameW).Height(RowHeight)
                .Text(name, font).TextColor(nameColor).FontSize(EditorTheme.FontSizeSmall)
                .Alignment(TextAlignment.MiddleLeft).TextTruncate().IsNotInteractable();

            if (isAssetOnly)
            {
                paper.Box($"{id}_asset").Width(40).Height(16).Margin(0, 0, 5, 5).Rounded(3)
                    .BackgroundColor(pillBg)
                    .Text("Asset", font).TextColor(subColor).FontSize(10f)
                    .Alignment(TextAlignment.MiddleCenter).IsNotInteractable();
            }

            if (isCleanPoint)
            {
                paper.Box($"{id}_saved").Width(44).Height(16).Margin(0, 0, 5, 5).Rounded(3)
                    .BackgroundColor(EditorTheme.Green400)
                    .Text("Saved", font).TextColor(Color.Black).FontSize(10f)
                    .Alignment(TextAlignment.MiddleCenter).IsNotInteractable();
            }

            if (isCurrent)
            {
                paper.Box($"{id}_cur").Width(48).Height(16).Margin(0, 0, 5, 5).Rounded(3)
                    .BackgroundColor(Color.FromArgb(80, 0, 0, 0))
                    .Text("Active", font).TextColor(Color.White).FontSize(10f)
                    .Alignment(TextAlignment.MiddleCenter).IsNotInteractable();
            }

            paper.Box($"{id}_meta").Width(112).Height(RowHeight)
                .Text(meta, mono).TextColor(subColor).FontSize(10f)
                .Alignment(TextAlignment.MiddleRight).TextTruncate().IsNotInteractable();
        }
    }

    private static void DrawStatusBar(Paper paper, FontFile font, FontFile mono, float width, int undoCount, int redoCount)
    {
        string left = $"Undo: {undoCount}/{Undo.MaxSteps}   ·   Redo: {redoCount}   ·   Group #{Undo.GetCurrentGroup()}";
        string right = $"Memory: {FormatBytes(Undo.CurrentMemoryBytes)} / {FormatBytes(Undo.MaxMemoryBytes)}";

        using (paper.Row("uh_status").Width(width).Height(StatusBarHeight).Padding(8, 8, 0, 0)
            .BackgroundColor(EditorTheme.Neutral400).Enter())
        {
            float half = MathF.Max(100f, (width - 16f) * 0.55f);
            paper.Box("uh_st_l").Width(half).Height(StatusBarHeight)
                .Text(left, font).TextColor(EditorTheme.Ink300).FontSize(EditorTheme.FontSizeSmall)
                .Alignment(TextAlignment.MiddleLeft).TextTruncate().IsNotInteractable();
            paper.Box("uh_st_r").Width(MathF.Max(80f, width - 16f - half)).Height(StatusBarHeight)
                .Text(right, mono).TextColor(EditorTheme.Ink300).FontSize(EditorTheme.FontSizeSmall)
                .Alignment(TextAlignment.MiddleRight).TextTruncate().IsNotInteractable();
        }
    }

    private static bool MatchesFilter(UndoStepInfo step, string filter)
        => step.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
        || ($"G{step.Group}").Contains(filter, StringComparison.OrdinalIgnoreCase);

    internal static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.0} KB";
        return $"{bytes / (1024.0 * 1024.0):0.00} MB";
    }
}
