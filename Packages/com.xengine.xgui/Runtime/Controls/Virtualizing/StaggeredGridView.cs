using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.Runtime.UI;

/// <summary>
/// Virtualized staggered (masonry / waterfall) grid. Items share a cross-axis lane size across
/// <see cref="GroupCount"/> columns (vertical) or rows (horizontal) while varying freely along the
/// scroll axis. Each group tracks its own O(log n) Fenwick tree so variable-size reflows and scrolling
/// stay fast at tens of thousands of items. New items are placed into the currently shortest group.
/// Sit it next to a <see cref="ScrollRect"/> (required), bind it with <see cref="Init"/>, and take
/// instances with <see cref="ItemsView.NewItem"/> from the callback.
/// </summary>
[AddComponentMenu("UI/Staggered Grid View")]
[ComponentIcon("")]
[RequireComponent(typeof(ScrollRect))]
public sealed class StaggeredGridView : ItemsView
{
    /// <summary>Direction items progress along the scroll axis.</summary>
    public enum ArrangeType
    {
        TopToBottom,
        BottomToTop,
        LeftToRight,
        RightToLeft,
    }

    private sealed class GroupState
    {
        public readonly ItemPositionManager Positions = new();
        public readonly List<int> ItemIndices = new();
    }

    [SerializeField] private ArrangeType _arrangeType = ArrangeType.TopToBottom;
    /// <summary>Direction items flow along the scroll axis.</summary>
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

    [SerializeField] private int _groupCount = 2;
    /// <summary>Number of columns (vertical arrange) or rows (horizontal arrange). Minimum 1.</summary>
    public int GroupCount
    {
        get => _groupCount;
        set
        {
            int clamped = Math.Max(1, value);
            if (_groupCount == clamped) return;
            _groupCount = clamped;
            if (!IsInitialized) return;
            RebuildGroups();
        }
    }

    [SerializeField] private float _itemCrossSize;
    /// <summary>Cross-axis size of each lane (column width or row height). Zero auto-fits evenly across the viewport.</summary>
    public float ItemCrossSize
    {
        get => _itemCrossSize;
        set
        {
            float clamped = Maths.Max(0f, value);
            if (MathF.Abs(_itemCrossSize - clamped) < 1e-4f) return;
            _itemCrossSize = clamped;
            if (IsInitialized) UpdateLayout(force: true);
        }
    }

    [SerializeField] private float _paddingStart;
    /// <summary>Space before the first item of each group along the scroll axis.</summary>
    public float PaddingStart
    {
        get => _paddingStart;
        set { _paddingStart = Maths.Max(0f, value); if (IsInitialized) UpdateLayout(force: true); }
    }

    [SerializeField] private float _paddingEnd;
    /// <summary>Space after the tallest/longest group along the scroll axis.</summary>
    public float PaddingEnd
    {
        get => _paddingEnd;
        set { _paddingEnd = Maths.Max(0f, value); if (IsInitialized) UpdateLayout(force: true); }
    }

    [SerializeField] private float _crossPaddingStart;
    /// <summary>Leading margin across the scroll axis (left for vertical, top for horizontal).</summary>
    public float CrossPaddingStart
    {
        get => _crossPaddingStart;
        set { _crossPaddingStart = Maths.Max(0f, value); if (IsInitialized) UpdateLayout(force: true); }
    }

    [SerializeField] private float _crossPaddingEnd;
    /// <summary>Trailing margin across the scroll axis (right for vertical, bottom for horizontal).</summary>
    public float CrossPaddingEnd
    {
        get => _crossPaddingEnd;
        set { _crossPaddingEnd = Maths.Max(0f, value); if (IsInitialized) UpdateLayout(force: true); }
    }

    [SerializeField] private float _crossSpacing = 8f;
    /// <summary>Gap between adjacent groups across the scroll axis.</summary>
    public float CrossSpacing
    {
        get => _crossSpacing;
        set { _crossSpacing = Maths.Max(0f, value); if (IsInitialized) UpdateLayout(force: true); }
    }

    [SerializeField] private float _mainSpacing = 8f;
    /// <summary>Base gap between consecutive items within the same group along the scroll axis (added to each item's own padding).</summary>
    public float MainSpacing
    {
        get => _mainSpacing;
        set
        {
            float clamped = Maths.Max(0f, value);
            if (MathF.Abs(_mainSpacing - clamped) < 1e-4f) return;
            _mainSpacing = clamped;
            if (IsInitialized) RebuildGroups();
        }
    }

    [SerializeField] private float _recycleDistance = 50f;
    /// <summary>Margin past the viewport edges before items are recycled or pre-created.</summary>
    public float RecycleDistance { get => _recycleDistance; set => _recycleDistance = Maths.Max(0f, value); }

    [SerializeField] private float _defaultItemSize = 100f;
    /// <summary>Main-axis fallback size for unmeasured items when no template specifies one.</summary>
    public float DefaultItemSize { get => _defaultItemSize; set => _defaultItemSize = Maths.Max(0f, value); }

    [SerializeIgnore] private float[]? _customGroupOffsets;
    /// <summary>
    /// Optional explicit cross-axis start offsets for each group, relative to the cross-start edge of
    /// the content (ignoring <see cref="CrossPaddingStart"/> / <see cref="CrossSpacing"/> for indices present).
    /// Set null to restore even spacing.
    /// </summary>
    public float[]? CustomGroupOffsets
    {
        get => _customGroupOffsets;
        set
        {
            _customGroupOffsets = value;
            if (IsInitialized) UpdateLayout(force: true);
        }
    }

    [SerializeIgnore] private Func<StaggeredGridView, int, ListItem?>? _onGetItemByIndex;
    [SerializeIgnore] private GroupState[] _groups = Array.Empty<GroupState>();
    [SerializeIgnore] private int[] _itemGroup = Array.Empty<int>();
    [SerializeIgnore] private int[] _itemIndexInGroup = Array.Empty<int>();
    [SerializeIgnore] private bool[] _itemSizeKnown = Array.Empty<bool>();
    [SerializeIgnore] private int _itemCount;
    [SerializeIgnore] private float _lastOffset = float.NaN;
    [SerializeIgnore] private float _lastExtent = float.NaN;
    [SerializeIgnore] private float _lastCrossExtent = float.NaN;
    [SerializeIgnore] private bool _scrollAnimating;
    [SerializeIgnore] private double _scrollStartOffset;
    [SerializeIgnore] private double _scrollTargetOffset;
    [SerializeIgnore] private float _scrollDuration;
    [SerializeIgnore] private float _scrollElapsed;
    [SerializeIgnore] private int _pendingCreateGroup = -1;
    [SerializeIgnore] private int _pendingCreateIndexInGroup = -1;

    /// <summary>Total number of items in the data source.</summary>
    public int ItemCount => _itemCount;

    /// <summary>True while items flow vertically (columns side by side).</summary>
    public bool IsVertical => _arrangeType is ArrangeType.TopToBottom or ArrangeType.BottomToTop;

    /// <summary>True while a <see cref="ScrollToItem"/> animation is moving the content.</summary>
    public bool IsAutoScrolling => _scrollAnimating;

    /// <summary>Current scroll offset measured along <see cref="Arrange"/> from the content start edge.</summary>
    public float ScrollOffset => Content != null ? ScrollSign * GetAxis(Content.AnchoredPosition) : 0f;

    /// <summary>Maximum group length plus start and end padding along <see cref="Arrange"/>.</summary>
    public float TotalSize
    {
        get
        {
            double maxGroup = 0d;
            for (int i = 0; i < _groups.Length; i++)
            {
                double g = _groups[i].Positions.TotalSize;
                if (g > maxGroup) maxGroup = g;
            }
            return (float)maxGroup + _paddingStart + _paddingEnd;
        }
    }

    /// <summary>Direction-aware normalized scroll position along <see cref="Arrange"/> [0, 1].</summary>
    public float NormalizedPosition
    {
        get
        {
            float extent = ScrollableExtent();
            return extent > 0.01f ? Maths.Clamp(ScrollOffset / extent, 0f, 1f) : 0f;
        }
        set
        {
            float clamped = Maths.Clamp(value, 0f, 1f);
            JumpToOffset(clamped * ScrollableExtent());
            // Tail items revealed at the end may report real sizes different from defaults.
            for (int i = 0; i < 2 && clamped >= 1f; i++)
            {
                float updatedExtent = ScrollableExtent();
                if (MathF.Abs(updatedExtent - ScrollOffset) <= 0.01f) break;
                JumpToOffset(updatedExtent);
            }
        }
    }

    /// <summary>Lowest live item index, or -1 when nothing is visible.</summary>
    public int FirstShownItemIndex => ShownItemCount > 0 ? ShownAt(0)!.Index : -1;

    /// <summary>Highest live item index, or -1 when nothing is visible.</summary>
    public int LastShownItemIndex => ShownItemCount > 0 ? ShownAt(ShownItemCount - 1)!.Index : -1;

    /// <summary>Current effective cross-axis size of each lane.</summary>
    public float EffectiveItemCrossSize
    {
        get
        {
            if (_itemCrossSize > 0f) return _itemCrossSize;
            float vpCross = _viewport != null ? GetAxis(_viewport.ComputedRect.Size, 1 - AxisIndex) : 0f;
            if (vpCross <= 0.01f) return _defaultItemSize;
            float avail = vpCross - _crossPaddingStart - _crossPaddingEnd - (_groupCount - 1) * _crossSpacing;
            return Maths.Max(1f, avail / _groupCount);
        }
    }

    private int AxisIndex => IsVertical ? 1 : 0;
    private int ScrollSign => _arrangeType is ArrangeType.TopToBottom or ArrangeType.RightToLeft ? 1 : -1;

    /// <summary>
    /// Binds the data source. <paramref name="onGetItemByIndex"/> receives <c>(view, itemIndex)</c>;
    /// take an instance with <see cref="ItemsView.NewItem"/>, populate it, and return it.
    /// </summary>
    public void Init(int itemCount, Func<StaggeredGridView, int, ListItem?> onGetItemByIndex)
    {
        ArgumentNullException.ThrowIfNull(onGetItemByIndex);
        _onGetItemByIndex = onGetItemByIndex;
        AttachToScrollRect();
        RefreshScrollRectTargets();
        if (ScrollRectView == null || Content == null) { _onGetItemByIndex = null; return; }

        _scrollAnimating = false;
        RecycleAllShown();
        BuildPools();
        ResetAndAssign(Math.Max(0, itemCount), preservedSizes: null, preservedGaps: null);
        ApplyArrangeToContent();
        UpdateContentSize();
        SetInitialized(true);
        JumpToStart();
    }

    /// <summary>Changes the number of items at runtime; appends go to the shortest groups when preserving positions.</summary>
    public void SetItemCount(int itemCount, bool resetPosition = true)
    {
        if (!IsInitialized) return;
        int next = Math.Max(0, itemCount);
        if (resetPosition)
        {
            RecycleAllShown();
            ResetAndAssign(next, preservedSizes: null, preservedGaps: null);
            UpdateContentSize();
            JumpToStart();
            return;
        }

        ResizeAssignments(next);
        UpdateContentSize();
        MarkItemsDirty();
        UpdateLayout(force: true);
    }

    /// <summary>
    /// Re-runs shortest-group placement across all items while keeping every already known size and gap.
    /// Call after changing <see cref="GroupCount"/> or when you want to rebalance after large resizes.
    /// </summary>
    public void RebuildGroups()
    {
        if (!IsInitialized) return;
        float[] sizes = new float[_itemCount];
        float[] gaps = new float[_itemCount];
        Array.Fill(sizes, -1f);
        for (int g = 0; g < _groups.Length; g++)
        {
            GroupState group = _groups[g];
            for (int k = 0; k < group.ItemIndices.Count; k++)
            {
                int idx = group.ItemIndices[k];
                if (_itemSizeKnown[idx])
                {
                    sizes[idx] = group.Positions.GetSize(k);
                    gaps[idx] = group.Positions.GetGap(k);
                }
            }
        }

        RecycleAllShown();
        ResetAndAssign(_itemCount, sizes, gaps);
        UpdateContentSize();
        UpdateLayout(force: true);
    }

    /// <summary>Sets the main-axis size of <paramref name="itemIndex"/> (even if off screen) and reflows its group immediately.</summary>
    public void SetItemSize(int itemIndex, float size)
    {
        if (!IsInitialized || (uint)itemIndex >= (uint)_itemCount) return;
        size = Maths.Max(0f, size);
        int g = _itemGroup[itemIndex];
        int k = _itemIndexInGroup[itemIndex];
        float gap = GapOf(itemIndex, g, k);
        _groups[g].Positions.SetSize(k, size, gap);
        _itemSizeKnown[itemIndex] = true;

        ListItem? shown = GetShownItem(itemIndex);
        if (shown != null)
        {
            shown.Size = size;
            RectTransform rt = shown.RectTransform;
            Float2 cur = rt.SizeDelta;
            rt.SizeDelta = AxisIndex == 0 ? new Float2(size, cur.Y) : new Float2(cur.X, size);
        }
        UpdateLayout(force: true);
    }

    /// <summary>Re-reads the main-axis size of a live item that resized itself and reflows its group.</summary>
    public void NotifyItemSizeChanged(int itemIndex)
    {
        if (!IsInitialized) return;
        ListItem? item = GetShownItem(itemIndex);
        if (item == null) return;
        MeasureItem(item);
        UpdateLayout(force: true);
    }

    /// <summary>Recorded main-axis size of <paramref name="itemIndex"/>.</summary>
    public float GetItemSize(int itemIndex)
    {
        if ((uint)itemIndex >= (uint)_itemCount) return _defaultItemSize;
        return _groups[_itemGroup[itemIndex]].Positions.GetSize(_itemIndexInGroup[itemIndex]);
    }

    /// <summary>Group (column or row) index assigned to <paramref name="itemIndex"/>, or -1 if invalid.</summary>
    public int GetItemGroupIndex(int itemIndex) => (uint)itemIndex < (uint)_itemCount ? _itemGroup[itemIndex] : -1;

    /// <summary>Position of <paramref name="itemIndex"/> inside its assigned group, or -1 if invalid.</summary>
    public int GetItemIndexInGroup(int itemIndex) => (uint)itemIndex < (uint)_itemCount ? _itemIndexInGroup[itemIndex] : -1;

    /// <summary>Number of items currently assigned to <paramref name="groupIndex"/>.</summary>
    public int GetGroupItemCount(int groupIndex) =>
        (uint)groupIndex < (uint)_groups.Length ? _groups[groupIndex].ItemIndices.Count : 0;

    /// <summary>Total length (excluding outer padding) of <paramref name="groupIndex"/>.</summary>
    public float GetGroupTotalSize(int groupIndex) =>
        (uint)groupIndex < (uint)_groups.Length ? (float)_groups[groupIndex].Positions.TotalSize : 0f;

    /// <summary>Main-axis start position of <paramref name="itemIndex"/> including <see cref="PaddingStart"/>.</summary>
    public float GetItemStart(int itemIndex)
    {
        if ((uint)itemIndex >= (uint)_itemCount) return 0f;
        return (float)ItemStart(_itemGroup[itemIndex], _itemIndexInGroup[itemIndex]);
    }

    /// <summary>Main-axis end position of <paramref name="itemIndex"/> (gap excluded).</summary>
    public float GetItemEnd(int itemIndex)
    {
        if ((uint)itemIndex >= (uint)_itemCount) return 0f;
        return (float)ItemEnd(_itemGroup[itemIndex], _itemIndexInGroup[itemIndex]);
    }

    /// <summary>True when <paramref name="itemIndex"/> overlaps the visible main-axis range.</summary>
    public bool IsItemInViewport(int itemIndex)
    {
        if (!IsInitialized || _viewport == null || (uint)itemIndex >= (uint)_itemCount) return false;
        double start = ItemStart(_itemGroup[itemIndex], _itemIndexInGroup[itemIndex]);
        double end = ItemEnd(_itemGroup[itemIndex], _itemIndexInGroup[itemIndex]);
        float offset = ScrollOffset;
        float extent = GetAxis(_viewport.ComputedRect.Size);
        return end > offset && start < offset + extent;
    }

    /// <summary>Scrolls smoothly so <paramref name="itemIndex"/> starts <paramref name="offset"/> pixels past the viewport start edge.</summary>
    public void ScrollToItem(int itemIndex, float offset = 0f, float duration = 0.3f)
    {
        if (!IsInitialized || ScrollRectView == null || (uint)itemIndex >= (uint)_itemCount) return;
        if (duration <= 0f)
        {
            JumpToItem(itemIndex, offset);
            return;
        }

        _scrollStartOffset = ScrollOffset;
        _scrollTargetOffset = ClampScroll(ItemStart(_itemGroup[itemIndex], _itemIndexInGroup[itemIndex]) + offset);
        _scrollDuration = duration;
        _scrollElapsed = 0f;
        _scrollAnimating = true;
        ScrollRectView.Velocity = Float2.Zero;
    }

    /// <summary>Jumps immediately so <paramref name="itemIndex"/> starts <paramref name="offset"/> pixels past the viewport start edge.</summary>
    public void JumpToItem(int itemIndex, float offset = 0f)
    {
        if (!IsInitialized || ScrollRectView == null || (uint)itemIndex >= (uint)_itemCount) return;
        _scrollAnimating = false;
        JumpToOffset((float)ClampScroll(ItemStart(_itemGroup[itemIndex], _itemIndexInGroup[itemIndex]) + offset));
    }

    /// <summary>First live item index and how far its start edge is past the viewport start edge.</summary>
    public void GetShownItemFirstIndexAndOffset(out int itemIndex, out float offset)
    {
        itemIndex = FirstShownItemIndex;
        if (itemIndex < 0)
        {
            offset = 0f;
            return;
        }
        offset = (float)(ScrollOffset - ItemStart(_itemGroup[itemIndex], _itemIndexInGroup[itemIndex]));
    }

    protected override ListItem? RequestItem(int itemIndex) => _onGetItemByIndex?.Invoke(this, itemIndex);

    protected override void OnUserMotionBegan() => _scrollAnimating = false;

    [HotPath]
    protected override void FramePass()
    {
        if (ScrollRectView != null) StepMotion(Time.UnscaledDeltaTime);
        UpdateLayout(force: false);
    }

    internal void LayoutNow(bool force) => UpdateLayout(force);

    private float TemplateDefaultSize()
    {
        for (int i = 0; i < ItemTemplates.Count; i++)
        {
            ItemTemplateData template = ItemTemplates[i];
            if (template.HasSource) return GetAxis(template.ResolveDefaultSize());
        }
        return _defaultItemSize;
    }

    private float TemplateDefaultGap()
    {
        for (int i = 0; i < ItemTemplates.Count; i++)
        {
            ItemTemplateData template = ItemTemplates[i];
            if (template.HasSource) return _mainSpacing + GetAxis(template.Padding);
        }
        return _mainSpacing;
    }

    private void EnsureGroupsAllocated()
    {
        if (_groups.Length == _groupCount) return;
        _groups = new GroupState[_groupCount];
        for (int i = 0; i < _groupCount; i++) _groups[i] = new GroupState();
    }

    private void ResetAndAssign(int itemCount, float[]? preservedSizes, float[]? preservedGaps)
    {
        EnsureGroupsAllocated();
        _itemCount = itemCount;
        _itemGroup = new int[itemCount];
        _itemIndexInGroup = new int[itemCount];
        _itemSizeKnown = new bool[itemCount];
        for (int g = 0; g < _groupCount; g++) _groups[g].ItemIndices.Clear();

        float defaultSize = TemplateDefaultSize();
        float defaultGap = TemplateDefaultGap();
        double[] totals = new double[_groupCount];

        for (int i = 0; i < itemCount; i++)
        {
            int bestGroup = 0;
            double bestTotal = totals[0];
            for (int g = 1; g < _groupCount; g++)
            {
                if (totals[g] < bestTotal)
                {
                    bestTotal = totals[g];
                    bestGroup = g;
                }
            }

            List<int> list = _groups[bestGroup].ItemIndices;
            int idxInGroup = list.Count;
            list.Add(i);
            _itemGroup[i] = bestGroup;
            _itemIndexInGroup[i] = idxInGroup;

            float itemSize = preservedSizes != null && preservedSizes[i] >= 0f ? preservedSizes[i] : defaultSize;
            float itemGap = preservedGaps != null && preservedSizes != null && preservedSizes[i] >= 0f
                ? preservedGaps[i]
                : defaultGap;
            totals[bestGroup] += itemSize + (double)itemGap;
        }

        for (int g = 0; g < _groupCount; g++)
        {
            GroupState group = _groups[g];
            int count = group.ItemIndices.Count;
            group.Positions.Reset(count, defaultSize);
            for (int k = 0; k < count; k++)
            {
                int idx = group.ItemIndices[k];
                if (preservedSizes != null && preservedSizes[idx] >= 0f)
                {
                    group.Positions.SetSize(k, preservedSizes[idx], preservedGaps![idx]);
                    _itemSizeKnown[idx] = true;
                }
                else if (defaultGap > 0f)
                {
                    group.Positions.SetSize(k, defaultSize, defaultGap);
                }
            }
        }
    }

    private void ResizeAssignments(int nextCount)
    {
        EnsureGroupsAllocated();
        int oldCount = _itemCount;
        if (nextCount == oldCount) return;

        if (nextCount < oldCount)
        {
            for (int g = 0; g < _groupCount; g++)
            {
                List<int> list = _groups[g].ItemIndices;
                int keep = list.Count;
                while (keep > 0 && list[keep - 1] >= nextCount) keep--;
                if (keep < list.Count)
                {
                    list.RemoveRange(keep, list.Count - keep);
                    _groups[g].Positions.SetCount(keep);
                }
            }
            Array.Resize(ref _itemGroup, nextCount);
            Array.Resize(ref _itemIndexInGroup, nextCount);
            Array.Resize(ref _itemSizeKnown, nextCount);
            _itemCount = nextCount;
            return;
        }

        Array.Resize(ref _itemGroup, nextCount);
        Array.Resize(ref _itemIndexInGroup, nextCount);
        Array.Resize(ref _itemSizeKnown, nextCount);
        int[] oldGroupCounts = new int[_groupCount];
        double[] totals = new double[_groupCount];
        for (int g = 0; g < _groupCount; g++)
        {
            oldGroupCounts[g] = _groups[g].ItemIndices.Count;
            totals[g] = _groups[g].Positions.TotalSize;
        }

        float defaultSize = TemplateDefaultSize();
        float defaultGap = TemplateDefaultGap();
        for (int i = oldCount; i < nextCount; i++)
        {
            int bestGroup = 0;
            double bestTotal = totals[0];
            for (int g = 1; g < _groupCount; g++)
            {
                if (totals[g] < bestTotal)
                {
                    bestTotal = totals[g];
                    bestGroup = g;
                }
            }

            List<int> list = _groups[bestGroup].ItemIndices;
            _itemGroup[i] = bestGroup;
            _itemIndexInGroup[i] = list.Count;
            list.Add(i);
            totals[bestGroup] += defaultSize + (double)defaultGap;
        }

        for (int g = 0; g < _groupCount; g++)
        {
            int newGroupCount = _groups[g].ItemIndices.Count;
            if (newGroupCount <= oldGroupCounts[g]) continue;
            _groups[g].Positions.SetCount(newGroupCount);
            if (defaultGap > 0f)
            {
                for (int k = oldGroupCounts[g]; k < newGroupCount; k++)
                    _groups[g].Positions.SetSize(k, defaultSize, defaultGap);
            }
        }
        _itemCount = nextCount;
    }

    private void StepMotion(float deltaTime)
    {
        if (!_scrollAnimating) return;
        _scrollElapsed += deltaTime;
        float linear = _scrollDuration <= 0f ? 1f : Maths.Clamp(_scrollElapsed / _scrollDuration, 0f, 1f);
        if (linear >= 1f)
        {
            double target = _scrollTargetOffset;
            _scrollAnimating = false;
            JumpToOffset((float)target);
            return;
        }
        float eased = 1f - (1f - linear) * (1f - linear) * (1f - linear);
        MoveTo(_scrollStartOffset + (_scrollTargetOffset - _scrollStartOffset) * eased);
    }

    private float ScrollableExtent()
    {
        if (_viewport == null) return 0f;
        return Maths.Max(0f, TotalSize - GetAxis(_viewport.ComputedRect.Size));
    }

    private double ClampScroll(double offset) => Maths.Clamp(offset, 0d, ScrollableExtent());

    private void JumpToStart() => JumpToOffset(0f);

    private void JumpToOffset(float offset)
    {
        if (ScrollRectView == null || _content == null) return;
        EnsureContentRect();
        MoveTo(offset);
        UpdateLayout(force: true);
    }

    private void MoveTo(double offset)
    {
        Float2 pos = _content!.AnchoredPosition;
        float along = ScrollSign * (float)offset;
        pos = AxisIndex == 0 ? new Float2(along, pos.Y) : new Float2(pos.X, along);
        ScrollRectView!.MoveContentTo(pos);
    }

    private double ItemStart(int groupIndex, int indexInGroup) =>
        _paddingStart + _groups[groupIndex].Positions.GetStart(indexInGroup);

    private double ItemEnd(int groupIndex, int indexInGroup) =>
        ItemStart(groupIndex, indexInGroup) + _groups[groupIndex].Positions.GetSize(indexInGroup);

    private float GapOf(int itemIndex, int groupIndex, int indexInGroup)
    {
        ListItem? item = GetShownItem(itemIndex);
        return item != null ? _mainSpacing + GetAxis(item.Padding) : _groups[groupIndex].Positions.GetGap(indexInGroup);
    }

    [HotPath]
    private void UpdateLayout(bool force)
    {
        if (_content == null || _viewport == null) return;
        float offset = ScrollOffset;
        float extent = GetAxis(_viewport.ComputedRect.Size);
        float crossExtent = GetAxis(_viewport.ComputedRect.Size, 1 - AxisIndex);
        if (!force && !ItemsDirty && offset == _lastOffset && extent == _lastExtent && crossExtent == _lastCrossExtent) return;
        _lastOffset = offset;
        _lastExtent = extent;
        _lastCrossExtent = crossExtent;

        bool created;
        int iterations = 0;
        do
        {
            MeasureShownItems();
            RecycleOutsideWindow(offset, extent);
            created = CreateInsideWindow(offset, extent);
            PositionShownItems();
            UpdateContentSize();
        }
        while (created && ++iterations < 4);

        _itemsDirty = created;
    }

    private void MeasureItem(ListItem item)
    {
        float actual = GetAxis(item.RectTransform.SizeDelta);
        if (MathF.Abs(actual - item.Size) < 0.01f) return;
        item.Size = actual;
        _itemSizeKnown[item.Index] = true;
        _groups[item.GroupIndex].Positions.SetSize(item.IndexInGroup, actual, _mainSpacing + GetAxis(item.Padding));
    }

    private void MeasureShownItems()
    {
        for (int i = 0; i < ShownItemCount; i++) MeasureItem(ShownAt(i)!);
    }

    private void RecycleOutsideWindow(float offset, float extent)
    {
        double winStart = offset - _recycleDistance;
        double winEnd = offset + extent + _recycleDistance;
        for (int i = ShownItemCount - 1; i >= 0; i--)
        {
            ListItem item = ShownAt(i)!;
            int index = item.Index;
            if ((uint)index >= (uint)_itemCount || item.GroupIndex < 0 || item.GroupIndex >= _groups.Length
                || item.GroupIndex != _itemGroup[index] || item.IndexInGroup != _itemIndexInGroup[index])
            {
                RecycleItem(item);
                continue;
            }
            double start = ItemStart(item.GroupIndex, item.IndexInGroup);
            double end = start + _groups[item.GroupIndex].Positions.GetSize(item.IndexInGroup);
            if (end <= winStart || start >= winEnd) RecycleItem(item);
        }
    }

    private bool CreateInsideWindow(float offset, float extent)
    {
        if (_itemCount == 0) return false;
        double winStart = offset - _recycleDistance;
        double winEnd = offset + extent + _recycleDistance;
        bool created = false;

        for (int g = 0; g < _groups.Length; g++)
        {
            GroupState group = _groups[g];
            int count = group.ItemIndices.Count;
            if (count == 0) continue;

            int first = group.Positions.GetIndexAt(winStart - _paddingStart);
            int last = group.Positions.GetIndexAt(winEnd - _paddingStart);
            if (first < 0) first = 0;
            if (last >= count) last = count - 1;
            while (first <= last && ItemEnd(g, first) <= winStart) first++;
            while (last >= first && ItemStart(g, last) >= winEnd) last--;
            if (first > last) continue;

            for (int k = first; k <= last; k++)
            {
                int index = group.ItemIndices[k];
                if (FindShown(index) >= 0) continue;
                created |= ShowItem(index, g, k);
            }
        }
        return created;
    }

    private bool ShowItem(int index, int groupIndex, int indexInGroup)
    {
        _pendingCreateGroup = groupIndex;
        _pendingCreateIndexInGroup = indexInGroup;
        ListItem? item;
        try { item = RequestItem(index); }
        finally { _pendingCreateGroup = -1; _pendingCreateIndexInGroup = -1; }
        if (item == null) return false;
        if (item.Index >= 0)
        {
            ReportLiveItemReturned(index);
            return false;
        }

        item.Index = index;
        item.Row = -1;
        item.Column = -1;
        item.GroupIndex = groupIndex;
        item.IndexInGroup = indexInGroup;
        ItemPool? pool = FindPoolOf(item);
        ItemPositionManager positions = _groups[groupIndex].Positions;
        if (!_itemSizeKnown[index])
        {
            float callbackSize = GetAxis(item.RectTransform.SizeDelta);
            float mainSize = callbackSize > 0f
                ? callbackSize
                : (pool != null ? GetAxis(pool.Template.ResolveDefaultSize()) : _defaultItemSize);
            positions.SetSize(indexInGroup, mainSize, _mainSpacing + GetAxis(item.Padding));
            _itemSizeKnown[index] = true;
        }
        item.Size = positions.GetSize(indexInGroup);
        InsertShown(item);
        return true;
    }

    private float GetGroupCrossOffset(int groupIndex, float crossSize)
    {
        if (_customGroupOffsets != null && (uint)groupIndex < (uint)_customGroupOffsets.Length)
            return _customGroupOffsets[groupIndex];
        return _crossPaddingStart + groupIndex * (crossSize + _crossSpacing);
    }

    private float ComputeTotalCrossSize(float crossSize)
    {
        if (_customGroupOffsets != null && _customGroupOffsets.Length > 0)
        {
            float maxEnd = 0f;
            int n = Math.Min(_groupCount, _customGroupOffsets.Length);
            for (int g = 0; g < n; g++)
            {
                float end = _customGroupOffsets[g] + crossSize;
                if (end > maxEnd) maxEnd = end;
            }
            for (int g = n; g < _groupCount; g++)
            {
                float end = _crossPaddingStart + g * (crossSize + _crossSpacing) + crossSize;
                if (end > maxEnd) maxEnd = end;
            }
            return maxEnd + _crossPaddingEnd;
        }
        return _crossPaddingStart + _crossPaddingEnd + _groupCount * crossSize + Math.Max(0, _groupCount - 1) * _crossSpacing;
    }

    private void PositionShownItems()
    {
        int axis = AxisIndex;
        int mainSign = -ScrollSign;
        float crossSign = IsVertical ? 1f : -1f;
        float crossSize = EffectiveItemCrossSize;
        Float2 anchor = ItemCornerAnchor();

        for (int i = 0; i < ShownItemCount; i++)
        {
            ListItem item = ShownAt(i)!;
            RectTransform rt = item.RectTransform;
            if (rt.AnchorMin != anchor || rt.AnchorMax != anchor || rt.Pivot != anchor)
            {
                rt.AnchorMin = anchor;
                rt.AnchorMax = anchor;
                rt.Pivot = anchor;
            }
            double start = ItemStart(item.GroupIndex, item.IndexInGroup) + GetAxis(item.StartPosOffset);
            float cross = crossSign * GetGroupCrossOffset(item.GroupIndex, crossSize) + GetAxis(item.StartPosOffset, 1 - axis);
            float along = mainSign * (float)start;
            rt.AnchoredPosition = axis == 0 ? new Float2(along, cross) : new Float2(cross, along);

            Float2 targetSize = axis == 0 ? new Float2(item.Size, crossSize) : new Float2(crossSize, item.Size);
            Float2 cur = rt.SizeDelta;
            if (MathF.Abs(cur.X - targetSize.X) >= 0.01f || MathF.Abs(cur.Y - targetSize.Y) >= 0.01f)
                rt.SizeDelta = targetSize;
        }
    }

    private Float2 ItemCornerAnchor() => _arrangeType switch
    {
        ArrangeType.TopToBottom => new Float2(0f, 1f),
        ArrangeType.BottomToTop => new Float2(0f, 0f),
        ArrangeType.LeftToRight => new Float2(0f, 1f),
        _ => new Float2(1f, 1f),
    };

    private void ApplyArrangeToContent()
    {
        if (_content == null || ScrollRectView == null) return;
        Float2 anchor = ItemCornerAnchor();
        _content.AnchorMin = anchor;
        _content.AnchorMax = anchor;
        _content.Pivot = anchor;
        _content.AnchoredPosition = Float2.Zero;
        ScrollRectView.Horizontal = !IsVertical;
        ScrollRectView.Vertical = IsVertical;
        _lastOffset = float.NaN;
        _lastExtent = float.NaN;
        _lastCrossExtent = float.NaN;
    }

    private void UpdateContentSize()
    {
        if (_content == null) return;
        float main = TotalSize;
        float crossSize = EffectiveItemCrossSize;
        float cross = ComputeTotalCrossSize(crossSize);
        if (_viewport != null)
        {
            float vpCross = GetAxis(_viewport.ComputedRect.Size, 1 - AxisIndex);
            if (vpCross > 0.01f) cross = MathF.Max(cross, vpCross);
        }
        Float2 cur = _content.SizeDelta;
        Float2 target = AxisIndex == 0 ? new Float2(main, cross) : new Float2(cross, main);
        if (MathF.Abs(cur.X - target.X) < 0.01f && MathF.Abs(cur.Y - target.Y) < 0.01f) return;
        _content.SizeDelta = target;
        EnsureContentRect();
    }

    private float GetAxis(Float2 v) => AxisIndex == 0 ? v.X : v.Y;
    private static float GetAxis(Float2 v, int axis) => axis == 0 ? v.X : v.Y;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ReportLiveItemReturned(int index) =>
        Debug.LogError($"[StaggeredGridView] '{Name}': the item callback for index {index} returned an instance that is already on screen. Take a new one with NewItem.");
}
