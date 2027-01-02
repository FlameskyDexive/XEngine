// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Drawing;

using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Quill;

namespace XEngine.OrigamiUI;

/// <summary>
/// Per-item state passed to a custom item renderer. Lets the caller branch on
/// selection / hover / disabled / highlight without recomputing it themselves.
/// </summary>
public readonly struct DropdownItemContext
{
    /// <summary>Position of this item in the (filtered) list.</summary>
    public readonly int Index;
    /// <summary>True when the item is the currently selected value (or one of, in multi-select).</summary>
    public readonly bool IsSelected;
    /// <summary>True when the keyboard cursor is parked on this item.</summary>
    public readonly bool IsHighlighted;
    /// <summary>True when the enabled row is hovered, including its gutters.</summary>
    public readonly bool IsHovered;
    /// <summary>Resolved row ink for custom content, including hover and disabled state.</summary>
    public readonly Color TextColor;
    /// <summary>True when the user has explicitly disabled this item via <c>IsItemEnabled</c>.</summary>
    public readonly bool IsDisabled;
    /// <summary>The configured row height. Custom renderers should respect this for layout consistency.</summary>
    public readonly float RowHeight;
    /// <summary>The active surface ramp for the dropdown's variant.</summary>
    public readonly OrigamiRamp Surface;
    /// <summary>The active ink ramp.</summary>
    public readonly OrigamiRamp Ink;
    /// <summary>The active theme — full access if a renderer needs metrics, font, etc.</summary>
    public readonly OrigamiTheme Theme;

    internal DropdownItemContext(int index, bool isSelected, bool isHighlighted, bool isDisabled,
        float rowHeight, OrigamiRamp surface, OrigamiRamp ink, OrigamiTheme theme)
        : this(index, isSelected, isHighlighted, isDisabled, rowHeight, surface, ink, theme,
            false, theme.PopupLists?.Text(isHighlighted, !isDisabled)
                ?? (isDisabled ? ink.C300 : isSelected ? theme.Primary.C700 : ink.C400)) { }

    internal DropdownItemContext(int index, bool isSelected, bool isHighlighted, bool isDisabled,
        float rowHeight, OrigamiRamp surface, OrigamiRamp ink, OrigamiTheme theme,
        bool isHovered, Color textColor)
    {
        Index = index;
        IsSelected = isSelected;
        IsHighlighted = isHighlighted;
        IsHovered = isHovered;
        TextColor = textColor;
        IsDisabled = isDisabled;
        RowHeight = rowHeight;
        Surface = surface;
        Ink = ink;
        Theme = theme;
    }
}

/// <summary>
/// Context passed to a custom trigger renderer. The trigger element itself (background,
/// click handling) is owned by Origami; the callback draws inside it.
/// </summary>
public readonly struct DropdownTriggerContext
{
    /// <summary>True while the popover is open.</summary>
    public readonly bool IsOpen;
    /// <summary>The text Origami would have shown ("Select..." placeholder, single value's display, or multi summary like "3 selected").</summary>
    public readonly string DisplayText;
    /// <summary>True when no value (single) / no values (multi) is selected.</summary>
    public readonly bool IsEmpty;
    /// <summary>Active surface ramp.</summary>
    public readonly OrigamiRamp Surface;
    /// <summary>Active ink ramp.</summary>
    public readonly OrigamiRamp Ink;
    /// <summary>Active p.Theme.</summary>
    public readonly OrigamiTheme Theme;

    internal DropdownTriggerContext(bool isOpen, string displayText, bool isEmpty,
        OrigamiRamp surface, OrigamiRamp ink, OrigamiTheme theme)
    {
        IsOpen = isOpen;
        DisplayText = displayText;
        IsEmpty = isEmpty;
        Surface = surface;
        Ink = ink;
        Theme = theme;
    }
}

/// <summary>
/// Shared rendering pipeline used by both <see cref="DropdownBuilder{T}"/> (single) and
/// <see cref="MultiDropdownBuilder{T}"/>. Centralises the trigger box, popover frame,
/// search bar, list/pagination, keyboard nav, click-outside detection — everything that's
/// the same regardless of how rows are clicked / what selection looks like.
/// </summary>
internal static class DropdownInternal
{
    internal static readonly object ChevronPaintSource = new();

    // Storage keys on the trigger handle (centralised so Single/Multi don't fight for slots).
    internal const string KeyOpen = "drop_open";
    internal const string KeySearch = "drop_search";
    internal const string KeyHighlight = "drop_hl";
    internal const string KeyPage = "drop_page";
    private const string KeyLastNavigation = "drop_last_navigation";
    private const string KeyMeasuredWidth = "drop_layout_width";
    private const string KeyMeasuredTop = "drop_layout_top";
    private const string KeyMeasuredHeight = "drop_layout_height";

    // Current elements have not been laid out during Show. Observe completed
    // logical geometry on this Paper; no handles or host-global IDs survive a frame.
    internal static void ObserveTriggerWidth(ElementBuilder trigger)
    {
        trigger.OnPostLayout(static (handle, rect) =>
        {
            var owner = handle.Owner;
            float width = (float)rect.Size.X;
            if (!float.IsFinite(width) || width < 0f) width = 0f;
            // Element storage boxes floats. Retain the existing box while stable.
            if (width != owner.GetElementStorage(handle, KeyMeasuredWidth, 0f))
                owner.SetElementStorage(handle, KeyMeasuredWidth, width);

            float top = (float)rect.Min.Y;
            if (float.IsFinite(top) && top != owner.GetElementStorage(handle, KeyMeasuredTop, 0f))
                owner.SetElementStorage(handle, KeyMeasuredTop, top);
            float height = (float)rect.Size.Y;
            if (float.IsFinite(height) && height >= 0f
                && height != owner.GetElementStorage(handle, KeyMeasuredHeight, 0f))
                owner.SetElementStorage(handle, KeyMeasuredHeight, height);
        });
    }

    internal static float ResolveTriggerWidth(Paper paper, ElementHandle trigger, UnitValue declared)
    {
        float measured = paper.GetElementStorage(trigger, KeyMeasuredWidth, 0f);
        if (float.IsFinite(measured) && measured > 0f) return measured;
        return declared.IsPixels && float.IsFinite(declared.Px) && declared.Px > 0f ? declared.Px : 200f;
    }

    internal static float ResolveTriggerTop(Paper paper, ElementHandle trigger)
    {
        float top = paper.GetElementStorage(trigger, KeyMeasuredTop, 0f);
        return float.IsFinite(top) ? top : 0f;
    }

    internal static float ResolveTriggerHeight(Paper paper, ElementHandle trigger, float fallback)
    {
        float height = paper.GetElementStorage(trigger, KeyMeasuredHeight, 0f);
        return float.IsFinite(height) && height > 0f ? height : fallback;
    }

    /// <summary>
    /// Handles Esc to close. Click-outside is handled separately by the modal backdrop
    /// rendered via <see cref="RenderBackdrop"/>; this keeps the trigger logic small.
    /// </summary>
    internal static bool HandleCloseInteraction(Paper paper, ElementHandle trigHandle, bool isOpen)
    {
        if (!isOpen) return false;

        if (paper.IsKeyPressed(PaperKey.Escape))
        {
            paper.SetElementStorage(trigHandle, KeyOpen, false);
            Modal.ConsumeEscape(paper);
            return false;
        }
        return true;
    }

    /// <summary>
    /// Full-screen backdrop drawn when a dropdown is open. Sits on
    /// <see cref="Layer.Overlay"/> so the popover (which uses <see cref="Layer.Topmost"/>)
    /// stays interactive above it. Clicking the backdrop closes the dropdown; events are
    /// stopped from propagating so scrolls / clicks behind don't leak.
    /// </summary>
    internal static void RenderBackdrop(Paper paper, string id, ElementHandle trigHandle, bool dim)
    {
        var capturedTrig = trigHandle;
        var box = paper.Box(id)
            .PositionType(PositionType.SelfDirected)
            .Position(-9999, -9999)
            .Size(99999, 99999)
            .Layer(ResolveBackdropLayer(paper, trigHandle))
            .OnClick(_ => paper.SetElementStorage(capturedTrig, KeyOpen, false));

        if (dim)
            box.BackgroundColor(System.Drawing.Color.FromArgb(80, 0, 0, 0));

        box.StopEventPropagation();
    }

    // Layer.Topmost is below a modal. A nested dropdown must rise above its
    // actual owner, including explicit layers on any ancestor of its trigger.
    private static int ResolvePopoverLayer(Paper paper, ElementHandle trigger)
    {
        int layer = Layer.Topmost;
        for (int i = trigger.Index; i >= 0; i = paper.GetElementData(i).ParentIndex)
            layer = Math.Max(layer, paper.GetElementData(i).Layer + 2);
        return layer;
    }

    private static int ResolveBackdropLayer(Paper paper, ElementHandle trigger)
    {
        int layer = ResolvePopoverLayer(paper, trigger);
        return layer == Layer.Topmost ? Layer.Overlay : layer - 1;
    }

    /// <summary>
    /// Parameters for <see cref="RenderPopover"/>. Bundled so the two builders don't have to
    /// pass twenty positional arguments. Reference type so internal mutations
    /// (e.g. resolving search text default) don't surprise callers.
    /// </summary>
    internal sealed class PopoverParams<T>
    {
        public Paper Paper = null!;
        public string Id = null!;
        public OrigamiTheme Theme = null!;
        public OrigamiPopupListStyle? ListStyleOverride;
        public OrigamiVariant Variant;
        public System.Collections.Generic.IReadOnlyList<T> Items = null!;
        public Func<T, string> Display = null!;
        public Func<T, string>? Icon;
        public Func<T, string>? Secondary;
        public Func<T, bool>? IsEnabled;
        public Func<T, bool>? SeparatorBefore;
        public Func<T, bool> IsSelected = null!;
        public Action<int, T> OnItemClick = null!;
        public Action<T, DropdownItemContext>? CustomItemRender;
        public bool ShowCheckboxes;
        public bool CloseOnSelect = true;
        public bool Searchable;
        public string SearchPlaceholder = "Search...";
        public Func<T, string, bool>? SearchFilter;
        public int PageSize;
        public float MaxHeight = 320f;
        public float ItemHeight = 24f;
        public string EmptyText = "No results";

        public ElementHandle TriggerHandle;
        public float TriggerWidth;
        public float? PopoverWidth;
        public float TriggerTop;
        public float TriggerHeight;
    }

    private readonly record struct PopoverLayoutBudget(
        float Width,
        float ListWidth,
        float MaxListHeight,
        float ItemHeight,
        float PaddingX,
        float PaddingY,
        float SearchHeight,
        float SearchGap,
        float PaginationHeight,
        float PaginationGap,
        float ColumnSpacing)
    {
        public float ChromeHeight => PaddingY * 2f + SearchHeight + SearchGap
            + PaginationHeight + PaginationGap;
    }

    private readonly record struct PopoverPlacement(float RelativeY, float ListHeight);

    private const float PopupScreenMargin = 4f;

    private static bool TryResolveLayoutBudget(
        Paper paper,
        float requestedWidth,
        float requestedMaxHeight,
        float requestedPaddingX,
        float requestedPaddingY,
        float itemHeight,
        float searchHeight,
        float searchGap,
        float paginationHeight,
        float paginationGap,
        out PopoverLayoutBudget budget)
    {
        budget = default;

        float availableWidth = paper.Width - PopupScreenMargin * 2f;
        float availableHeight = paper.Height - PopupScreenMargin * 2f;
        if (!float.IsFinite(availableWidth) || !float.IsFinite(availableHeight)
            || availableWidth <= 0f || availableHeight <= 0f
            || !float.IsFinite(requestedWidth) || requestedWidth <= 0f
            || !float.IsFinite(itemHeight) || itemHeight <= 0f)
            return false;

        float width = MathF.Min(requestedWidth, availableWidth);
        if (width <= 0f) return false;

        float paddingX = float.IsFinite(requestedPaddingX) && requestedPaddingX > 0f
            ? requestedPaddingX : 0f;
        paddingX = MathF.Min(paddingX, width * 0.5f);
        float listWidth = width - paddingX * 2f;
        if (listWidth <= 0f) return false;

        float maxHeight = float.IsPositiveInfinity(requestedMaxHeight)
            ? availableHeight
            : float.IsFinite(requestedMaxHeight) && requestedMaxHeight > 0f
                ? requestedMaxHeight
                : 0f;
        float heightBudget = MathF.Min(maxHeight, availableHeight);
        if (heightBudget <= 0f) return false;

        float paddingY = float.IsFinite(requestedPaddingY) && requestedPaddingY > 0f
            ? requestedPaddingY : 0f;
        paddingY = MathF.Min(paddingY, heightBudget * 0.5f);
        float chromeHeight = paddingY * 2f + searchHeight + searchGap
            + paginationHeight + paginationGap;
        float maxListHeight = heightBudget - chromeHeight;
        if (!float.IsFinite(maxListHeight) || maxListHeight <= 0f)
            return false;

        budget = new PopoverLayoutBudget(
            width,
            listWidth,
            maxListHeight,
            itemHeight,
            paddingX,
            paddingY,
            searchHeight,
            searchGap,
            paginationHeight,
            paginationGap,
            MathF.Max(searchGap, paginationGap));
        return true;
    }

    private static bool HasVerticalChromeSpace(Paper paper, float triggerTop, float triggerHeight, float chromeHeight)
    {
        float safeBottom = paper.Height - PopupScreenMargin;
        float anchorTop = float.IsFinite(triggerTop) ? triggerTop : 0f;
        float anchorHeight = float.IsFinite(triggerHeight) && triggerHeight > 0f ? triggerHeight : 0f;
        float availableAbove = MathF.Max(0f, anchorTop - PopupScreenMargin);
        float availableBelow = MathF.Max(0f, safeBottom - (anchorTop + anchorHeight));
        return MathF.Max(availableAbove, availableBelow) > chromeHeight;
    }

    private static bool TryResolveVerticalPlacement(
        Paper paper,
        float triggerTop,
        float triggerHeight,
        float chromeHeight,
        float requestedListHeight,
        out PopoverPlacement placement)
    {
        placement = default;
        float safeBottom = paper.Height - PopupScreenMargin;
        float anchorTop = float.IsFinite(triggerTop) ? triggerTop : 0f;
        float anchorHeight = float.IsFinite(triggerHeight) && triggerHeight > 0f ? triggerHeight : 0f;
        float availableAbove = MathF.Max(0f, anchorTop - PopupScreenMargin);
        float availableBelow = MathF.Max(0f, safeBottom - (anchorTop + anchorHeight));
        float desiredHeight = chromeHeight + requestedListHeight;

        bool placeAbove = desiredHeight > availableBelow && availableAbove > availableBelow;
        float sideHeight = placeAbove ? availableAbove : availableBelow;
        float listHeight = MathF.Min(requestedListHeight, sideHeight - chromeHeight);
        if (!float.IsFinite(listHeight) || listHeight <= 0f)
            return false;

        float popupHeight = chromeHeight + listHeight;
        float relativeY = placeAbove ? 1f - popupHeight : anchorHeight - 1f;
        placement = new PopoverPlacement(relativeY, listHeight);
        return true;
    }

    /// <summary>Default "is this item visible for the current search text?" predicate.</summary>
    internal static bool DefaultMatch<T>(T item, string search, Func<T, string> display)
    {
        if (string.IsNullOrEmpty(search)) return true;
        var s = display(item) ?? string.Empty;
        return s.Contains(search, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Renders the popover and all its content. Caller supplies <see cref="PopoverParams{T}"/>
    /// and is responsible for already having opened a layout scope where the popover should
    /// hook into (typically inside the trigger element's <c>using</c> block).
    /// </summary>
    internal static void RenderPopover<T>(PopoverParams<T> p)
    {
        var paper = p.Paper;
        int triggerId = p.TriggerHandle.Data.ID;
        var ramp = p.Theme.Get(p.Variant);
        var ink = p.Theme.Ink;
        var font = p.Theme.Font;
        var icons = p.Theme.Icons;
        var listStyle = p.ListStyleOverride ?? p.Theme.PopupLists;
        float rowFont = listStyle?.Menu.FontSize ?? p.Theme.Metrics.FontSize;

        // Resolve filtered list once per frame.
        string searchText = p.Searchable ? paper.GetElementStorage(p.TriggerHandle, KeySearch, string.Empty) : string.Empty;
        var filtered = new System.Collections.Generic.List<int>(p.Items.Count);
        for (int i = 0; i < p.Items.Count; i++)
        {
            if (p.Searchable && !string.IsNullOrEmpty(searchText))
            {
                bool match = p.SearchFilter != null
                    ? p.SearchFilter(p.Items[i], searchText)
                    : DefaultMatch(p.Items[i], searchText, p.Display);
                if (!match) continue;
            }
            filtered.Add(i);
        }

        // Pagination
        int pageCount = 1;
        int pageStart = 0;
        int pageEnd = filtered.Count;
        int pageIdx = paper.GetElementStorage(p.TriggerHandle, KeyPage, 0);
        if (p.PageSize > 0)
        {
            pageCount = Math.Max(1, (filtered.Count + p.PageSize - 1) / p.PageSize);
            pageIdx = Math.Clamp(pageIdx, 0, pageCount - 1);
            paper.SetElementStorage(p.TriggerHandle, KeyPage, pageIdx);
            if (pageCount > 1)
            {
                pageStart = pageIdx * p.PageSize;
                pageEnd = Math.Min(filtered.Count, pageStart + p.PageSize);
            }
        }

        float searchH = p.Searchable && font != null ? 24f : 0f;
        float searchGap = searchH > 0f ? 4f : 0f;
        float paginationH = p.PageSize > 0 && pageCount > 1 ? 24f : 0f;
        float paginationGap = paginationH > 0f ? 4f : 0f;
        float itemHeight = float.IsFinite(p.ItemHeight) && p.ItemHeight > 0f ? p.ItemHeight : 1f;
        if (!TryResolveLayoutBudget(paper, p.PopoverWidth ?? p.TriggerWidth, p.MaxHeight,
                listStyle?.FramePaddingX ?? 5f, listStyle?.FramePaddingY ?? 5f,
                itemHeight, searchH, searchGap, paginationH, paginationGap, out var budget))
            return;
        if (!HasVerticalChromeSpace(paper, p.TriggerTop, p.TriggerHeight, budget.ChromeHeight))
            return;

        // Keyboard nav: highlight cursor (in filtered-list index space).
        int hl = paper.GetElementStorage(p.TriggerHandle, KeyHighlight, -1);
        if (hl < -1 || hl >= filtered.Count) hl = -1;
        if (p.PageSize > 0 && hl >= 0)
        {
            int highlightPage = hl / p.PageSize;
            if (highlightPage != pageIdx)
            {
                pageIdx = highlightPage;
                pageStart = pageIdx * p.PageSize;
                pageEnd = Math.Min(filtered.Count, pageStart + p.PageSize);
                paper.SetElementStorage(p.TriggerHandle, KeyPage, pageIdx);
            }
        }
        int submitRealIndex = -1;
        bool submitRequested = false;

        if (paper.IsKeyPressedOrRepeating(PaperKey.Down))
        {
            int candidate = hl < 0 ? 0 : hl + 1;
            while (candidate < filtered.Count)
            {
                int realIndex = filtered[candidate];
                if (p.IsEnabled == null || p.IsEnabled(p.Items[realIndex]))
                {
                    hl = candidate;
                    break;
                }
                candidate++;
            }
            paper.SetElementStorage(p.TriggerHandle, KeyHighlight, hl);
            // Page-follow: jump to the page containing the highlighted item so it's visible.
            if (p.PageSize > 0 && hl >= 0)
            {
                int newPage = hl / p.PageSize;
                if (newPage != pageIdx)
                {
                    paper.SetElementStorage(p.TriggerHandle, KeyPage, newPage);
                    pageIdx = newPage;
                    pageStart = pageIdx * p.PageSize;
                    pageEnd = Math.Min(filtered.Count, pageStart + p.PageSize);
                }
            }
        }
        else if (paper.IsKeyPressedOrRepeating(PaperKey.Up))
        {
            int candidate = hl < 0 ? filtered.Count - 1 : hl - 1;
            while (candidate >= 0)
            {
                int realIndex = filtered[candidate];
                if (p.IsEnabled == null || p.IsEnabled(p.Items[realIndex]))
                {
                    hl = candidate;
                    break;
                }
                candidate--;
            }
            paper.SetElementStorage(p.TriggerHandle, KeyHighlight, hl);
            if (p.PageSize > 0 && hl >= 0)
            {
                int newPage = hl / p.PageSize;
                if (newPage != pageIdx)
                {
                    paper.SetElementStorage(p.TriggerHandle, KeyPage, newPage);
                    pageIdx = newPage;
                    pageStart = pageIdx * p.PageSize;
                    pageEnd = Math.Min(filtered.Count, pageStart + p.PageSize);
                }
            }
        }
        else if (paper.IsKeyPressed(PaperKey.Enter) && hl >= 0 && hl < filtered.Count
            && hl >= pageStart && hl < pageEnd)
        {
            submitRequested = true;
        }

        int visibleCount = pageEnd - pageStart;
        if (visibleCount == 0) visibleCount = 1; // reserve a row for the empty-state line
        float listContentHeight = (float)Math.Min((double)visibleCount * budget.ItemHeight, float.MaxValue);
        float highlightTop = (hl - pageStart) * budget.ItemHeight;
        for (int li = pageStart; li < pageEnd; li++)
        {
            if (p.SeparatorBefore?.Invoke(p.Items[filtered[li]]) != true) continue;
            listContentHeight += 8f;
            if (li <= hl) highlightTop += 8f;
        }
        float desiredListHeight = MathF.Min(budget.MaxListHeight, listContentHeight);
        if (!TryResolveVerticalPlacement(paper, p.TriggerTop, p.TriggerHeight,
                budget.ChromeHeight, desiredListHeight, out var placement))
            return;

        if (submitRequested)
        {
            int realIdx = filtered[hl];
            if (p.IsEnabled == null || p.IsEnabled(p.Items[realIdx]))
                submitRealIndex = realIdx;
        }

        float listH = placement.ListHeight;
        float popH = budget.ChromeHeight + listH;
        float popY = placement.RelativeY;

        if (submitRealIndex >= 0)
        {
            p.OnItemClick(submitRealIndex, p.Items[submitRealIndex]);
            if (p.CloseOnSelect) paper.SetElementStorage(p.TriggerHandle, KeyOpen, false);
        }

        RenderBackdrop(paper, $"{p.Id}_bd", p.TriggerHandle, dim: false);

        // Solid menu surface (prototype .w2menu: rgba(24,20,36,0.98)) + a stronger purple rim.
        Color popBg = listStyle?.Menu.Background ?? p.Theme.Popover;
        Color popBorder = listStyle?.Menu.Border ?? p.Theme.BorderStrong;
        // StopEventPropagation: the popover is logically a child of the trigger element, so
        // without this any click inside (search bar, page button, item row) bubbles up to the
        // trigger and re-toggles the open state — closing the dropdown unintentionally.
        var popBuilder = paper.Column($"{p.Id}_pop")
            .PositionType(PositionType.SelfDirected)
            .Position(0, popY)
            .Width(budget.Width)
            .Height(popH)
            .BackgroundColor(popBg)
            .BorderColor(popBorder).BorderWidth(listStyle?.FrameBorderWidth ?? 1f)
            .Rounded(listStyle?.Menu.Rounding ?? 9f)
            .Padding(budget.PaddingX, budget.PaddingX, budget.PaddingY, budget.PaddingY)
            .ColBetween(budget.ColumnSpacing)
            .HookToParent()
            .Layer(ResolvePopoverLayer(paper, p.TriggerHandle))
            .ClampToScreen()
            .StopEventPropagation();

        if (!listStyle.HasValue) popBuilder.DropShadow(0, 14, 40, -6, p.Theme.Shadow);

        using (popBuilder.Enter())
        {
            // Search bar
            if (p.Searchable && font != null)
            {
                using (paper.Row($"{p.Id}_search")
                    .Height(searchH)
                    .BackgroundColor(p.Theme.Neutral.C100)
                    .BorderColor(p.Theme.Neutral.C400).BorderWidth(1)
                    .Focused.BorderColor(ramp.C500).End()
                    .Rounded(3)
                    .ChildLeft(6).ChildRight(4)
                    .RowBetween(4)
                    .TabIndex(0)
                    .Enter())
                {
                    if (icons.Search != null)
                    {
                        paper.Box($"{p.Id}_search_ic")
                            .Width(14).Height(14).Margin(0, 0, UnitValue.Stretch(), UnitValue.Stretch())
                            .Icon(paper, icons.Search, ink.C300);
                    }

                    paper.Box($"{p.Id}_search_tf")
                        .Height(searchH).Width(UnitValue.Stretch())
                        .HookToParent()
                        .IsNotInteractable()
                        .FontSize(p.Theme.Metrics.FontSize)
                        .Alignment(TextAlignment.MiddleLeft)
                        .TextField(searchText, font,
                            onChange: v =>
                            {
                                paper.SetElementStorage(p.TriggerHandle, KeySearch, v ?? string.Empty);
                                paper.SetElementStorage(p.TriggerHandle, KeyHighlight, 0);
                                paper.SetElementStorage(p.TriggerHandle, KeyPage, 0);
                            },
                            textColor: ink.C500,
                            placeholder: p.SearchPlaceholder,
                            placeholderColor: ink.C300,
                            intID: (p.Id + "_search").GetHashCode());

                    if (!string.IsNullOrEmpty(searchText) && icons.Close != null)
                    {
                        paper.Box($"{p.Id}_search_clr")
                            .Rounded(8).Size(16)
                            .Hovered.BackgroundColor(p.Theme.Neutral.C300).End()
                            .Icon(paper, icons.Close, ink.C400, 1.3f)
                            .OnClick(e =>
                            {
                                paper.SetElementStorage(p.TriggerHandle, KeySearch, string.Empty);
                                paper.SetElementStorage(p.TriggerHandle, KeyHighlight, 0);
                                paper.SetElementStorage(p.TriggerHandle, KeyPage, 0);
                            })
                            .Cursor(PaperCursor.Pointer);
                    }
                }
            }

            // This state belongs to the open popover. Closing it discards the snapshot,
            // so reopening reveals the selection once without undoing manual scrolling.
            var navigation = (hl, searchText);
            bool revealHighlight = paper.GetElementStorage(KeyLastNavigation, (-1, string.Empty)) != navigation;
            if (revealHighlight) paper.SetElementStorage(KeyLastNavigation, navigation);

            // List
            if (filtered.Count == 0)
            {
                paper.Box($"{p.Id}_empty")
                    .Height(listH)
                    .Alignment(TextAlignment.MiddleCenter)
                    .Text(p.EmptyText, font).TextColor(listStyle?.Menu.DisabledText ?? ink.C300).FontSize(p.Theme.Metrics.FontSize);
            }
            else
            {
                // Keep the row under the pointer stable between press and release.
                var list = Origami.ScrollView(paper, $"{p.Id}_list", budget.ListWidth, listH)
                    .Padding(0)
                    .SmoothScroll(false)
                    .ContentHeight(listContentHeight);
                if (revealHighlight && hl >= pageStart && hl < pageEnd)
                    list.RevealVerticalRange(highlightTop, budget.ItemHeight);
                list.Body(() =>
                    {
                        for (int li = pageStart; li < pageEnd; li++)
                        {
                            int realIdx = filtered[li];
                            T item = p.Items[realIdx];
                            if (p.SeparatorBefore?.Invoke(item) == true)
                            {
                                using (paper.Box($"{p.Id}_sep_{realIdx}").Height(8).IsNotInteractable().Enter())
                                    paper.Box($"{p.Id}_sep_{realIdx}_line").Height(1).Margin(0, 0, 4, 0)
                                        .BackgroundColor(listStyle?.Menu.Border ?? p.Theme.BorderSoft).IsNotInteractable();
                            }
                            bool selected = p.IsSelected(item);
                            bool highlighted = li == hl;
                            bool enabled = p.IsEnabled == null || p.IsEnabled(item);

                            // Selected + hovered rows both wash with the accent tint (prototype .w2mrow.on2 / :hover).
                            Color hoverTint = Color.FromArgb((int)(0.12f * 255), 168, 85, 247);
                            Color rowBg = (selected || highlighted) ? hoverTint : Color.Transparent;
                            if (listStyle is { } presentation)
                            {
                                rowBg = presentation.Background(highlighted, enabled);
                                hoverTint = presentation.Menu.HoverBackground;
                            }

                            int capturedReal = realIdx;
                            T capturedItem = item;
                            var row = paper.Row($"{p.Id}_r_{realIdx}")
                                .Height(budget.ItemHeight)
                                .BackgroundColor(rowBg)
                                .Hovered.BackgroundColor(enabled ? hoverTint : rowBg).End()
                                .Rounded(listStyle?.RowCornerRadius ?? 6f)
                                .ChildLeft(listStyle?.RowPaddingLeft ?? 9f).ChildRight(listStyle?.RowPaddingRight ?? 9f)
                                .RowBetween(listStyle?.ContentGap ?? 9f)
                                .OnClick(e =>
                                {
                                    if (!enabled) return;
                                    // Layout indices can move or disappear before a deferred
                                    // callback. Resolve the stable trigger ID in this frame.
                                    if (!paper.FindElementByID(triggerId).IsValid) return;
                                    p.OnItemClick(capturedReal, capturedItem);
                                    var currentTrigger = paper.FindElementByID(triggerId);
                                    if (p.CloseOnSelect && currentTrigger.IsValid)
                                        paper.SetElementStorage(currentTrigger, KeyOpen, false);
                                })
                                .Cursor(enabled ? PaperCursor.Pointer : PaperCursor.NotAllowed);

                            using (row.Enter())
                            {
                                // Row hover includes its check gutter and empty space. A label's
                                // own hover would give the marker and text different states.
                                bool hovered = enabled && paper.IsParentHovered;
                                bool active = enabled && (highlighted || hovered);
                                Color text = listStyle?.Text(active, enabled) ?? ink.C400;
                                if (p.CustomItemRender != null)
                                {
                                    var rowCtx = new DropdownItemContext(li, selected, highlighted, !enabled,
                                        budget.ItemHeight, ramp, ink, p.Theme, hovered,
                                        listStyle.HasValue ? text : !enabled ? ink.C300 : selected ? p.Theme.Primary.C700 : ink.C400);
                                    p.CustomItemRender(item, rowCtx);
                                    continue;
                                }

                                // Default row layout: [check]? [icon]? label [right-check]? [secondary]?
                                if (listStyle is { } styled)
                                {
                                    var check = paper.Box($"{p.Id}_r_{realIdx}_chk")
                                        .Width(styled.CheckGutterWidth).Height(budget.ItemHeight)
                                        .IsNotInteractable();
                                    if (selected)
                                        check.OnPostLayout((h2, r2) => paper.Draw(ref h2,
                                            (canvas, rr) => DrawMenuCheck(canvas, rr, text, styled.CheckSize)));
                                }
                                else if (p.ShowCheckboxes)
                                {
                                    bool chk = selected;
                                    var th = p.Theme;
                                    paper.Box($"{p.Id}_r_{realIdx}_chk")
                                        .Width(16).Height(budget.ItemHeight)
                                        .IsNotInteractable()
                                        .OnPostLayout((h2, r2) => paper.Draw(ref h2, (canvas, rr) => DrawMenuCheckbox(canvas, rr, chk, th)));
                                }

                                if (p.Icon != null && font != null)
                                {
                                    string g = p.Icon(item) ?? string.Empty;
                                    if (!string.IsNullOrEmpty(g))
                                    {
                                        paper.Box($"{p.Id}_r_{realIdx}_ic")
                                            .Width(listStyle?.IconSize ?? 16f)
                                            .Alignment(TextAlignment.MiddleCenter)
                                            .Text(g, font).TextColor(text).FontSize(rowFont);
                                    }
                                }

                                if (font != null)
                                {
                                    var label = paper.Box($"{p.Id}_r_{realIdx}_lbl")
                                        .Width(UnitValue.Stretch())
                                        .Alignment(TextAlignment.MiddleLeft)
                                        .Text(p.Display(item) ?? string.Empty, font)
                                        .TextColor(listStyle.HasValue ? text : enabled ? (selected ? p.Theme.Primary.C700 : ink.C400) : ink.C300)
                                        .FontSize(rowFont);
                                    if (listStyle.HasValue) label.Height(budget.ItemHeight).TextTruncate();
                                }

                                // Single-select tick on the right when selected (no checkbox column).
                                if (!listStyle.HasValue && !p.ShowCheckboxes && selected)
                                {
                                    var th = p.Theme;
                                    paper.Box($"{p.Id}_r_{realIdx}_ck")
                                        .Width(16).Height(budget.ItemHeight)
                                        .IsNotInteractable()
                                        .OnPostLayout((h2, r2) => paper.Draw(ref h2, (canvas, rr) => DrawMenuCheck(canvas, rr, th.Primary.C500)));
                                }

                                if (p.Secondary != null && font != null)
                                {
                                    string sec = p.Secondary(item) ?? string.Empty;
                                    if (!string.IsNullOrEmpty(sec))
                                    {
                                        paper.Box($"{p.Id}_r_{realIdx}_sec")
                                            .Alignment(TextAlignment.MiddleRight)
                                            .Text(sec, font).TextColor(listStyle.HasValue ? text : ink.C300).FontSize(rowFont * 0.9f);
                                    }
                                }
                            }
                        }
                    });
            }

            // Pagination footer
            if (paginationH > 0f && font != null)
            {
                using (paper.Row($"{p.Id}_pg")
                    .Height(paginationH)
                    .ChildLeft(2).ChildRight(2)
                    .RowBetween(4)
                    .Enter())
                {
                    bool canPrev = pageIdx > 0;
                    bool canNext = pageIdx < pageCount - 1;
                    int capturedPage = pageIdx;

                    paper.Box($"{p.Id}_pg_prev")
                        .Width(20).Height(paginationH).Rounded(3)
                        .BackgroundColor(canPrev ? p.Theme.Neutral.C300 : p.Theme.Neutral.C200)
                        .Hovered.BackgroundColor(canPrev ? ramp.C400 : p.Theme.Neutral.C200).End()
                        .Icon(paper, icons.ChevronLeft, canPrev ? ink.C500 : ink.C300, size: 13f)
                        .OnClick(e =>
                        {
                            if (!canPrev) return;
                            int newPage = capturedPage - 1;
                            paper.SetElementStorage(p.TriggerHandle, KeyPage, newPage);
                            paper.SetElementStorage(p.TriggerHandle, KeyHighlight, newPage * p.PageSize);
                        })
                        .Cursor(canPrev ? PaperCursor.Pointer : PaperCursor.NotAllowed);

                    paper.Box($"{p.Id}_pg_label")
                        .Width(UnitValue.Stretch()).Height(paginationH)
                        .Alignment(TextAlignment.MiddleCenter)
                        .Text($"{pageIdx + 1} / {pageCount}", font)
                        .TextColor(listStyle?.Menu.Text ?? ink.C400)
                        .FontSize(p.Theme.Metrics.FontSize * 0.85f);

                    paper.Box($"{p.Id}_pg_next")
                        .Width(20).Height(paginationH).Rounded(3)
                        .BackgroundColor(canNext ? p.Theme.Neutral.C300 : p.Theme.Neutral.C200)
                        .Hovered.BackgroundColor(canNext ? ramp.C400 : p.Theme.Neutral.C200).End()
                        .Icon(paper, icons.ChevronRight, canNext ? ink.C500 : ink.C300, size: 13f)
                        .OnClick(e =>
                        {
                            if (!canNext) return;
                            int newPage = capturedPage + 1;
                            paper.SetElementStorage(p.TriggerHandle, KeyPage, newPage);
                            paper.SetElementStorage(p.TriggerHandle, KeyHighlight, newPage * p.PageSize);
                        })
                        .Cursor(canNext ? PaperCursor.Pointer : PaperCursor.NotAllowed);
                }
            }
        }
    }

    // A crisp vector chevron for the trigger (no icon font). Nicer than the "v"/"^" fallback glyph.
    internal static void DrawChevron(XEngine.Quill.Canvas canvas, XEngine.Vector.Rect rect, bool up, Color color)
    {
        float cx = (float)(rect.Min.X + rect.Size.X / 2), cy = (float)(rect.Min.Y + rect.Size.Y / 2);
        canvas.SaveState();
        canvas.SetStrokeColor(color);
        canvas.SetStrokeWidth(1.5f);
        canvas.SetStrokeCap(EndCapStyle.Round);
        canvas.SetStrokeJoint(JointStyle.Round);
        canvas.BeginPath();
        if (up) { canvas.MoveTo(cx - 3.6f, cy + 1.9f); canvas.LineTo(cx, cy - 2f); canvas.LineTo(cx + 3.6f, cy + 1.9f); }
        else { canvas.MoveTo(cx - 3.6f, cy - 1.9f); canvas.LineTo(cx, cy + 2f); canvas.LineTo(cx + 3.6f, cy - 1.9f); }
        canvas.Stroke();
        canvas.RestoreState();
    }

    // Right-aligned tick for the selected single-select row (no icon font).
    internal static void DrawMenuCheck(XEngine.Quill.Canvas canvas, XEngine.Vector.Rect rect, Color color)
        => DrawMenuCheck(canvas, rect, color, 12f);

    internal static void DrawMenuCheck(XEngine.Quill.Canvas canvas, XEngine.Vector.Rect rect, Color color, float size)
    {
        float scale = size / 12f;
        float cx = (float)(rect.Min.X + rect.Size.X / 2), cy = (float)(rect.Min.Y + rect.Size.Y / 2);
        canvas.SaveState();
        canvas.SetStrokeColor(color);
        canvas.SetStrokeWidth(1.6f * scale);
        canvas.SetStrokeCap(EndCapStyle.Round);
        canvas.SetStrokeJoint(JointStyle.Round);
        canvas.BeginPath();
        canvas.MoveTo(cx - 3.6f * scale, cy); canvas.LineTo(cx - scale, cy + 2.7f * scale); canvas.LineTo(cx + 3.9f * scale, cy - 2.9f * scale);
        canvas.Stroke();
        canvas.RestoreState();
    }

    // Rounded multi-select checkbox: accent fill + white tick when on, else a subtle rim.
    internal static void DrawMenuCheckbox(XEngine.Quill.Canvas canvas, XEngine.Vector.Rect rect, bool isOn, OrigamiTheme theme)
    {
        const float sz = 15f;
        float x = (float)(rect.Min.X + (rect.Size.X - sz) / 2);
        float y = (float)(rect.Min.Y + (rect.Size.Y - sz) / 2);
        const float rad = 5f;

        if (isOn)
        {
            canvas.RoundedRectFilled(x, y, sz, sz, rad, theme.Primary.C500);
            float cx = x + sz / 2, cy = y + sz / 2;
            canvas.SaveState();
            canvas.SetStrokeColor(Color.FromArgb(255, 255, 255, 255));
            canvas.SetStrokeWidth(1.5f);
            canvas.SetStrokeCap(EndCapStyle.Round);
            canvas.SetStrokeJoint(JointStyle.Round);
            canvas.BeginPath();
            canvas.MoveTo(cx - 3f, cy); canvas.LineTo(cx - 0.8f, cy + 2.3f); canvas.LineTo(cx + 3.2f, cy - 2.6f);
            canvas.Stroke();
            canvas.RestoreState();
        }
        else
        {
            canvas.SaveState();
            canvas.SetStrokeColor(Color.FromArgb(90, theme.BorderStrong.R, theme.BorderStrong.G, theme.BorderStrong.B));
            canvas.SetStrokeWidth(1f);
            canvas.BeginPath();
            canvas.RoundedRect(x + 0.5f, y + 0.5f, sz - 1f, sz - 1f, rad);
            canvas.Stroke();
            canvas.RestoreState();
        }
    }
}
