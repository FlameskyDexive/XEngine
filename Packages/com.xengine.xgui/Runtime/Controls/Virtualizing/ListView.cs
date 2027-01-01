using System;
using System.Runtime.CompilerServices;
using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.Runtime.UI;

/// <summary>
/// Virtualized one-dimensional list. Only the items near the viewport are instantiated; the rest of
/// the data source is represented by their sizes, so a list of 100,000 items costs a dozen GameObjects.
/// Items may differ in template, size and gap, be laid out in any of the four directions, and change
/// size at runtime. Sit it next to a <see cref="ScrollRect"/> (required), bind it with
/// <see cref="Init"/>, and take instances with <see cref="NewItem"/> from the callback.
/// </summary>
[AddComponentMenu("UI/List View")]
[ComponentIcon("")]
[RequireComponent(typeof(ScrollRect))]
public sealed class ListView : ItemsView
{
    /// <summary>Direction item 0, item 1, ... are laid out in.</summary>
    public enum ArrangeType
    {
        TopToBottom,
        BottomToTop,
        LeftToRight,
        RightToLeft,
    }

    [SerializeField] private ArrangeType _arrangeType = ArrangeType.TopToBottom;
    /// <summary>Direction items are laid out in. Changing it at runtime re-anchors the content and rebuilds the live items.</summary>
    public ArrangeType Arrange
    {
        get => _arrangeType;
        set
        {
            if (_arrangeType == value) return;
            _arrangeType = value;
            if (!IsInitialized) return;
            ApplyArrangeToContent();
            RecycleAllShown();
            UpdateContentSize();
            JumpToStart();
        }
    }

    [SerializeField] private float _paddingStart;
    /// <summary>Space before the first item along <see cref="Arrange"/>.</summary>
    public float PaddingStart
    {
        get => _paddingStart;
        set { _paddingStart = Maths.Max(0f, value); if (IsInitialized) UpdateLayout(force: true); }
    }

    [SerializeField] private float _paddingEnd;
    /// <summary>Space after the last item along <see cref="Arrange"/>.</summary>
    public float PaddingEnd
    {
        get => _paddingEnd;
        set { _paddingEnd = Maths.Max(0f, value); if (IsInitialized) UpdateLayout(force: true); }
    }

    [SerializeField] private float _recycleDistance = 50f;
    /// <summary>
    /// How far past the viewport edge an item may go before it is recycled, and how far before entering
    /// the viewport it is created. Larger values hide instantiation behind the scroll.
    /// </summary>
    public float RecycleDistance { get => _recycleDistance; set => _recycleDistance = Maths.Max(0f, value); }

    [SerializeField] private float _defaultItemSize = 100f;
    /// <summary>Main-axis size assumed for items of a template that has not been measured yet and reports no size.</summary>
    public float DefaultItemSize { get => _defaultItemSize; set => _defaultItemSize = Maths.Max(0f, value); }

    [SerializeIgnore] private readonly ItemPositionManager _positions = new();
    [SerializeIgnore] private Func<ListView, int, ListItem?>? _onGetItemByIndex;
    [SerializeIgnore] private int _itemCount;
    [SerializeIgnore] private float _lastOffset = float.NaN;
    [SerializeIgnore] private float _lastExtent = float.NaN;

    /// <summary>Number of items in the data source.</summary>
    public int ItemCount => _itemCount;

    /// <summary>True while items are stacked along Y.</summary>
    public bool IsVertical => _arrangeType is ArrangeType.TopToBottom or ArrangeType.BottomToTop;

    /// <summary>Where the viewport starts, in content coordinates measured along <see cref="Arrange"/> from the first item.</summary>
    public float ScrollOffset => Content != null ? ScrollSign * GetAxis(Content.AnchoredPosition) : 0f;

    /// <summary>Extent of every item, gap and padding along <see cref="Arrange"/>.</summary>
    public float TotalSize => (float)_positions.TotalSize + _paddingStart + _paddingEnd;

    /// <summary>Index of the first live item, or -1 when nothing is live.</summary>
    public int FirstShownItemIndex => ShownItemCount > 0 ? ShownAt(0)!.Index : -1;

    /// <summary>Index of the last live item, or -1 when nothing is live.</summary>
    public int LastShownItemIndex => ShownItemCount > 0 ? ShownAt(ShownItemCount - 1)!.Index : -1;

    /// <summary>Size recorded for the item (reported, template default or <see cref="DefaultItemSize"/>).</summary>
    public float GetItemSize(int itemIndex) => _positions.GetSize(itemIndex);

    private int AxisIndex => IsVertical ? 1 : 0;

    // TopToBottom and RightToLeft start at the max side of their axis, so the viewport start is the
    // content's anchored coordinate; the other two start at the min side, so it is the negation.
    private int ScrollSign => _arrangeType is ArrangeType.TopToBottom or ArrangeType.RightToLeft ? 1 : -1;

    /// <summary>
    /// Binds the data source. <paramref name="onGetItemByIndex"/> is called whenever an item enters the
    /// window: take an instance with <see cref="NewItem"/>, fill it, and return it (null for no item).
    /// </summary>
    public void Init(int itemCount, Func<ListView, int, ListItem?> onGetItemByIndex)
    {
        ArgumentNullException.ThrowIfNull(onGetItemByIndex);
        _onGetItemByIndex = onGetItemByIndex;
        AttachToScrollRect();
        RefreshScrollRectTargets();
        if (ScrollRectView == null || Content == null) { _onGetItemByIndex = null; return; }

        RecycleAllShown();
        _itemCount = Maths.Max(0, itemCount);
        BuildPools();
        _positions.Reset(_itemCount, TemplateDefaultSize());
        ApplyArrangeToContent();
        UpdateContentSize();
        SetInitialized(true);
        JumpToStart();
    }

    /// <summary>
    /// Size unseen items are assumed to have: the first template's default along the arrange axis, so
    /// a one-template list lays its first window out correctly before anything was measured.
    /// </summary>
    private float TemplateDefaultSize()
    {
        for (int i = 0; i < ItemTemplates.Count; i++)
        {
            ItemTemplateData template = ItemTemplates[i];
            if (template.HasSource) return GetAxis(template.ResolveDefaultSize());
        }
        return _defaultItemSize;
    }

    /// <summary>
    /// Changes the number of items at runtime. With <paramref name="resetPosition"/> the view returns to
    /// the first item; otherwise it keeps the scroll position and only items beyond the new count are recycled.
    /// </summary>
    public void SetItemCount(int itemCount, bool resetPosition = true)
    {
        if (!IsInitialized) return;
        _itemCount = Maths.Max(0, itemCount);
        _positions.SetCount(_itemCount);
        UpdateContentSize();
        if (resetPosition) { RecycleAllShown(); JumpToStart(); }
        else { MarkItemsDirty(); UpdateLayout(force: true); }
    }

    /// <summary>Sets the size of an item before it is measured (items that are never shown still reserve their room) and reflows right away.</summary>
    public void SetItemSize(int itemIndex, float size)
    {
        if (!IsInitialized || (uint)itemIndex >= (uint)_itemCount) return;
        size = Maths.Max(0f, size);
        _positions.SetSize(itemIndex, size, GapOf(itemIndex));
        ListItem? item = GetShownItem(itemIndex);
        if (item != null)
        {
            // Write the rect too, so the pass's measurement does not read the previous size back.
            item.Size = size;
            RectTransform rt = item.RectTransform;
            Float2 current = rt.SizeDelta;
            rt.SizeDelta = AxisIndex == 0 ? new Float2(size, current.Y) : new Float2(current.X, size);
        }
        UpdateLayout(force: true);
    }

    /// <summary>Re-reads the size of a live item that changed on its own (a fitter resized it) and reflows what follows.</summary>
    public void NotifyItemSizeChanged(int itemIndex)
    {
        if (!IsInitialized) return;
        ListItem? item = GetShownItem(itemIndex);
        if (item == null) return;
        MeasureItem(item);
        UpdateLayout(force: true);
    }

    /// <summary>
    /// Scroll position along <see cref="Arrange"/> as a fraction of the scrollable extent, where 0 is the
    /// first item and 1 the last, whatever the direction (the ScrollRect's own normalized axes follow
    /// the content's min/max edges instead, so they run backwards for BottomToTop and RightToLeft).
    /// </summary>
    public float NormalizedPosition
    {
        get
        {
            float extent = ScrollableExtent();
            if (extent <= 0.01f) return 0f;
            return Maths.Clamp(ScrollOffset / extent, 0f, 1f);
        }
        set
        {
            float extent = ScrollableExtent();
            JumpToOffset(Maths.Clamp(value, 0f, 1f) * extent);
        }
    }

    /// <summary>Puts the viewport start at <paramref name="offset"/> (content coordinates along <see cref="Arrange"/>) without animation.</summary>
    private void JumpToOffset(float offset)
    {
        if (ScrollRectView == null || _content == null) return;
        EnsureContentRect();
        Float2 position = _content.AnchoredPosition;
        float along = ScrollSign * offset;
        position = AxisIndex == 0 ? new Float2(along, position.Y) : new Float2(position.X, along);
        ScrollRectView.MoveContentTo(position);
        UpdateLayout(force: true);
    }

    private float ScrollableExtent()
    {
        if (_viewport == null) return 0f;
        float extent = TotalSize - GetAxis(_viewport.ComputedRect.Size);
        return Maths.Max(0f, extent);
    }

    protected override ListItem? RequestItem(int itemIndex) => _onGetItemByIndex?.Invoke(this, itemIndex);

    [HotPath]
    protected override void FramePass() => UpdateLayout(force: false);

    /// <summary>Runs the layout pass right now instead of waiting for LateUpdate.</summary>
    internal void LayoutNow(bool force) => UpdateLayout(force);

    [HotPath]
    private void UpdateLayout(bool force)
    {
        if (_content == null || _viewport == null) return;
        float offset = ScrollOffset;
        float extent = GetAxis(_viewport.ComputedRect.Size);
        if (!force && !ItemsDirty && offset == _lastOffset && extent == _lastExtent) return;
        _lastOffset = offset;
        _lastExtent = extent;

        // Items the callback sized differently from the template default change the window's extent,
        // so run again right away while new items keep appearing (bounded).
        bool created;
        int iterations = 0;
        do
        {
            created = false;
            MeasureShownItems();
            RecycleOutsideWindow(offset, extent);
            created = CreateInsideWindow(offset, extent);
            PositionShownItems();
            UpdateContentSize();
        }
        while (created && ++iterations < 4);

        // Fresh instances may still be resized by a fitter in this frame's layout pass: look once more next frame.
        _itemsDirty = created;
    }

    private float GapOf(int itemIndex)
    {
        ListItem? item = GetShownItem(itemIndex);
        return item != null ? GetAxis(item.Padding) : _positions.GetGap(itemIndex);
    }

    private void MeasureItem(ListItem item)
    {
        float actual = GetAxis(item.RectTransform.SizeDelta);
        if (MathF.Abs(actual - item.Size) < 0.01f) return;
        item.Size = actual;
        _positions.SetSize(item.Index, actual, GetAxis(item.Padding));
    }

    private void MeasureShownItems()
    {
        for (int i = 0; i < ShownItemCount; i++) MeasureItem(ShownAt(i)!);
    }

    private void RecycleOutsideWindow(float offset, float extent)
    {
        float windowStart = offset - _recycleDistance;
        float windowEnd = offset + extent + _recycleDistance;
        for (int i = ShownItemCount - 1; i >= 0; i--)
        {
            ListItem item = ShownAt(i)!;
            int index = item.Index;
            if (index >= _itemCount) { RecycleItem(item); continue; }
            double start = _paddingStart + _positions.GetStart(index);
            double end = start + _positions.GetSize(index);
            // Inclusive bounds: an item ending exactly at the window start is already fully outside.
            if (end <= windowStart || start >= windowEnd) RecycleItem(item);
        }
    }

    private bool CreateInsideWindow(float offset, float extent)
    {
        if (_itemCount == 0) return false;
        double windowStart = offset - _recycleDistance;
        double windowEnd = offset + extent + _recycleDistance;
        int first = _positions.GetIndexAt(windowStart - _paddingStart);
        int last = _positions.GetIndexAt(windowEnd - _paddingStart);
        if (last >= _itemCount) last = _itemCount - 1;
        else if (last > first && _paddingStart + _positions.GetStart(last) >= windowEnd)
            last--; // an item starting exactly at the window end is invisible: keep it out, like RecycleOutsideWindow does
        bool created = false;
        for (int index = first; index <= last; index++)
        {
            if (FindShown(index) >= 0) continue;
            created |= ShowItem(index);
        }
        return created;
    }

    private bool ShowItem(int index)
    {
        ListItem? item = RequestItem(index);
        if (item == null) return false;
        if (item.Index >= 0)
        {
            ReportLiveItemReturned(index);
            return false;
        }

        item.Index = index;
        ItemPool? pool = FindPoolOf(item);
        if (!_positions.IsSizeKnown(index))
        {
            Float2 templateSize = pool != null ? pool.Template.ResolveDefaultSize() : new Float2(_defaultItemSize, _defaultItemSize);
            _positions.SetSize(index, GetAxis(templateSize), GetAxis(item.Padding));
        }
        item.Size = _positions.GetSize(index);
        InsertShown(item);
        return true;
    }

    private void PositionShownItems()
    {
        int axis = AxisIndex;
        int sign = ScrollSign;
        for (int i = 0; i < ShownItemCount; i++)
        {
            ListItem item = ShownAt(i)!;
            RectTransform rt = item.RectTransform;
            ApplyItemAnchors(rt);
            double start = _paddingStart + _positions.GetStart(item.Index) + GetAxis(item.StartPosOffset);
            Float2 position = rt.AnchoredPosition;
            float along = -sign * (float)start;
            float across = GetAxis(item.StartPosOffset, 1 - axis);
            rt.AnchoredPosition = axis == 0 ? new Float2(along, across) : new Float2(across, along);
            Float2 size = rt.SizeDelta;
            float main = item.Size;
            float recorded = GetAxis(size);
            if (MathF.Abs(recorded - main) >= 0.01f)
                rt.SizeDelta = axis == 0 ? new Float2(main, size.Y) : new Float2(size.X, main);
        }
    }

    private void ApplyItemAnchors(RectTransform rt)
    {
        Float2 anchorMin, anchorMax, pivot;
        switch (_arrangeType)
        {
            case ArrangeType.TopToBottom:
                anchorMin = new Float2(0f, 1f); anchorMax = new Float2(1f, 1f); pivot = new Float2(0.5f, 1f);
                break;
            case ArrangeType.BottomToTop:
                anchorMin = new Float2(0f, 0f); anchorMax = new Float2(1f, 0f); pivot = new Float2(0.5f, 0f);
                break;
            case ArrangeType.LeftToRight:
                anchorMin = new Float2(0f, 0f); anchorMax = new Float2(0f, 1f); pivot = new Float2(0f, 0.5f);
                break;
            default:
                anchorMin = new Float2(1f, 0f); anchorMax = new Float2(1f, 1f); pivot = new Float2(1f, 0.5f);
                break;
        }

        if (rt.AnchorMin == anchorMin && rt.AnchorMax == anchorMax && rt.Pivot == pivot) return;
        rt.AnchorMin = anchorMin;
        rt.AnchorMax = anchorMax;
        rt.Pivot = pivot;
        Float2 size = rt.SizeDelta;
        Float2 position = rt.AnchoredPosition;
        rt.SizeDelta = AxisIndex == 0 ? new Float2(size.X, 0f) : new Float2(0f, size.Y);
        rt.AnchoredPosition = AxisIndex == 0 ? new Float2(position.X, 0f) : new Float2(0f, position.Y);
    }

    private void ApplyArrangeToContent()
    {
        if (_content == null || ScrollRectView == null) return;
        Float2 anchor = _arrangeType switch
        {
            ArrangeType.TopToBottom => new Float2(0f, 1f),
            ArrangeType.BottomToTop => new Float2(0f, 0f),
            ArrangeType.LeftToRight => new Float2(0f, 1f),
            _ => new Float2(1f, 1f),
        };
        _content.AnchorMin = anchor;
        _content.AnchorMax = anchor;
        _content.Pivot = anchor;
        _content.AnchoredPosition = Float2.Zero;
        ScrollRectView.Horizontal = !IsVertical;
        ScrollRectView.Vertical = IsVertical;
        _lastOffset = float.NaN;
        _lastExtent = float.NaN;
    }

    private void UpdateContentSize()
    {
        if (_content == null) return;
        float total = TotalSize;
        Float2 size = _content.SizeDelta;
        float main = GetAxis(size);
        float across = GetAxis(size, 1 - AxisIndex);
        if (_viewport != null)
        {
            float viewportAcross = GetAxis(_viewport.ComputedRect.Size, 1 - AxisIndex);
            if (viewportAcross > 0.01f) across = viewportAcross;
        }
        if (MathF.Abs(main - total) < 0.01f && MathF.Abs(GetAxis(size, 1 - AxisIndex) - across) < 0.01f) return;
        size = AxisIndex == 0 ? new Float2(total, across) : new Float2(across, total);
        _content.SizeDelta = size;
        EnsureContentRect();
    }

    /// <summary>Puts the first item at the viewport start without animation and lays the window out right away.</summary>
    private void JumpToStart() => JumpToOffset(0f);

    private float GetAxis(Float2 v) => AxisIndex == 0 ? v.X : v.Y;

    private static float GetAxis(Float2 v, int axis) => axis == 0 ? v.X : v.Y;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ReportLiveItemReturned(int index) =>
        Debug.LogError($"[ListView] '{Name}': the item callback for index {index} returned an instance that is already on screen. Take a new one with NewItem.");
}
