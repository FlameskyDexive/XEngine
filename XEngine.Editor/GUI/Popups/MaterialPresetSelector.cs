using System;
using System.Collections.Generic;
using System.IO;
using XEngine.Editor.Core;
using XEngine.Editor.Inspector;
using XEngine.Editor.Presets;
using XEngine.Editor.Projects;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.Popups;

/// <summary>Material header's SearchPicker. Candidate snapshots are rebuilt only on invalidation.</summary>
internal static class MaterialPresetSelector
{
    private sealed record Candidate(Guid Guid, string Name, string Path)
    {
        internal string SortId { get; } = Guid.ToString("N");
    }
    private static CustomDrawModal? _modal;
    private static MaterialPresetSelection? _selection;
    private static WeakReference<EditorAssetBackend>? _backend;
    private static readonly List<Candidate> _candidates = new();
    private static readonly List<int> _visible = new();
    private static string _search = "", _filtered = "", _error = "";
    private static bool _dirty, _presetsOnly, _saving, _focusSearch, _skipInput;
    private static int _selected = -2;
    private static int _revealRow = -1;
    private static MaterialPresetView _view = new();
    private static MaterialPresetTable _table = new();
    private static MaterialPresetSort _sort = new();
    private static MaterialPresetColumnMove _move = new();
    private static bool _resultsFocused, _sliderFocused;
    private static readonly PaperKey[] NavigationKeys = [PaperKey.Down, PaperKey.Up, PaperKey.PageDown, PaperKey.PageUp, PaperKey.Home, PaperKey.End, PaperKey.Left, PaperKey.Right];
    // Resolved from the installed Search USS and its authenticated dark palette.
    private static readonly Color Highlight = Color.FromArgb(44, 93, 135);
    private static readonly Color HighlightHover = Color.FromArgb(15, 255, 255, 255);
    private static readonly Color ButtonHover = Color.FromArgb(103, 103, 103);
    internal static int CandidateScanCount { get; private set; }

    internal static bool IsOpen
    {
        get { if (_modal != null && !Modal.Contains(_modal)) Close(cancel: true); return _modal != null; }
    }

    internal static bool Open(Paper paper, Material material, AssetEntry entry, Func<bool>? owner)
    {
        _ = IsOpen; // Release a session removed by Modal.PopAll before opening another.
        if (Modal.IsOpen) return false;
        var selection = MaterialPresetSelection.Open(material, entry, owner); if (selection == null) return false;
        _selection = selection; _backend = new(EditorAssetBackend.Instance!);
        _view = new(); _table = new(); _sort = new(); _move = new(); _resultsFocused = _sliderFocused = false;
        _search = _filtered = _error = ""; _presetsOnly = false; _selected = -2; _dirty = _focusSearch = _skipInput = true;
        var db = EditorAssetBackend.Instance!;
        db.OnAssetsImported += Invalidate; db.OnAssetsDeleted += Invalidate; db.OnAssetMoved += Moved;
        _modal = new CustomDrawModal(static (p, layer, _) => Draw(p, layer))
        {
            CloseOnBackdrop = true, CloseOnEscape = false, BackdropAlpha = 0,
            OnDismissed = reason => Close(cancel: reason == ModalDismissReason.Escape || _selected == -2)
        };
        Modal.Push(_modal, paper); Refresh(); return true;
    }

    private static void Invalidate(string[] paths)
    {
        for (int i = 0; i < paths.Length; i++)
            if (paths[i].EndsWith(".preset", StringComparison.OrdinalIgnoreCase)) { _dirty = true; break; }
    }
    private static void Moved(string from, string to) => Invalidate([from, to]);

    [OnAssemblyUnload]
    internal static void ClearForReload() => Close(cancel: true);

    internal static void Close(bool cancel = false)
    {
        _move.Abort();
        var selection = _selection; _selection = null;
        if (_saving) { _saving = false; FileDialog.Close(); }
        if (_modal != null) Modal.Remove(_modal); _modal = null;
        if (_backend != null && _backend.TryGetTarget(out var db))
        { db.OnAssetsImported -= Invalidate; db.OnAssetsDeleted -= Invalidate; db.OnAssetMoved -= Moved; }
        _backend = null; _candidates.Clear(); _visible.Clear();
        _search = _filtered = _error = ""; _selected = -2;
        selection?.Finish(cancel);
    }

    private static bool Current => _selection?.IsCurrent == true && _backend != null
        && _backend.TryGetTarget(out var db) && ReferenceEquals(db, EditorAssetBackend.Instance);

    private static void Refresh()
    {
        if (!_dirty || !Current) return;
        Guid selectedGuid = _selected >= 0 && _selected < _candidates.Count ? _candidates[_selected].Guid : Guid.Empty;
        _dirty = false; _candidates.Clear(); CandidateScanCount++;
        foreach (var (entry, preset) in PresetUtility.FindPresets(typeof(Material)))
            _candidates.Add(new(entry.Guid, Path.GetFileNameWithoutExtension(entry.Path), entry.Path));
        _candidates.Sort(static (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path));
        if (selectedGuid != Guid.Empty)
        {
            _selected = -2;
            for (int i = 0; i < _candidates.Count; i++) if (_candidates[i].Guid == selectedGuid) { _selected = i; break; }
        }
        Filter();
    }

    private static void Filter()
    {
        _filtered = _search; _visible.Clear();
        _revealRow = 0;
        if (!_presetsOnly && (string.IsNullOrEmpty(_search) || "None".Contains(_search, StringComparison.OrdinalIgnoreCase))) _visible.Add(-1);
        if (string.IsNullOrEmpty(_search) || "Create New Material Preset".Contains(_search, StringComparison.OrdinalIgnoreCase)) _visible.Add(-3);
        for (int i = 0; i < _candidates.Count; i++)
            if (_candidates[i].Name.Contains(_search, StringComparison.OrdinalIgnoreCase)
                || _candidates[i].Path.Contains(_search, StringComparison.OrdinalIgnoreCase)) _visible.Add(i);
        ApplySort();
    }

    private static void ApplySort()
    {
        if (_sort.Active) _visible.Sort(CompareVisible);
    }

    private static int CompareVisible(int a, int b)
    {
        if (a == b) return 0;
        if (a == -1 || b == -1) return a == -1 ? -1 : 1; // None is a CustomAction; Create is not.
        for (int i = 0; i < _sort.Count; i++)
        {
            var column = _sort[i];
            string? first = column.Index == 0 ? a == -3 ? "<b>Create New Material Preset...</b>" : _candidates[a].Name : a == -3 ? null : _candidates[a].Path;
            string? second = column.Index == 0 ? b == -3 ? "<b>Create New Material Preset...</b>" : _candidates[b].Name : b == -3 ? null : _candidates[b].Path;
            int result = MaterialPresetSort.CompareValue(first, second, column.Descending);
            if (result != 0) return result;
        }
        // The fixed Create provider precedes ordinary assets in the base/tie route.
        // Whole Preset assets use the engine's stable GUID identity, not their filename.
        if (a == -3 || b == -3) return a == -3 ? -1 : 1;
        return StringComparer.Ordinal.Compare(_candidates[a].SortId, _candidates[b].SortId);
    }

    private static void Track(int index)
    {
        if (!Current) { Close(); return; }
        Preset? preset = null;
        if (index >= 0)
        {
            if (index >= _candidates.Count) return;
            var candidate = _candidates[index]; var db = EditorAssetBackend.Instance!;
            if (db.GetEntry(candidate.Guid) is not { MainAssetType: { } type } entry || type != typeof(Preset)
                || entry.Path != candidate.Path || AssetDatabase.Get(candidate.Guid) is not Preset loaded
                || loaded.ResolveTargetType() != typeof(Material)) { _dirty = true; return; }
            preset = loaded;
        }
        if (_selection!.Select(preset)) { _selected = index; _error = ""; }
        else _error = "Material changed or cannot be edited. Reselect the material.";
    }

    private static void Accept(Paper paper)
    {
        if (!Current) { Close(); return; }
        if (_selected == -3)
        {
            var selection = _selection!;
            string folder = AssetCreateMenu.GetAbsoluteFolder(AssetCreateMenu.GetCurrentFolder());
            // Keep the selector beneath the save dialog, so cancel returns to the same picker.
            _saving = true;
            FileDialog.Open(FileDialogMode.Save, path =>
            {
                _saving = false;
                if (!ReferenceEquals(selection, _selection) || !Current || path == null) return;
                Guid created = selection.Create(path);
                if (created == Guid.Empty) { _error = "Save a writable .preset inside this project's Assets folder."; return; }
                _dirty = true; Refresh();
                for (int i = 0; i < _candidates.Count; i++) if (_candidates[i].Guid == created) { _selected = i; break; }
            }, folder, ["*.preset"], ["Material Preset"], EditorApplication.FileDialogConfig, paper, "Material.preset");
        }
        else Close(cancel: _selected == -2);
    }

    private static void Draw(Paper paper, int layer)
    {
        if (!IsOpen) return;
        if (!Current) { Close(); return; }
        if (_move.Active && (_view.Mode != MaterialPresetViewMode.Table || !Modal.IsTopmost(_modal!, paper)
            || !paper.IsPointerDown(PaperMouseBtn.Left) && !paper.IsPointerReleased(PaperMouseBtn.Left))) _move.Abort();
        bool cancelMove = _move.Moving && paper.IsKeyPressed(PaperKey.Escape);
        if (cancelMove) _move.Cancel();
        Refresh(); if (_filtered != _search) Filter();
        var font = EditorTheme.DefaultFont; if (font == null) return;
        float width = MathF.Min(322, MathF.Max(1, paper.Width - 16));
        float height = MathF.Min(580, MathF.Max(1, paper.Height - 16));
        using (paper.Column("mat_preset_picker").PositionType(PositionType.SelfDirected)
            .Position((paper.Width - width) * .5f, (paper.Height - height) * .5f).Size(width, height)
            .BackgroundColor(Color.FromArgb(56, 56, 56)).BorderColor(Color.FromArgb(28, 28, 28)).BorderWidth(1)
            .Layer(layer).StopEventPropagation().Enter())
        {
            using (paper.Row("mat_preset_header").Height(28).Padding(8, 5, 0, 0).Enter())
            {
                paper.Box("mat_preset_title").Width(UnitValue.Stretch()).Height(28).IsNotInteractable()
                    .Text("Select Preset...", font).FontSize(EditorTheme.FontSize).TextColor(EditorTheme.Ink500).Alignment(TextAlignment.MiddleLeft);
                paper.Box("mat_preset_close").Size(22, 24).Text(EditorIcons.Xmark, font).FontSize(EditorTheme.FontSize)
                    .TextColor(EditorTheme.Ink500).Alignment(TextAlignment.MiddleCenter)
                    .Hovered.BackgroundColor(Color.FromArgb(90, 90, 90)).End()
                    .OnClick(_ => { if (Modal.IsTopmost(_modal!, paper)) Close(cancel: _selected == -2); });
            }
            using (paper.Row("mat_preset_search_row").Height(36).Padding(5, 5, 5, 5).Enter())
                Origami.SearchField(paper, "mat_preset_search", _search, value => _search = value, "Search Preset")
                    .Toolbar(26, 12).FocusOnShow(_focusSearch).Show();
            _focusSearch = false;
            using (paper.Row("mat_preset_tabs").Height(28).BackgroundColor(Color.FromArgb(48, 48, 48)).Enter())
            {
                Tab(paper, "mat_preset_all", $"All {_candidates.Count + 2}", false);
                Tab(paper, "mat_preset_presets", $"Presets {_candidates.Count + 1}", true);
            }
            DrawResults(paper, width - 2, MathF.Max(1, height - 134));
            string detail = _error.Length > 0 ? _error : _selected >= 0 && _selected < _candidates.Count ? _candidates[_selected].Path : "";
            paper.Box("mat_preset_detail").Height(21).Width(UnitValue.Stretch()).ChildLeft(5).Clip().IsNotInteractable()
                .Text(detail, font).FontSize(EditorTheme.FontSizeSmall).TextColor(_error.Length > 0 ? EditorTheme.Red300 : EditorTheme.Ink400)
                .Alignment(TextAlignment.MiddleLeft);
            DrawFooter(paper);
        }
        if (_skipInput) { _skipInput = false; return; }
        if (_modal == null || !Modal.IsTopmost(_modal, paper)) return;
        if (cancelMove) return;
        if (paper.IsKeyPressed(PaperKey.Escape))
        { if (_search.Length > 0) { _search = ""; Filter(); } else Close(cancel: true); }
        else if (paper.IsKeyPressed(PaperKey.Enter) || paper.IsKeyPressed(PaperKey.KeypadEnter)) Accept(paper);
        else if (paper.IsKeyPressed(PaperKey.Tab)) { _presetsOnly = !_presetsOnly; Filter(); }
        else if (!_sliderFocused)
        {
            for (int i = 0; i < NavigationKeys.Length; i++)
            {
                if (!paper.IsKeyPressedOrRepeating(NavigationKeys[i])) continue;
                int row = _visible.IndexOf(_selected);
                int target = _view.Navigate(NavigationKeys[i], row, _visible.Count, width - 2,
                    MathF.Max(1, height - 134 - (_view.Mode == MaterialPresetViewMode.Table ? 22 : 0)), _resultsFocused);
                if (target >= 0) { _revealRow = target; if (target != row) Track(_visible[target]); }
                break;
            }
        }
    }

    private static void RevealSelection() => _revealRow = Math.Max(0, _visible.IndexOf(_selected));

    private static void DrawFooter(Paper paper)
    {
        using (paper.Row("mat_preset_footer").Height(21).Padding(4, 4, 1, 0)
            .BackgroundColor(Color.FromArgb(60, 60, 60)).OnPostLayout((handle, rect) => paper.DrawVersioned(ref handle, "material.preset.footer", 0, 0, null, null, static (canvas, r) =>
                canvas.RectFilled((float)r.Min.X, (float)r.Min.Y, (float)r.Size.X, 1, XEngine.Vector.Color32.FromArgb(255, 35, 35, 35)))).Enter())
        {
            paper.Box("mat_preset_status_space").Width(UnitValue.Stretch()).Height(20).IsNotInteractable();
            using (paper.Row("mat_preset_size_host").Width(96).Height(20).Enter())
            {
                _sliderFocused = paper.IsParentFocusWithin;
                if (_view.HasSlider)
                    Origami.Slider(paper, "mat_preset_size", _view.Size, value => { if (_view.SetSize(value)) RevealSelection(); }, 1f, 128f)
                        .Small().Height(20).ThumbSize(8).TrackThickness(2).ShowValue(false).ShowTooltip(false).Show();
            }
            ViewButton(paper, MaterialPresetViewMode.List, "List View");
            ViewButton(paper, MaterialPresetViewMode.Grid, "Grid View");
            ViewButton(paper, MaterialPresetViewMode.Table, "Table View");
        }
    }

    private static void ViewButton(Paper paper, MaterialPresetViewMode mode, string tooltip)
    {
        var (icon, tint) = EditorPresetPickerIcons.View(mode, paper.DisplayFramebufferScale.X);
        paper.Box("mat_preset_view_" + mode).Size(18, 18).Margin(0, 2, 1, 1).Icon(paper, icon, tint, size: 16)
            .BackgroundColor(_view.Mode == mode ? ButtonHover : Color.Transparent)
            .Hovered.BackgroundColor(ButtonHover).End()
            .OnHover(e => TooltipSystem.Hover(e.Source, new TooltipContent { Text = tooltip }))
            .OnClick(e => { if (e.Button == PaperMouseBtn.Left && Modal.IsTopmost(_modal!, paper) && _view.Switch(mode)) RevealSelection(); });
    }

    private static void DrawResults(Paper paper, float width, float height)
    {
        bool table = _view.Mode == MaterialPresetViewMode.Table;
        float contentWidth = table ? MathF.Max(width, _table.Width) : width;
        float headerHeight = table ? 22 : 0;
        var results = Origami.ScrollView(paper, "mat_preset_results", width, height)
            .ContentHeight(_view.ContentHeight(_visible.Count, width) + headerHeight)
            .Horizontal(table).ContentWidth(contentWidth);
        if (_revealRow >= 0)
        {
            var range = _view.Range(_revealRow, width);
            results.SmoothScroll(false).RevealVerticalRange(range.Top, range.Height + headerHeight); _revealRow = -1;
        }
        results.Body(viewport =>
        {
            using (paper.Column("mat_preset_items").Width(contentWidth).Height(_view.ContentHeight(_visible.Count, width) + headerHeight).TabIndex(0).Enter())
            {
                _resultsFocused = paper.IsParentFocusWithin;
                var focus = paper.CurrentParent;
                int columns = _view.Columns(width);
                float rowHeight = _view.Range(0, width).Height;
                int rows = (_visible.Count + columns - 1) / columns;
                int first = Math.Clamp((int)(viewport.ScrollY / rowHeight) - 1, 0, rows);
                int end = Math.Min(rows, (int)MathF.Ceiling((viewport.ScrollY + viewport.Height) / rowHeight) + 1);
                if (table) paper.Box("mat_preset_header_spacer").Height(headerHeight).IsNotInteractable();
                if (first > 0) paper.Box("mat_preset_spacer_top").Height(first * rowHeight).IsNotInteractable();
                for (int row = first; row < end; row++)
                {
                    using (paper.Row("mat_preset_result_row_" + row).Height(rowHeight).Width(contentWidth).Enter())
                        for (int column = 0; column < columns && row * columns + column < _visible.Count; column++)
                            DrawItem(paper, _visible[row * columns + column], row, contentWidth, () => paper.SetFocus(focus));
                }
                if (end < rows) paper.Box("mat_preset_spacer_bottom").Height((rows - end) * rowHeight).IsNotInteractable();
                if (table)
                {
                    // Share horizontal scrolling with the cells, but pin the header vertically.
                    using (paper.Row("mat_preset_table_header").PositionType(PositionType.SelfDirected).Position(0, viewport.ScrollY)
                        .Size(contentWidth, headerHeight).Clip().BackgroundColor(Color.FromArgb(64, 64, 64)).Enter())
                    {
                        for (int display = 0; display < 2; display++)
                        {
                            int column = _table.ColumnAt(display);
                            ColumnHeader(paper, column, column == 0 ? "mat_preset_label_header" : "mat_preset_description_header",
                                column == 0 ? "Label" : "Description", _table.GetWidth(column));
                        }
                        float boundary = 0;
                        for (int display = 0; display < 2; display++)
                        {
                            int column = _table.ColumnAt(display); boundary += _table.GetWidth(column);
                            ColumnResize(paper, column, boundary, width);
                        }
                    }
                    if (_move.Moving)
                    {
                        paper.Box("mat_preset_move_preview").PositionType(PositionType.SelfDirected).Position(_move.GhostLeft, viewport.ScrollY)
                            .Size(_table.GetWidth(_move.Column), headerHeight).IsNotInteractable().BackgroundColor(Color.Transparent)
                            .BorderColor(Highlight).BorderWidth(2);
                        paper.Box("mat_preset_move_location").PositionType(PositionType.SelfDirected).Position(_move.InsertX - 1, viewport.ScrollY)
                            .Size(2, height).IsNotInteractable().BackgroundColor(Highlight);
                    }
                }
            }
        });
    }

    private static void DrawItem(Paper paper, int index, int row, float width, Action focus)
    {
        string id = "mat_preset_result_" + index;
        string label = index == -1 ? "None" : index == -3 ? "Create New Material Preset..." : _candidates[index].Name;
        string description = index < 0 ? "" : _candidates[index].Path;
        bool grid = _view.Mode == MaterialPresetViewMode.Grid, table = _view.Mode == MaterialPresetViewMode.Table;
        float height = _view.Range(0, width).Height;
        using (paper.Column(id).Width(grid ? _view.Size : width).Height(height).Padding(grid ? 8 : 0).Clip()
            .BackgroundColor(_selected == index ? Highlight : table && row % 2 == 1 ? Color.FromArgb(51, 51, 51) : Color.Transparent)
            .Hovered.BackgroundColor(_selected == index ? Highlight : grid ? Color.Transparent : HighlightHover).End()
            .OnClick(e => { if (e.Button == PaperMouseBtn.Left && Modal.IsTopmost(_modal!, paper)) { focus(); Track(index); } })
            .OnDoubleClick(e => { if (e.Button == PaperMouseBtn.Left && Modal.IsTopmost(_modal!, paper)) { Track(index); Accept(paper); } }).Enter())
        {
            if (_view.Compact)
            {
                using (paper.Row(id + "_body").Width(width).Height(height).Padding(4, 2, 0, 0).IsNotInteractable().Enter())
                {
                    Thumbnail(paper, id, index, 16, height, 16);
                    Cell(paper, id + "_label", label, UnitValue.Stretch(), height, 12);
                }
            }
            else if (table)
            {
                using (paper.Row(id + "_cells").Height(height).Width(width).IsNotInteractable().Enter())
                {
                    for (int display = 0; display < 2; display++)
                    {
                        if (_table.ColumnAt(display) == 0)
                        {
                            using (paper.Row(id + "_name").Width(_table.LabelWidth).Height(height).Padding(4, 2, 0, 0).IsNotInteractable().Enter())
                            {
                                Thumbnail(paper, id, index, 16, height, 16);
                                Cell(paper, id + "_label", label, UnitValue.Stretch(), height, 12);
                            }
                        }
                        else Cell(paper, id + "_description", description, _table.DescriptionWidth, height, 11);
                    }
                }
            }
            else if (grid)
            {
                bool hovered = paper.IsParentHovered;
                Thumbnail(paper, id, index, _view.Size - 16, _view.Size - 16, _view.Size - 18, hovered);
                paper.Box(id + "_label").Width(UnitValue.Stretch()).Height(23).Padding(5).Clip().IsNotInteractable()
                    .BackgroundColor(hovered ? HighlightHover : Color.Transparent)
                    .Text(label, EditorTheme.DefaultFont!).TextTruncate().FontSize(EditorTheme.FontSizeSmall).TextColor(hovered ? Color.White : EditorTheme.Ink500).Alignment(TextAlignment.MiddleCenter);
            }
            else
            {
                using (paper.Row(id + "_body").Height(height).Width(width).Padding(4, 2, 0, 0).IsNotInteractable().Enter())
                {
                    Thumbnail(paper, id, index, 32, height, 32);
                    using (paper.Column(id + "_text").Width(UnitValue.Stretch()).Height(height).IsNotInteractable().Enter())
                    {
                        Cell(paper, id + "_label", label, UnitValue.Stretch(), 20, EditorTheme.FontSize);
                        Cell(paper, id + "_description", description, UnitValue.Stretch(), 20, EditorTheme.FontSizeSmall);
                    }
                }
            }
        }
    }

    private static void Cell(Paper paper, string id, string text, UnitValue width, float height, float size)
        => paper.Box(id).Width(width).Height(height).ChildLeft(4).Clip().IsNotInteractable()
            .Text(text, EditorTheme.DefaultFont!).TextTruncate().FontSize(size).TextColor(EditorTheme.Ink500).Alignment(TextAlignment.MiddleLeft);

    private static void ColumnResize(Paper paper, int column, float boundary, float viewportWidth)
    {
        paper.Box("mat_preset_resize_" + column).PositionType(PositionType.SelfDirected).Position(boundary - 2.5f, 0).Size(5, 22)
            .IsNotFocusable().StopEventPropagation().Cursor(PaperCursor.ResizeHorizontal).CursorDragging(PaperCursor.ResizeHorizontal)
            .Hovered.BackgroundColor(ButtonHover).End().OnClick(e => e.StopPropagation())
            .OnDragStart(e =>
            {
                _table.BeginResize(column);
                _table.DragResize(e.TotalDelta.X, viewportWidth); e.StopPropagation();
            })
            .OnDragging(e => { _table.DragResize(e.TotalDelta.X, viewportWidth); e.StopPropagation(); })
            .OnDragEnd(e => { _table.EndResize(); e.StopPropagation(); });
    }

    private static void ColumnHeader(Paper paper, int column, string id, string title, float width)
    {
        int order = _sort.Order(column);
        bool multiple = _sort.Count > 1;
        float indicatorWidth = order < 0 ? 0 : multiple ? 22 : 12;
        using (paper.Row("mat_preset_sort_" + column).Width(width).Height(22).Clip().IsNotFocusable().StopEventPropagation()
            .OnClick(e => e.StopPropagation())
            .OnPress(e =>
            {
                e.StopPropagation();
                if (e.Button == PaperMouseBtn.Left && CanUseHeader(paper)) _move.Begin(_table, column, _table.GetLeft(column) + e.RelativePosition.X);
            })
            .OnDragging(e =>
            {
                e.StopPropagation();
                if (CanUseHeader(paper)) _move.Move(_table, _table.GetLeft(column) + e.RelativePosition.X);
                else _move.Abort();
            })
            .OnDragEnd(e => e.StopPropagation())
            .OnRelease(e =>
            {
                e.StopPropagation();
                if (e.Button != PaperMouseBtn.Left || !CanUseHeader(paper)) { _move.Abort(); return; }
                _move.End(_table, out bool click);
                if (click && paper.HoveredElementId == e.Source.Data.ID) SortColumn(paper, column);
            }).Enter())
        {
            paper.Box(id).Width(width).Height(22).Padding(2, indicatorWidth + 2, 0, 0).Clip().IsNotInteractable()
                .Text(title, EditorTheme.DefaultFont!).TextTruncate().FontSize(EditorTheme.FontSize).TextColor(EditorTheme.Ink500).Alignment(TextAlignment.MiddleLeft);
            if (order < 0) return;
            var (icon, tint) = EditorPresetPickerIcons.Sort(_sort[order].Descending, paper.DisplayFramebufferScale.X);
            paper.Box(id + "_arrow").PositionType(PositionType.SelfDirected).Position(width - indicatorWidth, 5).Size(12, 12)
                .IsNotInteractable().Icon(paper, icon, tint, size: 12);
            if (multiple)
                paper.Box(id + "_order").PositionType(PositionType.SelfDirected).Position(width - 10, 0).Size(10, 22)
                    .IsNotInteractable().Text(order == 0 ? "1" : "2", EditorTheme.DefaultFont!).FontSize(8)
                    .TextColor(Color.FromArgb(178, EditorTheme.Ink500)).Alignment(TextAlignment.MiddleCenter);
        }
    }

    private static bool CanUseHeader(Paper paper) => Current && _modal != null && Modal.IsTopmost(_modal, paper);

    private static void SortColumn(Paper paper, int column)
    {
        bool ctrl = paper.IsKeyDown(PaperKey.LeftControl) || paper.IsKeyDown(PaperKey.RightControl);
        bool shift = paper.IsKeyDown(PaperKey.LeftShift) || paper.IsKeyDown(PaperKey.RightShift);
        bool alt = paper.IsKeyDown(PaperKey.LeftAlt) || paper.IsKeyDown(PaperKey.RightAlt);
        bool command = paper.IsKeyDown(PaperKey.LeftSuper) || paper.IsKeyDown(PaperKey.RightSuper);
        bool actionOnly = !shift && !alt && (OperatingSystem.IsMacOS() ? command && !ctrl : ctrl && !command);
        _sort.Click(column, shift && !ctrl && !alt && !command, actionOnly);
        ApplySort(); RevealSelection();
    }

    private static void Thumbnail(Paper paper, string id, int index, float width, float height, float iconSize, bool? gridHovered = null)
    {
        // There is no Preset thumbnail provider yet. Keep its actual icon instead of
        // repeatedly queueing unsupported generation, or borrowing the owner's material sphere.
        var (icon, tint) = EditorPresetPickerIcons.Item(index, paper.DisplayFramebufferScale.X);
        var box = paper.Box(id + "_thumbnail").Size(width, height).IsNotInteractable().Icon(paper, icon, tint, size: iconSize);
        if (gridHovered.HasValue) box.BorderWidth(1).BorderColor(gridHovered.Value ? HighlightHover : Color.Transparent);
    }

    private static void Tab(Paper paper, string id, string label, bool presets)
    {
        using (paper.Column(id).Width(UnitValue.Stretch()).Height(28)
            .OnClick(_ => { _presetsOnly = presets; Filter(); }).Enter())
        {
            paper.Box(id + "_label").Width(UnitValue.Stretch()).Height(26).IsNotInteractable()
                .Text(label, EditorTheme.DefaultFont!).FontSize(EditorTheme.FontSize).TextColor(EditorTheme.Ink500).Alignment(TextAlignment.MiddleCenter);
            paper.Box(id + "_line").Width(UnitValue.Stretch()).Height(2).IsNotInteractable()
                .BackgroundColor(_presetsOnly == presets ? Color.FromArgb(58, 121, 187) : Color.Transparent);
        }
    }
}
