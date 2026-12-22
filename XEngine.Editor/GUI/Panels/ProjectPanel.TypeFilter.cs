using System;
using System.Collections.Generic;
using XEngine.Editor.Core;
using XEngine.Editor.Projects;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.Events;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Rosetta;
using XEngine.Vector;
using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.Panels;

public partial class ProjectPanel
{
    internal static readonly (string Label, string[] Types)[] TypeFilterGroups =
    {
        ("Animation Clip", new[] { "AnimationClip" }), ("Audio Clip", new[] { "AudioClip" }),
        ("Audio Mixer", new[] { "AudioMixer" }), ("Compute Shader", new[] { "ComputeShader" }),
        ("Font", new[] { "Font" }), ("GUI Skin", new[] { "GUISkin" }),
        ("Graph", new[] { "GraphAsset", "VisualEffectAsset", "ScriptGraphAsset" }),
        ("Material", new[] { "Material" }), ("Mesh", new[] { "Mesh" }), ("Model", new[] { "Model" }),
        ("Physics Material", new[] { "PhysicsMaterial" }), ("Prefab", new[] { "Prefab" }),
        ("Scene", new[] { "Scene" }), ("Script", new[] { "Script" }), ("Shader", new[] { "Shader" }),
        ("Sprite", new[] { "Sprite" }), ("Texture", new[] { "Texture" }),
        ("Video Clip", new[] { "VideoClip" }),
        ("Visual Effect Asset", new[] { "VisualEffectAsset", "VisualEffectSubgraph" }),
    };

    private Paper? _typeFilterPaper;
    private Project? _typeFilterProject;
    private CustomDrawModal? _typeFilterPopup;
    private ElementHandle _typeFilterHandle;
    private int _typeFilterTriggerId;
    private bool _typeFilterEditable, _typeFilterResetScroll;
    private uint _typeFilterChecks = 1; // SetupDroplists initially checks the first actual type.
    private string? _typeFilterQueryText;
    private Rect _typeFilterAnchor;
    private string? _typeFilterPopupId, _typeFilterOutsideId, _typeFilterScrollId;
    private Action? _toggleTypeFilter, _drawTypeFilterRows;
    private Action<ElementHandle>? _captureTypeFilter;
    private Action<ElementHandle, Rect>? _captureTypeFilterRect;
    private Action<ClickEvent>? _closeTypeFilterOutside;
    private Action<ClickEvent>[]? _chooseTypeFilter;

    internal uint TypeFilterChecks
    {
        get
        {
            if (!string.Equals(_typeFilterQueryText, _searchText, StringComparison.Ordinal))
            {
                _typeFilterQueryText = _searchText;
                var types = SearchQuery.Parse(_searchText).Types;
                // Unity SyncFilterGUI only updates nonempty type filters, using display-name
                // equality (even for grouped names). Empty searches retain their visual checks.
                if (types.Count != 0)
                {
                    _typeFilterChecks = 0;
                    for (int i = 0; i < TypeFilterGroups.Length; i++)
                        for (int j = 0; j < types.Count; j++)
                            if (types[j].Equals(TypeFilterGroups[i].Label, StringComparison.Ordinal))
                            { _typeFilterChecks |= 1u << i; break; }
                }
            }
            return _typeFilterChecks;
        }
    }

    internal void ToggleTypeFilter(int index, bool control)
    {
        if ((uint)index >= TypeFilterGroups.Length) return;
        uint checks = TypeFilterChecks;
        uint bit = 1u << index;
        _typeFilterChecks = (control ? checks : checks & bit) ^ bit;
        var tokens = new List<string>();
        foreach (string token in SearchQuery.Tokens(_searchText))
            if (!token.StartsWith("t:", StringComparison.OrdinalIgnoreCase)) tokens.Add(token);
        for (int i = 0; i < TypeFilterGroups.Length; i++)
            if ((_typeFilterChecks & (1u << i)) != 0)
                foreach (string type in TypeFilterGroups[i].Types) tokens.Add(SearchQuery.FilterToken("t:", type));
        _searchText = string.Join(' ', tokens);
        _typeFilterQueryText = _searchText; // Callback-generated filters retain their actual group checks.
        EditorApplication.Instance?.InvalidateSurface(EditorSurfaceDirtyReason.AssetData);
    }

    private void DrawTypeFilterToolbar(Paper paper)
    {
        if (!ReferenceEquals(_typeFilterPaper, paper) || !ReferenceEquals(_typeFilterProject, Project.Current))
        {
            CloseTypeFilterPopup();
            if (!ReferenceEquals(_typeFilterProject, Project.Current)) { _typeFilterChecks = 1; _typeFilterQueryText = null; }
            _typeFilterPaper = paper; _typeFilterProject = Project.Current;
        }
        _typeFilterEditable = !Origami.IsReadOnly;
        if (!_typeFilterEditable) CloseTypeFilterPopup();
        EditorToolbar.IconButton(paper, "proj_type_filter", ProjectFilterToolbarIcons.Get(false, paper.DpiScale),
                _toggleTypeFilter ??= ToggleTypeFilterPopup, enabled: _typeFilterEditable)
            .Rounding(0).Tooltip(Loc.Get("project.search_type"))
            .WithHandle(_captureTypeFilter ??= h =>
            {
                _typeFilterHandle = h; _typeFilterTriggerId = h.Data.ID;
                h.Data.OnPostLayout += _captureTypeFilterRect ??= (_, rect) => _typeFilterAnchor = rect;
            }).Show();
    }

    private bool HasTypeFilterOwner(Paper paper)
        => ReferenceEquals(_typeFilterPaper, paper) && ReferenceEquals(_typeFilterProject, Project.Current)
            && _typeFilterEditable && paper.FindElementByID(_typeFilterTriggerId).IsValid;

    private void ToggleTypeFilterPopup()
    {
        if (_typeFilterPopup != null) { CloseTypeFilterPopup(); return; }
        if (_typeFilterPaper is not { } paper || !HasTypeFilterOwner(paper)) return;
        _ = TypeFilterChecks;
        var popup = new CustomDrawModal(DrawTypeFilterPopup)
        { BackdropAlpha = 0, BackdropFocusable = false, CloseOnBackdrop = false, CloseOnEscape = false };
        _typeFilterPopup = popup;
        _typeFilterPopupId ??= "proj_type_popup_" + _savedSearchOwner;
        _typeFilterOutsideId ??= "proj_type_outside_" + _savedSearchOwner;
        _typeFilterScrollId ??= "proj_type_scroll_" + _savedSearchOwner;
        _chooseTypeFilter = new Action<ClickEvent>[TypeFilterGroups.Length];
        for (int i = 0; i < _chooseTypeFilter.Length; i++)
        {
            int index = i;
            _chooseTypeFilter[i] = e =>
            {
                if (!ReferenceEquals(_typeFilterPopup, popup) || !HasTypeFilterOwner(paper)
                    || !Modal.IsTopmost(popup, paper) || e.Button != PaperMouseBtn.Left) return;
                ToggleTypeFilter(index, paper.IsKeyDown(PaperKey.LeftControl) || paper.IsKeyDown(PaperKey.RightControl));
            };
        }
        _closeTypeFilterOutside = _ =>
        {
            if (ReferenceEquals(_typeFilterPopup, popup) && Modal.IsTopmost(popup, paper)) CloseTypeFilterPopup();
        };
        _typeFilterResetScroll = true;
        Modal.Push(popup, paper);
    }

    private void CloseTypeFilterPopup()
    {
        var popup = _typeFilterPopup; _typeFilterPopup = null;
        if (popup != null) Modal.Remove(popup);
        _typeFilterResetScroll = false;
        _chooseTypeFilter = null; _closeTypeFilterOutside = null;
    }

    private void ClearTypeFilterToolbar()
    {
        CloseTypeFilterPopup();
        _typeFilterPaper = null; _typeFilterProject = null; _typeFilterHandle = default;
        _typeFilterTriggerId = 0; _typeFilterEditable = false;
        _typeFilterChecks = 1; _typeFilterQueryText = null; _typeFilterAnchor = default;
        _typeFilterPopupId = _typeFilterOutsideId = _typeFilterScrollId = null;
        _toggleTypeFilter = _drawTypeFilterRows = null;
        _captureTypeFilter = null; _captureTypeFilterRect = null;
    }

    private void DrawTypeFilterPopup(Paper paper, int layer, int stackIndex)
    {
        var popup = _typeFilterPopup;
        if (popup == null || !HasTypeFilterOwner(paper)) { CloseTypeFilterPopup(); return; }
        bool top = Modal.IsTopmost(popup, paper);
        if (top)
        {
            paper.SkipKeyboardNavigation = true;
            if (paper.IsKeyPressed(PaperKey.Escape)) { CloseTypeFilterPopup(); return; }
        }
        paper.Box(_typeFilterOutsideId!).PositionType(PositionType.SelfDirected)
            .Position(0, 0).Size(UnitValue.Stretch(), UnitValue.Stretch()).Layer(layer).IsNotFocusable()
            .StopEventPropagation().OnPress(_closeTypeFilterOutside!);
        var anchor = _typeFilterAnchor;
        float width = Math.Min(150, (float)paper.ScreenRect.Size.X);
        float height = Math.Min(324, (float)paper.ScreenRect.Size.Y);
        float x = Math.Clamp(anchor.Min.X, 0, Math.Max(0, (float)paper.ScreenRect.Size.X - width));
        float y = anchor.Max.Y;
        if (y + height > paper.ScreenRect.Size.Y) y = Math.Max(0, anchor.Min.Y - height);
        using (paper.Column(_typeFilterPopupId!).PositionType(PositionType.SelfDirected)
            .Position(x, y).Size(width, height).BackgroundColor(Color.FromArgb(60, 60, 60))
            .BorderColor(Color.FromArgb(95, 95, 95)).BorderWidth(1).Layer(layer + 1)
            .StopEventPropagation().Enter())
        {
            if (top) paper.SetFocus(paper.CurrentParent);
            if (_typeFilterResetScroll)
            {
                Origami.ScrollTo(_typeFilterScrollId!, new Float2(0, 0));
                _typeFilterResetScroll = false;
            }
            using (paper.Column("rows").PositionType(PositionType.SelfDirected).Position(1, 10)
                .Size(width - 2, Math.Max(0, height - 20)).Enter())
                Origami.ScrollView(paper, _typeFilterScrollId!, width - 2, Math.Max(0, height - 20))
                    .SmoothScroll(false).Body(_drawTypeFilterRows ??= DrawTypeFilterRows);
        }
    }

    private void DrawTypeFilterRows()
    {
        var paper = _typeFilterPaper!;
        uint checks = TypeFilterChecks;
        for (int i = 0; i < TypeFilterGroups.Length; i++)
        {
            using (paper.Row(TypeFilterGroups[i].Label).Width(UnitValue.Stretch()).Height(16)
                .Padding(5, 4, 0, 0).RowBetween(5).IsNotFocusable()
                .Hovered.BackgroundColor(Color.FromArgb(64, 96, 150)).End()
                .OnPress(_chooseTypeFilter![i]).Enter())
            {
                var check = paper.Box("check").Size(10, 16).IsNotInteractable();
                if ((checks & (1u << i)) != 0) check.Icon(paper, EditorIcons.Check_I, Color.FromArgb(200, 200, 200), size: 8);
                paper.Box("label").Size(UnitValue.Stretch(), 16).Text(TypeFilterGroups[i].Label, EditorTheme.DefaultFont)
                    .FontSize(12).TextColor(Color.FromArgb(200, 200, 200))
                    .Alignment(TextAlignment.MiddleLeft).IsNotInteractable();
            }
        }
    }
}
