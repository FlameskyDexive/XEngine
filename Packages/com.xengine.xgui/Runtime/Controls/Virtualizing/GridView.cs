using System;
using System.Runtime.CompilerServices;
using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.Runtime.UI;

/// <summary>
/// Virtualized two-dimensional grid of uniform-size cells. Only the cells near the viewport exist as
/// GameObjects; every position is computed in O(1) from its row and column, so grids of 100,000 items
/// scroll, jump, and snap without O(n) bookkeeping. Sit it next to a <see cref="ScrollRect"/> (required),
/// bind it with <see cref="Init"/>, and take instances with <see cref="ItemsView.NewItem"/> from the callback.
/// </summary>
[AddComponentMenu("UI/Grid View")]
[ComponentIcon("")]
[RequireComponent(typeof(ScrollRect))]
public sealed class GridView : ItemsView
{
    /// <summary>Whether the grid fixes its column count (vertical growth) or row count (horizontal growth).</summary>
    public enum GridFixedType
    {
        ColumnCountFixed,
        RowCountFixed,
    }

    /// <summary>Corner item 0 starts from and the two directions indices advance along.</summary>
    public enum ArrangeType
    {
        TopLeftToBottomRight,
        BottomLeftToTopRight,
        TopRightToBottomLeft,
        BottomRightToTopLeft,
    }

    [SerializeField] private GridFixedType _fixedType = GridFixedType.ColumnCountFixed;
    /// <summary>Whether <see cref="FixedCount"/> specifies columns (vertical scroll) or rows (horizontal scroll).</summary>
    public GridFixedType FixedType
    {
        get => _fixedType;
        set
        {
            if (_fixedType == value) return;
            _fixedType = value;
            if (!IsInitialized) return;
            ApplyArrangeToContent();
            RecycleAllShown();
            UpdateContentSize();
            JumpToStart();
        }
    }

    [SerializeField] private int _fixedCount = 3;
    /// <summary>Number of columns (when <see cref="GridFixedType.ColumnCountFixed"/>) or rows (when <see cref="GridFixedType.RowCountFixed"/>). Minimum 1.</summary>
    public int FixedCount
    {
        get => _fixedCount;
        set
        {
            int clamped = Math.Max(1, value);
            if (_fixedCount == clamped) return;
            _fixedCount = clamped;
            if (!IsInitialized) return;
            RecycleAllShown();
            UpdateContentSize();
            UpdateLayout(force: true);
        }
    }

    [SerializeField] private ArrangeType _arrangeType = ArrangeType.TopLeftToBottomRight;
    /// <summary>Corner where item 0 sits and the directions rows and columns grow in.</summary>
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

    [SerializeField] private Float2 _itemSize;
    /// <summary>Cell width and height in design pixels. Zero on either axis uses the first template's authored size (falling back to 100).</summary>
    public Float2 ItemSize
    {
        get => _itemSize;
        set
        {
            Float2 clamped = new(Maths.Max(0f, value.X), Maths.Max(0f, value.Y));
            if (_itemSize == clamped) return;
            _itemSize = clamped;
            if (!IsInitialized) return;
            ResolveItemSize();
            UpdateContentSize();
            UpdateLayout(force: true);
        }
    }

    [SerializeField] private Float2 _itemPadding;
    /// <summary>Gap between adjacent cells along X (between columns) and Y (between rows).</summary>
    public Float2 ItemPadding
    {
        get => _itemPadding;
        set
        {
            Float2 clamped = new(Maths.Max(0f, value.X), Maths.Max(0f, value.Y));
            if (_itemPadding == clamped) return;
            _itemPadding = clamped;
            if (!IsInitialized) return;
            UpdateContentSize();
            UpdateLayout(force: true);
        }
    }

    [SerializeField] private Float4 _padding;
    /// <summary>Content edge padding: X = Left, Y = Bottom, Z = Right, W = Top.</summary>
    public Float4 Padding
    {
        get => _padding;
        set
        {
            Float4 clamped = new(Maths.Max(0f, value.X), Maths.Max(0f, value.Y), Maths.Max(0f, value.Z), Maths.Max(0f, value.W));
            if (_padding == clamped) return;
            _padding = clamped;
            if (!IsInitialized) return;
            UpdateContentSize();
            UpdateLayout(force: true);
        }
    }

    [SerializeField] private float _recycleDistance = 50f;
    /// <summary>Margin past each viewport edge before cells are recycled or pre-created.</summary>
    public float RecycleDistance { get => _recycleDistance; set => _recycleDistance = Maths.Max(0f, value); }

    [SerializeField] private bool _allowCrossAxisScroll;
    /// <summary>When true, both scroll axes stay enabled on the sibling <see cref="ScrollRect"/>; otherwise only the growth axis scrolls.</summary>
    public bool AllowCrossAxisScroll
    {
        get => _allowCrossAxisScroll;
        set
        {
            if (_allowCrossAxisScroll == value) return;
            _allowCrossAxisScroll = value;
            if (IsInitialized) ApplyScrollAxes();
        }
    }

    [SerializeField] private bool _snapEnabled;
    /// <summary>
    /// After dragging slows to <see cref="SnapVelocityThreshold"/> or the wheel rests, the nearest cell's
    /// <see cref="ItemSnapPivot"/> settles on the viewport's <see cref="ViewportSnapPivot"/>.
    /// </summary>
    public bool SnapEnabled
    {
        get => _snapEnabled;
        set { _snapEnabled = value; if (!value) CancelSnap(); }
    }

    [SerializeField] private Float2 _itemSnapPivot;
    /// <summary>Normalized point inside a cell that aligns with <see cref="ViewportSnapPivot"/> (0 = start edge, 0.5 = center, 1 = end edge).</summary>
    public Float2 ItemSnapPivot
    {
        get => _itemSnapPivot;
        set => _itemSnapPivot = new Float2(Maths.Clamp(value.X, 0f, 1f), Maths.Clamp(value.Y, 0f, 1f));
    }

    [SerializeField] private Float2 _viewportSnapPivot;
    /// <summary>Normalized point inside the viewport that <see cref="ItemSnapPivot"/> settles on.</summary>
    public Float2 ViewportSnapPivot
    {
        get => _viewportSnapPivot;
        set => _viewportSnapPivot = new Float2(Maths.Clamp(value.X, 0f, 1f), Maths.Clamp(value.Y, 0f, 1f));
    }

    [SerializeField] private float _snapSpeed = 10f;
    /// <summary>Snappiness of the snap animation (share of remaining distance closed per second).</summary>
    public float SnapSpeed { get => _snapSpeed; set => _snapSpeed = Maths.Max(0.01f, value); }

    [SerializeField] private float _snapVelocityThreshold = 100f;
    /// <summary>Inertial speed threshold (design px/s) at or below which a pending drag snap takes over.</summary>
    public float SnapVelocityThreshold { get => _snapVelocityThreshold; set => _snapVelocityThreshold = Maths.Max(0f, value); }

    /// <summary>Raised when the nearest snap cell changes: <c>(itemIndex, row, column)</c>.</summary>
    public event Action<int, int, int>? SnapNearestChanged;

    /// <summary>Raised when a snap animation finishes landing on its target: <c>(itemIndex, row, column)</c>.</summary>
    public event Action<int, int, int>? SnapFinished;

    private const float WheelSnapDelay = 0.15f;
    private const float SnapEpsilon = 0.5f;

    [SerializeIgnore] private Func<GridView, int, int, int, ListItem?>? _onGetItemByRowColumn;
    [SerializeIgnore] private int _itemCount;
    [SerializeIgnore] private Float2 _resolvedItemSize = new(100f, 100f);
    [SerializeIgnore] private Float2 _lastOffset = new(float.NaN, float.NaN);
    [SerializeIgnore] private Float2 _lastExtent = new(float.NaN, float.NaN);
    [SerializeIgnore] private bool _snapPending;
    [SerializeIgnore] private bool _snapAfterWheel;
    [SerializeIgnore] private float _snapWheelTimer;
    [SerializeIgnore] private bool _snapAnimating;
    [SerializeIgnore] private int _snapTargetIndex = -1;
    [SerializeIgnore] private int _snapTargetRow = -1;
    [SerializeIgnore] private int _snapTargetColumn = -1;
    [SerializeIgnore] private Float2 _snapTargetOffset;
    [SerializeIgnore] private bool _scrollAnimating;
    [SerializeIgnore] private Float2 _scrollStartOffset;
    [SerializeIgnore] private Float2 _scrollTargetOffset;
    [SerializeIgnore] private float _scrollDuration;
    [SerializeIgnore] private float _scrollElapsed;
    [SerializeIgnore] private int _lastNotifiedSnapIndex = -1;
    [SerializeIgnore] private int _pendingCreateRow = -1;
    [SerializeIgnore] private int _pendingCreateColumn = -1;

    /// <summary>Total number of items in the data source.</summary>
    public int ItemCount => _itemCount;

    /// <summary>Total number of grid rows.</summary>
    public int RowCount
    {
        get
        {
            if (_itemCount == 0) return 0;
            return _fixedType == GridFixedType.ColumnCountFixed
                ? (_itemCount + _fixedCount - 1) / _fixedCount
                : Math.Min(_fixedCount, _itemCount);
        }
    }

    /// <summary>Total number of grid columns.</summary>
    public int ColumnCount
    {
        get
        {
            if (_itemCount == 0) return 0;
            return _fixedType == GridFixedType.RowCountFixed
                ? (_itemCount + _fixedCount - 1) / _fixedCount
                : Math.Min(_fixedCount, _itemCount);
        }
    }

    /// <summary>Effective cell width and height currently used for layout.</summary>
    public Float2 ResolvedItemSize => _resolvedItemSize;

    /// <summary>Total content width including padding and inter-cell gaps.</summary>
    public float TotalWidth
    {
        get
        {
            int cols = ColumnCount;
            float padX = _padding.X + _padding.Z;
            return cols == 0 ? padX : padX + cols * _resolvedItemSize.X + (cols - 1) * _itemPadding.X;
        }
    }

    /// <summary>Total content height including padding and inter-cell gaps.</summary>
    public float TotalHeight
    {
        get
        {
            int rows = RowCount;
            float padY = _padding.Y + _padding.W;
            return rows == 0 ? padY : padY + rows * _resolvedItemSize.Y + (rows - 1) * _itemPadding.Y;
        }
    }

    /// <summary>Current scroll offset measured along the arrange directions from item (0, 0)'s corner.</summary>
    public Float2 ScrollOffset => Content != null
        ? new Float2(ScrollSignX * Content.AnchoredPosition.X, ScrollSignY * Content.AnchoredPosition.Y)
        : Float2.Zero;

    /// <summary>Direction-aware normalized scroll position on both axes (0 = start edge, 1 = end edge).</summary>
    public Float2 NormalizedPosition
    {
        get => new(HorizontalNormalizedPosition, VerticalNormalizedPosition);
        set
        {
            Float2 extent = ScrollableExtent();
            float x = extent.X > 0.01f ? Maths.Clamp(value.X, 0f, 1f) * extent.X : 0f;
            float y = extent.Y > 0.01f ? Maths.Clamp(value.Y, 0f, 1f) * extent.Y : 0f;
            JumpToOffset(new Float2(x, y));
        }
    }

    /// <summary>Direction-aware horizontal normalized scroll position [0, 1].</summary>
    public float HorizontalNormalizedPosition
    {
        get
        {
            float extent = ScrollableExtent().X;
            return extent > 0.01f ? Maths.Clamp(ScrollOffset.X / extent, 0f, 1f) : 0f;
        }
    }

    /// <summary>Direction-aware vertical normalized scroll position [0, 1].</summary>
    public float VerticalNormalizedPosition
    {
        get
        {
            float extent = ScrollableExtent().Y;
            return extent > 0.01f ? Maths.Clamp(ScrollOffset.Y / extent, 0f, 1f) : 0f;
        }
    }

    /// <summary>Item index targeted by an active snap animation, or -1.</summary>
    public int SnapTargetItemIndex => _snapAnimating ? _snapTargetIndex : -1;

    /// <summary>Row targeted by an active snap animation, or -1.</summary>
    public int SnapTargetRow => _snapAnimating ? _snapTargetRow : -1;

    /// <summary>Column targeted by an active snap animation, or -1.</summary>
    public int SnapTargetColumn => _snapAnimating ? _snapTargetColumn : -1;

    /// <summary>True while a snap animation moves the content.</summary>
    public bool IsSnapping => _snapAnimating;

    /// <summary>True while a snap or scroll-to animation moves the content.</summary>
    public bool IsAutoScrolling => _snapAnimating || _scrollAnimating;

    /// <summary>Lowest live item index, or -1 when nothing is visible.</summary>
    public int FirstShownItemIndex => ShownItemCount > 0 ? ShownAt(0)!.Index : -1;

    /// <summary>Highest live item index, or -1 when nothing is visible.</summary>
    public int LastShownItemIndex => ShownItemCount > 0 ? ShownAt(ShownItemCount - 1)!.Index : -1;

    /// <summary>Item index whose snap point is nearest to the viewport snap point, or -1 when empty.</summary>
    public int NearestSnapItemIndex
    {
        get
        {
            NearestSnapRowColumn(out int row, out int col);
            return GetItemIndex(row, col);
        }
    }

    private int ScrollSignX => _arrangeType is ArrangeType.TopLeftToBottomRight or ArrangeType.BottomLeftToTopRight ? -1 : 1;
    private int ScrollSignY => _arrangeType is ArrangeType.TopLeftToBottomRight or ArrangeType.TopRightToBottomLeft ? 1 : -1;
    private float StartPadX => ScrollSignX < 0 ? _padding.X : _padding.Z;
    private float StartPadY => ScrollSignY > 0 ? _padding.W : _padding.Y;
    private float StrideX => _resolvedItemSize.X + _itemPadding.X;
    private float StrideY => _resolvedItemSize.Y + _itemPadding.Y;

    /// <summary>
    /// Binds the grid data source. <paramref name="onGetItemByRowColumn"/> receives
    /// <c>(view, itemIndex, row, column)</c>; take an instance with <see cref="ItemsView.NewItem"/>,
    /// populate it, and return it (null for an empty cell).
    /// </summary>
    public void Init(int itemCount, Func<GridView, int, int, int, ListItem?> onGetItemByRowColumn)
    {
        ArgumentNullException.ThrowIfNull(onGetItemByRowColumn);
        _onGetItemByRowColumn = onGetItemByRowColumn;
        AttachToScrollRect();
        RefreshScrollRectTargets();
        if (ScrollRectView == null || Content == null) { _onGetItemByRowColumn = null; return; }

        CancelSnap();
        _scrollAnimating = false;
        _lastNotifiedSnapIndex = -1;
        RecycleAllShown();
        _itemCount = Math.Max(0, itemCount);
        BuildPools();
        ResolveItemSize();
        ApplyArrangeToContent();
        UpdateContentSize();
        SetInitialized(true);
        JumpToStart();
    }

    /// <summary>Changes the item count at runtime, optionally resetting scroll to item 0.</summary>
    public void SetItemCount(int itemCount, bool resetPosition = true)
    {
        if (!IsInitialized) return;
        _itemCount = Math.Max(0, itemCount);
        UpdateContentSize();
        if (resetPosition) { RecycleAllShown(); JumpToStart(); }
        else { MarkItemsDirty(); UpdateLayout(force: true); }
    }

    /// <summary>Changes the fixed axis mode and count at runtime and rebuilds live cells.</summary>
    public void SetGridFixedGroupCount(GridFixedType fixedType, int fixedCount)
    {
        int clamped = Math.Max(1, fixedCount);
        if (_fixedType == fixedType && _fixedCount == clamped) return;
        bool axisChanged = _fixedType != fixedType;
        _fixedType = fixedType;
        _fixedCount = clamped;
        if (!IsInitialized) return;
        if (axisChanged) ApplyArrangeToContent();
        RecycleAllShown();
        UpdateContentSize();
        if (axisChanged) JumpToStart();
        else UpdateLayout(force: true);
    }

    /// <summary>Updates cell size at runtime and reflows live cells immediately.</summary>
    public void SetItemSize(Float2 itemSize) => ItemSize = itemSize;

    /// <summary>Updates inter-cell spacing at runtime and reflows live cells immediately.</summary>
    public void SetItemPadding(Float2 itemPadding) => ItemPadding = itemPadding;

    /// <summary>Updates content edge padding (X=Left, Y=Bottom, Z=Right, W=Top) at runtime.</summary>
    public void SetPadding(Float4 padding) => Padding = padding;

    /// <summary>Maps <paramref name="row"/> and <paramref name="column"/> to a data index, or -1 if out of bounds.</summary>
    public int GetItemIndex(int row, int column)
    {
        if (row < 0 || column < 0 || _itemCount == 0) return -1;
        int index;
        if (_fixedType == GridFixedType.ColumnCountFixed)
        {
            if (column >= _fixedCount) return -1;
            index = row * _fixedCount + column;
        }
        else
        {
            if (row >= _fixedCount) return -1;
            index = column * _fixedCount + row;
        }
        return (uint)index < (uint)_itemCount ? index : -1;
    }

    /// <summary>Computes the row and column of <paramref name="itemIndex"/>; returns false when out of range.</summary>
    public bool GetRowColumn(int itemIndex, out int row, out int column)
    {
        if ((uint)itemIndex >= (uint)_itemCount)
        {
            row = -1;
            column = -1;
            return false;
        }

        if (_fixedType == GridFixedType.ColumnCountFixed)
        {
            row = itemIndex / _fixedCount;
            column = itemIndex % _fixedCount;
        }
        else
        {
            column = itemIndex / _fixedCount;
            row = itemIndex % _fixedCount;
        }
        return true;
    }

    /// <summary>Returns the live cell at <paramref name="row"/> and <paramref name="column"/>, or null when off screen or invalid.</summary>
    public ListItem? GetShownItemByRowColumn(int row, int column)
    {
        int index = GetItemIndex(row, column);
        return index >= 0 ? GetShownItem(index) : null;
    }

    /// <summary>Refreshes the live cell at <paramref name="row"/> and <paramref name="column"/> if currently shown.</summary>
    public void RefreshItemByRowColumn(int row, int column)
    {
        int index = GetItemIndex(row, column);
        if (index >= 0) RefreshItem(index);
    }

    /// <summary>Returns the row and column whose snap point is closest to the viewport's snap point.</summary>
    public void NearestSnapRowColumn(out int row, out int column)
    {
        row = -1;
        column = -1;
        if (!IsInitialized || _itemCount == 0 || _viewport == null) return;

        Float2 current = ScrollOffset;
        Float2 vp = _viewport.ComputedRect.Size;
        int rows = RowCount;
        int cols = ColumnCount;
        float probeX = current.X + vp.X * _viewportSnapPivot.X - StartPadX;
        float probeY = current.Y + vp.Y * _viewportSnapPivot.Y - StartPadY;
        int estCol = StrideX > 0.001f ? (int)Math.Floor(probeX / StrideX) : 0;
        int estRow = StrideY > 0.001f ? (int)Math.Floor(probeY / StrideY) : 0;
        estCol = Math.Clamp(estCol, 0, cols - 1);
        estRow = Math.Clamp(estRow, 0, rows - 1);

        int rMin = Math.Max(0, estRow - 1);
        int rMax = Math.Min(rows - 1, estRow + 1);
        int cMin = Math.Max(0, estCol - 1);
        int cMax = Math.Min(cols - 1, estCol + 1);

        bool useX = ScrollRectView == null || ScrollRectView.Horizontal;
        bool useY = ScrollRectView == null || ScrollRectView.Vertical;
        double bestDist = double.MaxValue;
        for (int r = rMin; r <= rMax; r++)
        {
            for (int c = cMin; c <= cMax; c++)
            {
                if (GetItemIndex(r, c) < 0) continue;
                Float2 target = SnapOffsetOf(r, c);
                double dx = useX ? target.X - current.X : 0d;
                double dy = useY ? target.Y - current.Y : 0d;
                double dist = dx * dx + dy * dy;
                if (dist < bestDist)
                {
                    bestDist = dist;
                    row = r;
                    column = c;
                }
            }
        }

        if (row < 0)
        {
            GetRowColumn(_itemCount - 1, out row, out column);
        }
    }

    /// <summary>Snaps to <paramref name="itemIndex"/> with the snap animation, shifted by <paramref name="offset"/>.</summary>
    public void SetSnapTargetItemIndex(int itemIndex, Float2 offset = default)
    {
        if (!IsInitialized || ScrollRectView == null || !GetRowColumn(itemIndex, out int row, out int col)) return;
        BeginSnap(itemIndex, row, col, offset);
    }

    /// <summary>Snaps to (<paramref name="row"/>, <paramref name="column"/>) with the snap animation, shifted by <paramref name="offset"/>.</summary>
    public void SetSnapTargetRowColumn(int row, int column, Float2 offset = default)
    {
        if (!IsInitialized || ScrollRectView == null) return;
        int index = GetItemIndex(row, column);
        if (index < 0) return;
        BeginSnap(index, row, column, offset);
    }

    /// <summary>Cancels any pending or active snap where the content currently sits.</summary>
    public void ClearSnapTarget() => CancelSnap();

    /// <summary>Completes a pending or active snap immediately without further animation.</summary>
    public void FinishSnapImmediately()
    {
        if (_snapPending && !_snapAnimating)
        {
            NearestSnapRowColumn(out int r, out int c);
            int idx = GetItemIndex(r, c);
            if (idx < 0) return;
            BeginSnap(idx, r, c, Float2.Zero);
        }
        if (!_snapAnimating) return;

        Float2 target = _snapTargetOffset;
        int finishedIndex = _snapTargetIndex;
        int finishedRow = _snapTargetRow;
        int finishedCol = _snapTargetColumn;
        CancelSnap();
        JumpToOffset(target);
        RaiseSnapFinished(finishedIndex, finishedRow, finishedCol);
    }

    /// <summary>Scrolls smoothly so <paramref name="itemIndex"/> lands <paramref name="offset"/> pixels past the viewport start corner.</summary>
    public void ScrollToItem(int itemIndex, Float2 offset = default, float duration = 0.3f)
    {
        if (!GetRowColumn(itemIndex, out int row, out int col)) return;
        ScrollToRowColumn(row, col, offset, duration);
    }

    /// <summary>Jumps immediately so <paramref name="itemIndex"/> lands <paramref name="offset"/> pixels past the viewport start corner.</summary>
    public void JumpToItem(int itemIndex, Float2 offset = default)
    {
        if (!GetRowColumn(itemIndex, out int row, out int col)) return;
        JumpToRowColumn(row, col, offset);
    }

    /// <summary>Scrolls smoothly so (<paramref name="row"/>, <paramref name="column"/>) lands <paramref name="offset"/> pixels past the viewport start corner.</summary>
    public void ScrollToRowColumn(int row, int column, Float2 offset = default, float duration = 0.3f)
    {
        if (!IsInitialized || ScrollRectView == null || GetItemIndex(row, column) < 0) return;
        if (duration <= 0f)
        {
            JumpToRowColumn(row, column, offset);
            return;
        }

        CancelSnap();
        _scrollStartOffset = ScrollOffset;
        _scrollTargetOffset = ClampScroll(CellStart(row, column) + offset);
        _scrollDuration = duration;
        _scrollElapsed = 0f;
        _scrollAnimating = true;
        ScrollRectView.Velocity = Float2.Zero;
    }

    /// <summary>Jumps immediately so (<paramref name="row"/>, <paramref name="column"/>) lands <paramref name="offset"/> pixels past the viewport start corner.</summary>
    public void JumpToRowColumn(int row, int column, Float2 offset = default)
    {
        if (!IsInitialized || ScrollRectView == null || GetItemIndex(row, column) < 0) return;
        CancelSnap();
        _scrollAnimating = false;
        JumpToOffset(ClampScroll(CellStart(row, column) + offset));
    }

    /// <summary>Cell start position relative to the content start corner along X and Y.</summary>
    public Float2 GetCellStart(int row, int column) => CellStart(row, column);

    /// <summary>Cell start position relative to the content start corner for <paramref name="itemIndex"/>, or zero if invalid.</summary>
    public Float2 GetItemStart(int itemIndex) =>
        GetRowColumn(itemIndex, out int r, out int c) ? CellStart(r, c) : Float2.Zero;

    /// <summary>True when the cell overlaps the current viewport rectangle.</summary>
    public bool IsItemInViewport(int itemIndex)
    {
        if (!IsInitialized || _viewport == null || !GetRowColumn(itemIndex, out int r, out int c)) return false;
        Float2 start = CellStart(r, c);
        Float2 end = start + _resolvedItemSize;
        Float2 offset = ScrollOffset;
        Float2 vp = _viewport.ComputedRect.Size;
        return end.X > offset.X && start.X < offset.X + vp.X
            && end.Y > offset.Y && start.Y < offset.Y + vp.Y;
    }

    protected override ListItem? RequestItem(int itemIndex)
    {
        if (_onGetItemByRowColumn == null) return null;
        int row = _pendingCreateRow;
        int col = _pendingCreateColumn;
        if (row < 0 || col < 0)
        {
            if (!GetRowColumn(itemIndex, out row, out col)) return null;
        }
        return _onGetItemByRowColumn(this, itemIndex, row, col);
    }

    protected override void OnUserMotionBegan()
    {
        CancelSnap();
        _scrollAnimating = false;
    }

    protected override void OnDragEnded()
    {
        if (!_snapEnabled || !IsInitialized) return;
        _snapPending = true;
        _snapAfterWheel = false;
        _snapTargetIndex = -1;
        _snapTargetRow = -1;
        _snapTargetColumn = -1;
    }

    protected override void OnWheelScrolled()
    {
        if (!_snapEnabled || !IsInitialized) return;
        _snapPending = true;
        _snapAfterWheel = true;
        _snapWheelTimer = WheelSnapDelay;
        _snapTargetIndex = -1;
        _snapTargetRow = -1;
        _snapTargetColumn = -1;
    }

    [HotPath]
    protected override void FramePass()
    {
        if (ScrollRectView != null) StepMotion(Time.UnscaledDeltaTime);
        UpdateLayout(force: false);
    }

    internal void LayoutNow(bool force) => UpdateLayout(force);

    private void ResolveItemSize()
    {
        float w = _itemSize.X;
        float h = _itemSize.Y;
        if (w <= 0f || h <= 0f)
        {
            Float2 fallback = new(100f, 100f);
            for (int i = 0; i < ItemTemplates.Count; i++)
            {
                ItemTemplateData template = ItemTemplates[i];
                if (!template.HasSource) continue;
                fallback = template.ResolveDefaultSize();
                break;
            }
            if (w <= 0f) w = Maths.Max(1f, fallback.X);
            if (h <= 0f) h = Maths.Max(1f, fallback.Y);
        }
        _resolvedItemSize = new Float2(w, h);
    }

    private Float2 CellStart(int row, int column) =>
        new(StartPadX + column * StrideX, StartPadY + row * StrideY);

    private Float2 ScrollableExtent()
    {
        if (_viewport == null) return Float2.Zero;
        Float2 vp = _viewport.ComputedRect.Size;
        return new Float2(Maths.Max(0f, TotalWidth - vp.X), Maths.Max(0f, TotalHeight - vp.Y));
    }

    private Float2 ClampScroll(Float2 offset)
    {
        Float2 extent = ScrollableExtent();
        Float2 current = ScrollOffset;
        float x = ScrollRectView == null || ScrollRectView.Horizontal ? Maths.Clamp(offset.X, 0f, extent.X) : current.X;
        float y = ScrollRectView == null || ScrollRectView.Vertical ? Maths.Clamp(offset.Y, 0f, extent.Y) : current.Y;
        return new Float2(x, y);
    }

    private Float2 SnapOffsetOf(int row, int column)
    {
        Float2 vp = _viewport != null ? _viewport.ComputedRect.Size : Float2.Zero;
        Float2 start = CellStart(row, column);
        Float2 target = new(
            start.X + _resolvedItemSize.X * _itemSnapPivot.X - vp.X * _viewportSnapPivot.X,
            start.Y + _resolvedItemSize.Y * _itemSnapPivot.Y - vp.Y * _viewportSnapPivot.Y);
        return ClampScroll(target);
    }

    private void BeginSnap(int itemIndex, int row, int column, Float2 offset)
    {
        _snapTargetIndex = itemIndex;
        _snapTargetRow = row;
        _snapTargetColumn = column;
        _snapTargetOffset = ClampScroll(SnapOffsetOf(row, column) + offset);
        _snapAnimating = true;
        _snapPending = false;
        _scrollAnimating = false;
        ScrollRectView!.Velocity = Float2.Zero;
    }

    private void CancelSnap()
    {
        _snapAnimating = false;
        _snapPending = false;
        _snapTargetIndex = -1;
        _snapTargetRow = -1;
        _snapTargetColumn = -1;
    }

    private void StepMotion(float deltaTime)
    {
        if (_snapPending)
        {
            bool takeOver;
            if (_snapAfterWheel)
            {
                _snapWheelTimer -= deltaTime;
                takeOver = _snapWheelTimer <= 0f;
            }
            else
            {
                ScrollRect scrollRect = ScrollRectView!;
                float vx = scrollRect.Horizontal ? MathF.Abs(scrollRect.Velocity.X) : 0f;
                float vy = scrollRect.Vertical ? MathF.Abs(scrollRect.Velocity.Y) : 0f;
                takeOver = !scrollRect.Inertia || (vx <= _snapVelocityThreshold && vy <= _snapVelocityThreshold);
            }

            if (takeOver)
            {
                _snapPending = false;
                NearestSnapRowColumn(out int r, out int c);
                int idx = GetItemIndex(r, c);
                if (idx >= 0) BeginSnap(idx, r, c, Float2.Zero);
            }
        }

        if (_snapAnimating)
        {
            Float2 cur = ScrollOffset;
            Float2 delta = _snapTargetOffset - cur;
            if (MathF.Abs(delta.X) < SnapEpsilon && MathF.Abs(delta.Y) < SnapEpsilon)
            {
                FinishSnapImmediately();
                return;
            }
            float share = Maths.Clamp(deltaTime * _snapSpeed, 0f, 1f);
            MoveTo(cur + delta * share);
            return;
        }

        if (_scrollAnimating)
        {
            _scrollElapsed += deltaTime;
            float linear = _scrollDuration <= 0f ? 1f : Maths.Clamp(_scrollElapsed / _scrollDuration, 0f, 1f);
            if (linear >= 1f)
            {
                Float2 target = _scrollTargetOffset;
                _scrollAnimating = false;
                JumpToOffset(target);
                return;
            }
            float eased = 1f - (1f - linear) * (1f - linear) * (1f - linear);
            MoveTo(_scrollStartOffset + (_scrollTargetOffset - _scrollStartOffset) * eased);
        }
    }

    private void JumpToStart() => JumpToOffset(Float2.Zero);

    private void JumpToOffset(Float2 offset)
    {
        if (ScrollRectView == null || _content == null) return;
        EnsureContentRect();
        MoveTo(offset);
        UpdateLayout(force: true);
    }

    private void MoveTo(Float2 offset)
    {
        ScrollRectView!.MoveContentTo(new Float2(ScrollSignX * offset.X, ScrollSignY * offset.Y));
    }

    [HotPath]
    private void UpdateLayout(bool force)
    {
        if (_content == null || _viewport == null) return;
        Float2 offset = ScrollOffset;
        Float2 extent = _viewport.ComputedRect.Size;
        if (!force && !ItemsDirty && offset == _lastOffset && extent == _lastExtent) return;
        _lastOffset = offset;
        _lastExtent = extent;

        RecycleOutsideWindow(offset, extent);
        CreateInsideWindow(offset, extent);
        PositionShownItems();
        UpdateContentSize();
        ClearItemsDirty();
        NotifyNearestSnapIfChanged();
    }

    private void RecycleOutsideWindow(Float2 offset, Float2 extent)
    {
        float winStartX = offset.X - _recycleDistance;
        float winEndX = offset.X + extent.X + _recycleDistance;
        float winStartY = offset.Y - _recycleDistance;
        float winEndY = offset.Y + extent.Y + _recycleDistance;
        float cellW = _resolvedItemSize.X;
        float cellH = _resolvedItemSize.Y;

        for (int i = ShownItemCount - 1; i >= 0; i--)
        {
            ListItem item = ShownAt(i)!;
            int index = item.Index;
            if ((uint)index >= (uint)_itemCount || !GetRowColumn(index, out int row, out int col)
                || row != item.Row || col != item.Column)
            {
                RecycleItem(item);
                continue;
            }
            Float2 start = CellStart(row, col);
            if (start.X + cellW <= winStartX || start.X >= winEndX
                || start.Y + cellH <= winStartY || start.Y >= winEndY)
            {
                RecycleItem(item);
            }
        }
    }

    private void CreateInsideWindow(Float2 offset, Float2 extent)
    {
        if (_itemCount == 0) return;
        int rows = RowCount;
        int cols = ColumnCount;
        if (rows == 0 || cols == 0) return;

        float winStartX = offset.X - _recycleDistance;
        float winEndX = offset.X + extent.X + _recycleDistance;
        float winStartY = offset.Y - _recycleDistance;
        float winEndY = offset.Y + extent.Y + _recycleDistance;

        int firstCol = StrideX > 0.001f ? (int)Math.Floor((winStartX - StartPadX) / StrideX) : 0;
        int lastCol = StrideX > 0.001f ? (int)Math.Floor((winEndX - StartPadX) / StrideX) : cols - 1;
        int firstRow = StrideY > 0.001f ? (int)Math.Floor((winStartY - StartPadY) / StrideY) : 0;
        int lastRow = StrideY > 0.001f ? (int)Math.Floor((winEndY - StartPadY) / StrideY) : rows - 1;

        if (firstCol < 0) firstCol = 0;
        if (lastCol >= cols) lastCol = cols - 1;
        if (firstRow < 0) firstRow = 0;
        if (lastRow >= rows) lastRow = rows - 1;

        float cellW = _resolvedItemSize.X;
        float cellH = _resolvedItemSize.Y;
        while (firstCol <= lastCol && StartPadX + firstCol * StrideX + cellW <= winStartX) firstCol++;
        while (lastCol >= firstCol && StartPadX + lastCol * StrideX >= winEndX) lastCol--;
        while (firstRow <= lastRow && StartPadY + firstRow * StrideY + cellH <= winStartY) firstRow++;
        while (lastRow >= firstRow && StartPadY + lastRow * StrideY >= winEndY) lastRow--;
        if (firstCol > lastCol || firstRow > lastRow) return;

        for (int r = firstRow; r <= lastRow; r++)
        {
            for (int c = firstCol; c <= lastCol; c++)
            {
                int index = GetItemIndex(r, c);
                if (index < 0 || FindShown(index) >= 0) continue;
                ShowItem(index, r, c);
            }
        }
    }

    private void ShowItem(int index, int row, int col)
    {
        _pendingCreateRow = row;
        _pendingCreateColumn = col;
        ListItem? item;
        try { item = RequestItem(index); }
        finally { _pendingCreateRow = -1; _pendingCreateColumn = -1; }
        if (item == null) return;
        if (item.Index >= 0)
        {
            ReportLiveItemReturned(index);
            return;
        }

        item.Index = index;
        item.Row = row;
        item.Column = col;
        item.GroupIndex = -1;
        item.IndexInGroup = -1;
        item.Size = _fixedType == GridFixedType.ColumnCountFixed ? _resolvedItemSize.Y : _resolvedItemSize.X;
        InsertShown(item);
    }

    private void PositionShownItems()
    {
        Float2 anchor = CornerAnchor();
        int signX = -ScrollSignX;
        int signY = -ScrollSignY;
        Float2 cellSize = _resolvedItemSize;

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
            Float2 start = CellStart(item.Row, item.Column);
            rt.AnchoredPosition = new Float2(
                signX * start.X + item.StartPosOffset.X,
                signY * start.Y + item.StartPosOffset.Y);
            if (rt.SizeDelta != cellSize) rt.SizeDelta = cellSize;
        }
    }

    private Float2 CornerAnchor() => _arrangeType switch
    {
        ArrangeType.TopLeftToBottomRight => new Float2(0f, 1f),
        ArrangeType.BottomLeftToTopRight => new Float2(0f, 0f),
        ArrangeType.TopRightToBottomLeft => new Float2(1f, 1f),
        _ => new Float2(1f, 0f),
    };

    private void ApplyArrangeToContent()
    {
        if (_content == null || ScrollRectView == null) return;
        Float2 anchor = CornerAnchor();
        _content.AnchorMin = anchor;
        _content.AnchorMax = anchor;
        _content.Pivot = anchor;
        _content.AnchoredPosition = Float2.Zero;
        ApplyScrollAxes();
        _lastOffset = new Float2(float.NaN, float.NaN);
        _lastExtent = new Float2(float.NaN, float.NaN);
    }

    private void ApplyScrollAxes()
    {
        if (ScrollRectView == null) return;
        ScrollRectView.Horizontal = _allowCrossAxisScroll || _fixedType == GridFixedType.RowCountFixed;
        ScrollRectView.Vertical = _allowCrossAxisScroll || _fixedType == GridFixedType.ColumnCountFixed;
    }

    private void UpdateContentSize()
    {
        if (_content == null) return;
        float w = TotalWidth;
        float h = TotalHeight;
        if (_viewport != null && !_allowCrossAxisScroll)
        {
            Float2 vp = _viewport.ComputedRect.Size;
            if (_fixedType == GridFixedType.ColumnCountFixed && vp.X > 0.01f) w = MathF.Max(w, vp.X);
            if (_fixedType == GridFixedType.RowCountFixed && vp.Y > 0.01f) h = MathF.Max(h, vp.Y);
        }
        Float2 target = new(w, h);
        Float2 cur = _content.SizeDelta;
        if (MathF.Abs(cur.X - target.X) < 0.01f && MathF.Abs(cur.Y - target.Y) < 0.01f) return;
        _content.SizeDelta = target;
        EnsureContentRect();
    }

    private void NotifyNearestSnapIfChanged()
    {
        Action<int, int, int>? handlers = SnapNearestChanged;
        if (handlers == null) return;
        NearestSnapRowColumn(out int r, out int c);
        int idx = GetItemIndex(r, c);
        if (idx == _lastNotifiedSnapIndex) return;
        _lastNotifiedSnapIndex = idx;
        try { handlers.Invoke(idx, r, c); }
        catch (Exception ex) { Debug.LogError($"[GridView] SnapNearestChanged handler threw: {ex.Message}\n{ex.StackTrace}"); }
    }

    private void RaiseSnapFinished(int itemIndex, int row, int column)
    {
        Action<int, int, int>? handlers = SnapFinished;
        if (handlers == null) return;
        try { handlers.Invoke(itemIndex, row, column); }
        catch (Exception ex) { Debug.LogError($"[GridView] SnapFinished handler threw: {ex.Message}\n{ex.StackTrace}"); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ReportLiveItemReturned(int index) =>
        Debug.LogError($"[GridView] '{Name}': the item callback for index {index} returned an instance that is already on screen. Take a new one with NewItem.");
}
