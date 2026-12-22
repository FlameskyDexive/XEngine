// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;

using Color = System.Drawing.Color;

namespace XEngine.OrigamiUI;

/// <summary>
/// Fluent builder for an Origami single-select dropdown. Construct via
/// <see cref="Origami.Dropdown{T}(Paper,string,T,Action{T},IReadOnlyList{T})"/> and call
/// <see cref="Show"/> to render.
/// </summary>
/// <remarks>
/// <para>Controlled widget: the caller owns the value and passes a setter; Origami never
/// stores the selection. Click-outside, Escape and clicking an item all close the popover.
/// Up / Down move the keyboard cursor; Enter activates it.</para>
/// <para>Search, pagination, scrolling, custom rows and custom triggers are all opt-in.
/// The defaults render a tidy box with a chevron and a flat scrollable list.</para>
/// </remarks>
public sealed class DropdownBuilder<T>
{
    private readonly Paper _paper;
    private readonly string _id;
    private readonly OrigamiTheme _theme;
    private readonly IReadOnlyList<T> _items;
    private readonly T _value;
    private readonly Action<T> _setter;

    private OrigamiVariant _variant = OrigamiVariant.Default;
    private bool _disabled;
    private bool _readOnly;
    private bool _explicitHeight;
    private Func<T, string>? _display;
    private string? _triggerTextOverride;
    private Func<T, string>? _icon;
    private Func<T, string>? _secondary;
    private Func<T, bool>? _isEnabled;
    private Func<T, bool>? _separatorBefore;
    private Action<T, DropdownItemContext>? _itemRender;
    private Action<DropdownTriggerContext>? _customTrigger;
    private IEqualityComparer<T> _comparer = EqualityComparer<T>.Default;

    private bool _searchable;
    private string _searchPlaceholder = "Search...";
    private Func<T, string, bool>? _searchFilter;
    private int _pageSize;
    private float _maxHeight = 320f;
    private float? _popoverWidth;
    private string _placeholder = "Select...";
    private string _emptyText = "No results";
    private float _itemHeight = 24f;
    private bool _explicitItemHeight;
    private OrigamiPopupListStyle? _listStyleOverride;
    private UnitValue _width = UnitValue.Stretch();
    private float _height = 24f;
    private string? _prefixLabel;
    private bool _hideChevron;

    internal DropdownBuilder(Paper paper, string id, T value, Action<T> setter,
        IReadOnlyList<T> items, OrigamiTheme theme)
    {
        _paper = paper ?? throw new ArgumentNullException(nameof(paper));
        _id = id ?? throw new ArgumentNullException(nameof(id));
        _setter = setter ?? throw new ArgumentNullException(nameof(setter));
        _items = items ?? throw new ArgumentNullException(nameof(items));
        _theme = theme ?? throw new ArgumentNullException(nameof(theme));
        _value = value;
        _height = _theme.Metrics.RowHeight;
    }

    // ── Variant ────────────────────────────────────────────────────────

    public DropdownBuilder<T> Variant(OrigamiVariant variant) { _variant = variant; return this; }
    public DropdownBuilder<T> Primary() => Variant(OrigamiVariant.Primary);
    public DropdownBuilder<T> Success() => Variant(OrigamiVariant.Success);
    public DropdownBuilder<T> Warning() => Variant(OrigamiVariant.Warning);
    public DropdownBuilder<T> Danger() => Variant(OrigamiVariant.Danger);
    public DropdownBuilder<T> Info() => Variant(OrigamiVariant.Info);
    public DropdownBuilder<T> Subtle() => Variant(OrigamiVariant.Subtle);
    public DropdownBuilder<T> Disabled(bool disabled = true) { _disabled = disabled; return this; }
    public DropdownBuilder<T> ReadOnly(bool readOnly = true) { _readOnly = readOnly; return this; }

    // ── Sizing ─────────────────────────────────────────────────────────

    /// <summary>Trigger width (default <see cref="UnitValue.Stretch()"/>).</summary>
    public DropdownBuilder<T> Width(UnitValue width) { _width = width; return this; }
    /// <summary>Trigger height in pixels (default 24).</summary>
    public DropdownBuilder<T> Height(float height) { _height = MathF.Max(16, height); _explicitHeight = true; return this; }
    /// <summary>Per-row height, overriding the optional list profile (standalone default 24).</summary>
    public DropdownBuilder<T> ItemHeight(float h) { _itemHeight = MathF.Max(16, h); _explicitItemHeight = true; return this; }
    /// <summary>Maximum popover height — the list scrolls if it would exceed this.</summary>
    public DropdownBuilder<T> MaxHeight(float h) { _maxHeight = MathF.Max(64, h); return this; }
    /// <summary>Override popover width — by default the popover matches the trigger.</summary>
    public DropdownBuilder<T> PopoverWidth(float w) { _popoverWidth = MathF.Max(80, w); return this; }
    /// <summary>Override this dropdown's open-list presentation without changing its theme.</summary>
    public DropdownBuilder<T> PopupListStyle(OrigamiPopupListStyle style) { _listStyleOverride = style; return this; }

    // ── Item rendering ─────────────────────────────────────────────────

    /// <summary>How to render an item as a string for the trigger and default row label. Defaults to <c>ToString()</c>.</summary>
    public DropdownBuilder<T> Display(Func<T, string> display) { _display = display; return this; }
    /// <summary>Override only the closed trigger text; popover rows still use <see cref="Display"/>.</summary>
    public DropdownBuilder<T> TriggerText(string text) { _triggerTextOverride = text ?? string.Empty; return this; }
    /// <summary>Optional leading glyph for each row.</summary>
    public DropdownBuilder<T> Icon(Func<T, string> icon) { _icon = icon; return this; }
    /// <summary>Optional trailing muted text for each row.</summary>
    public DropdownBuilder<T> Secondary(Func<T, string> secondary) { _secondary = secondary; return this; }
    /// <summary>Per-item enable predicate. Disabled items are dimmed and not selectable.</summary>
    public DropdownBuilder<T> IsItemEnabled(Func<T, bool> isEnabled) { _isEnabled = isEnabled; return this; }
    /// <summary>Add a noninteractive 8px divider before matching items. Keyboard indices still refer to items.</summary>
    public DropdownBuilder<T> SeparatorBefore(Func<T, bool> predicate) { _separatorBefore = predicate; return this; }
    /// <summary>Replace the entire row body. The row's click handling is still owned by Origami.</summary>
    public DropdownBuilder<T> ItemRender(Action<T, DropdownItemContext> render) { _itemRender = render; return this; }
    /// <summary>Replace the trigger contents. Origami still owns the trigger box (background, click).</summary>
    public DropdownBuilder<T> CustomTrigger(Action<DropdownTriggerContext> render) { _customTrigger = render; return this; }
    /// <summary>Override the equality used to mark which item is currently selected.</summary>
    public DropdownBuilder<T> Comparer(IEqualityComparer<T> comparer)
    {
        _comparer = comparer ?? EqualityComparer<T>.Default;
        return this;
    }

    // ── Behaviour ──────────────────────────────────────────────────────

    /// <summary>Enable the search bar at the top of the popover.</summary>
    public DropdownBuilder<T> Searchable(string placeholder = "Search...")
    {
        _searchable = true;
        _searchPlaceholder = placeholder ?? "Search...";
        return this;
    }

    /// <summary>Custom search predicate. <c>(item, searchText) => bool</c>. Defaults to case-insensitive substring on the display string.</summary>
    public DropdownBuilder<T> SearchFilter(Func<T, string, bool> filter) { _searchFilter = filter; return this; }

    /// <summary>Enable pagination with the given page size. Pagination and scroll work together: scroll within a page if the page is taller than <see cref="MaxHeight"/>.</summary>
    public DropdownBuilder<T> PageSize(int pageSize) { _pageSize = Math.Max(0, pageSize); return this; }

    /// <summary>Trigger placeholder when the current value isn't in the items list.</summary>
    public DropdownBuilder<T> Placeholder(string text) { _placeholder = text ?? string.Empty; return this; }

    /// <summary>Text shown inside the popover when filtering returns no items.</summary>
    public DropdownBuilder<T> EmptyText(string text) { _emptyText = text ?? string.Empty; return this; }

    /// <summary>Hide the trailing chevron.</summary>
    public DropdownBuilder<T> NoChevron(bool hide = true) { _hideChevron = hide; return this; }

    /// <summary>
    /// Inspector "Tag / Layer" style: a muted <paramref name="label"/> on the left, the value pushed
    /// to the right, and no chevron (the whole row is still the click target). Matches Nebula's <c>.sel</c>.
    /// </summary>
    public DropdownBuilder<T> Inline(string label)
    {
        _prefixLabel = label; _hideChevron = true; return this;
    }

    // ── Terminator ─────────────────────────────────────────────────────

    /// <summary>Render the dropdown.</summary>
    public void Show()
    {
        bool editable = !_disabled && !_readOnly && !Origami.IsReadOnly;
        float height = PopupFieldInternal.ResolveHeight(_theme, _height, _explicitHeight);
        var ramp = _theme.Get(_variant);
        var ink = _theme.Ink;
        var font = _theme.Font;
        var icons = _theme.Icons;
        var disp = _display ?? (t => t?.ToString() ?? string.Empty);

        // Resolve current selection presentation.
        int selectedIdx = -1;
        for (int i = 0; i < _items.Count; i++)
        {
            if (_comparer.Equals(_items[i], _value)) { selectedIdx = i; break; }
        }
        bool isEmpty = selectedIdx < 0;
        string triggerText = _triggerTextOverride ?? (isEmpty ? _placeholder : disp(_items[selectedIdx]));

        ElementHandle trigHandle = default;
        PopupEditPermission permission = default;

        bool subtle = _variant == OrigamiVariant.Subtle;
        Color trigBg = subtle ? Color.Transparent : _theme.Field;
        Color trigBorder = subtle ? Color.Transparent : _theme.BorderSoft;
        Color trigBorderHover = _theme.BorderStrong;
        Color chevColor = _variant is OrigamiVariant.Default or OrigamiVariant.Subtle
                                  ? ink.C300 : ramp.C600;

        // Use Row so children flow left-to-right; per-child Margin (not ChildLeft/Right)
        // gives reliable label-stretches-chevron-on-right layout.
        var trigger = _paper.Row(_id)
            .Width(_width).Height(height)
            .OnClick(e =>
            {
                if (!permission.TryGetEditableTrigger(out var current)) return;
                bool cur = _paper.GetElementStorage(current, DropdownInternal.KeyOpen, false);
                _paper.SetElementStorage(current, DropdownInternal.KeyOpen, !cur);
                if (!cur)
                {
                    int highlight = selectedIdx;
                    string search = _searchable
                        ? _paper.GetElementStorage(current, DropdownInternal.KeySearch, string.Empty)
                        : string.Empty;
                    if (selectedIdx >= 0 && !string.IsNullOrEmpty(search))
                    {
                        highlight = -1;
                        int filteredIndex = 0;
                        for (int i = 0; i < _items.Count; i++)
                        {
                            bool matches = _searchFilter != null
                                ? _searchFilter(_items[i], search)
                                : DropdownInternal.DefaultMatch(_items[i], search, disp);
                            if (!matches) continue;
                            if (i == selectedIdx)
                            {
                                highlight = filteredIndex;
                                break;
                            }
                            filteredIndex++;
                        }
                    }

                    _paper.SetElementStorage(current, DropdownInternal.KeyHighlight, highlight);
                    _paper.SetElementStorage(current, DropdownInternal.KeyPage,
                        _pageSize > 0 && highlight >= 0 ? highlight / _pageSize : 0);
                }
            })
            .Cursor(editable ? PaperCursor.Pointer : PaperCursor.NotAllowed);
        DropdownInternal.ObserveTriggerWidth(trigger);
        if (_theme.PopupFields is { } frameStyle)
            PopupFieldInternal.ConfigureFrame(trigger, _width, height, frameStyle);
        else
            trigger.BackgroundColor(trigBg).BorderColor(trigBorder).BorderWidth(1)
                .Hovered.BorderColor(trigBorderHover).End().Rounded(_theme.Metrics.Rounding);
        if (!editable) trigger.IsNotFocusable();

        using (trigger.Enter())
        {
            trigHandle = _paper.CurrentParent;
            permission = PopupEditPermission.Capture(_paper, trigHandle, editable);
            bool isOpen = _paper.GetElementStorage(trigHandle, DropdownInternal.KeyOpen, false);
            isOpen = DropdownInternal.HandleCloseInteraction(_paper, trigHandle, isOpen);
            if (_theme.PopupFields is { } stateStyle)
                PopupFieldInternal.ApplyState(trigger, _paper, stateStyle, editable, subtle);

            // Trigger contents
            if (_customTrigger != null)
            {
                var ctx = new DropdownTriggerContext(isOpen, triggerText, isEmpty, ramp, ink, _theme);
                using var readOnly = Origami.BeginReadOnlyScope(!editable);
                _customTrigger(ctx);
            }
            else if (_theme.PopupFields is { } bodyStyle)
                PopupFieldInternal.DrawBody(_paper, _id, _theme, bodyStyle, triggerText, isEmpty,
                    editable, _prefixLabel, _hideChevron);
            else
            {
                if (font != null)
                {
                    var m = _theme.Metrics;

                    // Inline (.sel) prefix label on the left.
                    if (_prefixLabel != null)
                    {
                        _paper.Box($"{_id}_pfx")
                            .Width(UnitValue.Auto)
                            .Margin(m.Padding, m.SpacingMedium, 0, 0)
                            .Alignment(TextAlignment.MiddleLeft)
                            .IsNotInteractable()
                            .Text(_prefixLabel, font)
                            .TextColor(ink.C300)
                            .FontSize(m.FontSize - 2);
                    }

                    // Value. With a prefix it is pushed to the right; otherwise it stretches.
                    var lbl = _paper.Box($"{_id}_lbl")
                        .Width(UnitValue.Stretch())
                        .Margin(_prefixLabel != null ? 0 : m.SpacingLarge, _prefixLabel != null ? m.Padding : m.PaddingSmall, 0, 0)
                        .Alignment(_prefixLabel != null ? TextAlignment.MiddleRight : TextAlignment.MiddleLeft)
                        .IsNotInteractable()
                        .Text(triggerText, font)
                        .TextColor(isEmpty ? ink.C300 : ink.C500)
                        .FontSize(m.FontSize);

                    if (!_hideChevron)
                    {
                        bool up = isOpen;
                        var chevCol = chevColor;
                        _paper.Box($"{_id}_chev")
                            .Width(m.IconWidth)
                            .Margin(0, m.Padding, 0, 0)
                            .IsNotInteractable()
                            .OnPostLayout((h2, r2) => _paper.DrawVersioned(ref h2, "origami.dropdown.chevron",
                                up ? 1u : 0u, unchecked((uint)chevCol.ToArgb()),
                                DropdownInternal.ChevronPaintSource, null,
                                (canvas, rr) => DropdownInternal.DrawChevron(canvas, rr, up, chevCol)));
                    }
                }
            }

            if (isOpen)
            {
                var p = new DropdownInternal.PopoverParams<T>
                {
                    Paper = _paper,
                    Id = _id,
                    Theme = _theme,
                    ListStyleOverride = _listStyleOverride,
                    Variant = _variant,
                    Items = _items,
                    Display = disp,
                    Icon = _icon,
                    Secondary = _secondary,
                    IsEnabled = _isEnabled,
                    SeparatorBefore = _separatorBefore,
                    IsSelected = item => _comparer.Equals(item, _value),
                    OnItemClick = (idx, item) =>
                    {
                        if (permission.TryGetEditableTrigger(out _)) _setter(item);
                    },
                    CustomItemRender = _itemRender,
                    ShowCheckboxes = false,
                    CloseOnSelect = true,
                    Searchable = _searchable,
                    SearchPlaceholder = _searchPlaceholder,
                    SearchFilter = _searchFilter,
                    PageSize = _pageSize,
                    MaxHeight = _maxHeight,
                    ItemHeight = (_listStyleOverride ?? _theme.PopupLists)?.ResolveItemHeight(_itemHeight, _explicitItemHeight) ?? _itemHeight,
                    EmptyText = _emptyText,
                    TriggerHandle = trigHandle,
                    TriggerWidth = DropdownInternal.ResolveTriggerWidth(_paper, trigHandle, _width),
                    PopoverWidth = _popoverWidth,
                    TriggerTop = DropdownInternal.ResolveTriggerTop(_paper, trigHandle),
                    TriggerHeight = DropdownInternal.ResolveTriggerHeight(_paper, trigHandle, height),
                };
                DropdownInternal.RenderPopover(p);
            }
        }
    }
}
