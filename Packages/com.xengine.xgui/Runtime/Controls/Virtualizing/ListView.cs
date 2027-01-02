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
    /// <summary>Space before the first item along <see cref="Arrange"/> (before the first item of every cycle while looping).</summary>
    public float PaddingStart
    {
        get => _paddingStart;
        set { _paddingStart = Maths.Max(0f, value); if (_looping) RefreshLoopPaddings(); if (IsInitialized) UpdateLayout(force: true); }
    }

    [SerializeField] private float _paddingEnd;
    /// <summary>Space after the last item along <see cref="Arrange"/> (after the last item of every cycle while looping).</summary>
    public float PaddingEnd
    {
        get => _paddingEnd;
        set { _paddingEnd = Maths.Max(0f, value); if (_looping) RefreshLoopPaddings(); if (IsInitialized) UpdateLayout(force: true); }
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

    [SerializeField] private int _loopCount;
    /// <summary>
    /// Number of distinct items per cycle of an infinite list. The list loops when it is initialized with a
    /// negative item count (<see cref="Init"/>, <see cref="SetItemCount"/>): every integer index then has a
    /// place, the item callback receives those raw indices (−1 is the item before item 0), and the cycle
    /// length is <see cref="PaddingStart"/> + every item + <see cref="PaddingEnd"/>. Set it before
    /// <see cref="Init"/>; changing it while looping re-initializes the list at its first item.
    /// </summary>
    public int LoopCount
    {
        get => _loopCount;
        set
        {
            _loopCount = Maths.Max(0, value);
            if (!_looping) return;
            SetItemCounts(-1, keepSizes: false);
            UpdateContentSize();
            RecycleAllShown();
            JumpToStart();
        }
    }

    [SerializeField] private bool _snapEnabled;
    /// <summary>
    /// After the user stops dragging (once the inertia has slowed to <see cref="SnapVelocityThreshold"/>) or
    /// stops turning the wheel, the nearest item's <see cref="ItemSnapPivot"/> settles on the viewport's
    /// <see cref="ViewportSnapPivot"/>. Turning it off stops a snap in progress.
    /// </summary>
    public bool SnapEnabled
    {
        get => _snapEnabled;
        set { _snapEnabled = value; if (!value) CancelSnap(); }
    }

    [SerializeField] private float _itemSnapPivot;
    /// <summary>Point of the item that snaps: 0 its start edge, 0.5 its middle, 1 its end edge.</summary>
    public float ItemSnapPivot { get => _itemSnapPivot; set => _itemSnapPivot = Maths.Clamp(value, 0f, 1f); }

    [SerializeField] private float _viewportSnapPivot;
    /// <summary>Point of the viewport the item snaps to: 0 its start edge, 0.5 its middle, 1 its end edge.</summary>
    public float ViewportSnapPivot { get => _viewportSnapPivot; set => _viewportSnapPivot = Maths.Clamp(value, 0f, 1f); }

    [SerializeField] private float _snapSpeed = 10f;
    /// <summary>Snappiness of the snap animation: the share of the remaining distance covered per second (1 = very slow).</summary>
    public float SnapSpeed { get => _snapSpeed; set => _snapSpeed = Maths.Max(0.01f, value); }

    [SerializeField] private float _snapVelocityThreshold = 100f;
    /// <summary>Inertial speed along the scroll axis, in design pixels per second, at or below which a pending snap takes over after a drag.</summary>
    public float SnapVelocityThreshold { get => _snapVelocityThreshold; set => _snapVelocityThreshold = Maths.Max(0f, value); }

    /// <summary>Raised when <see cref="NearestSnapItemIndex"/> changes while the list is initialized.</summary>
    public event Action<int>? SnapNearestChanged;

    /// <summary>Raised when a snap animation finishes landing on its target item index.</summary>
    public event Action<int>? SnapFinished;

    /// <summary>Wait after the last wheel tick before a pending snap takes over (trackpads send many ticks).</summary>
    private const float WheelSnapDelay = 0.15f;
    private const float SnapEpsilon = 0.5f;

    [SerializeIgnore] private readonly ItemPositionManager _positions = new();
    [SerializeIgnore] private Func<ListView, int, ListItem?>? _onGetItemByIndex;
    [SerializeIgnore] private int _itemCount;
    [SerializeIgnore] private bool _looping;
    [SerializeIgnore] private ScrollRect.MovementType? _movementBeforeLoop;
    [SerializeIgnore] private Scrollbar? _horizontalScrollbarBeforeLoop;
    [SerializeIgnore] private Scrollbar? _verticalScrollbarBeforeLoop;
    [SerializeIgnore] private float _lastOffset = float.NaN;
    [SerializeIgnore] private float _lastExtent = float.NaN;
    [SerializeIgnore] private bool _snapPending;
    [SerializeIgnore] private bool _snapAfterWheel;
    [SerializeIgnore] private float _snapWheelTimer;
    [SerializeIgnore] private bool _snapAnimating;
    [SerializeIgnore] private int _snapTargetIndex = -1;
    [SerializeIgnore] private double _snapTargetOffset;
    [SerializeIgnore] private bool _scrollAnimating;
    [SerializeIgnore] private double _scrollStartOffset;
    [SerializeIgnore] private double _scrollTargetOffset;
    [SerializeIgnore] private float _scrollDuration;
    [SerializeIgnore] private float _scrollElapsed;
    [SerializeIgnore] private int _lastNotifiedSnapIndex = -1;

    /// <summary>Number of items in the data source; −1 while the list loops (see <see cref="LoopCount"/>).</summary>
    public int ItemCount => _looping ? -1 : _itemCount;

    /// <summary>True while the list loops forever in both directions.</summary>
    public bool IsLooping => _looping;

    /// <summary>Item a running snap animation goes to, or −1 when the view is not snapping (a pending snap resolves its target when it takes over).</summary>
    public int SnapTargetIndex => _snapAnimating ? _snapTargetIndex : -1;

    /// <summary>True while a snap animation moves the content.</summary>
    public bool IsSnapping => _snapAnimating;

    /// <summary>True while a snap or a <see cref="ScrollToItem"/> animation moves the content; any drag or wheel input ends it.</summary>
    public bool IsAutoScrolling => _snapAnimating || _scrollAnimating;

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

    /// <summary>Start position of <paramref name="itemIndex"/> in content coordinates along <see cref="Arrange"/>.</summary>
    public float GetItemStart(int itemIndex) => (float)ItemStart(itemIndex);

    /// <summary>End position (gap excluded) of <paramref name="itemIndex"/> in content coordinates along <see cref="Arrange"/>.</summary>
    public float GetItemEnd(int itemIndex) => (float)ItemEnd(itemIndex);

    /// <summary>Signed distance from the viewport start edge to the item's start edge (0 when aligned at the start, negative when scrolled past).</summary>
    public float GetItemViewportOffset(int itemIndex) => (float)(ItemStart(itemIndex) - ScrollOffset);

    /// <summary>True when <paramref name="itemIndex"/> overlaps the visible viewport span along <see cref="Arrange"/>.</summary>
    public bool IsItemInViewport(int itemIndex)
    {
        if (!IsInitialized || _viewport == null || (!_looping && (uint)itemIndex >= (uint)_itemCount)) return false;
        double start = ItemStart(itemIndex);
        double end = ItemEnd(itemIndex);
        float offset = ScrollOffset;
        float extent = GetAxis(_viewport.ComputedRect.Size);
        return end > offset && start < offset + extent;
    }

    private int AxisIndex => IsVertical ? 1 : 0;

    // TopToBottom and RightToLeft start at the max side of their axis, so the viewport start is the
    // content's anchored coordinate; the other two start at the min side, so it is the negation.
    private int ScrollSign => _arrangeType is ArrangeType.TopToBottom or ArrangeType.RightToLeft ? 1 : -1;

    /// <summary>
    /// Binds the data source. <paramref name="onGetItemByIndex"/> is called whenever an item enters the
    /// window: take an instance with <see cref="NewItem"/>, fill it, and return it (null for no item).
    /// A negative <paramref name="itemCount"/> makes the list infinite (see <see cref="LoopCount"/>).
    /// </summary>
    public void Init(int itemCount, Func<ListView, int, ListItem?> onGetItemByIndex)
    {
        ArgumentNullException.ThrowIfNull(onGetItemByIndex);
        _onGetItemByIndex = onGetItemByIndex;
        AttachToScrollRect();
        RefreshScrollRectTargets();
        if (ScrollRectView == null || Content == null) { _onGetItemByIndex = null; return; }

        CancelSnap();
        _scrollAnimating = false;
        _lastNotifiedSnapIndex = -1;
        RecycleAllShown();
        SetItemCounts(itemCount, keepSizes: false);
        BuildPools();
        ApplyArrangeToContent();
        UpdateContentSize();
        SetInitialized(true);
        JumpToStart();
    }

    /// <summary>
    /// Resolves the item count into the position run (looping for a negative count) and the ScrollRect's
    /// movement mode. A finite count that stays finite keeps the sizes already reported.
    /// </summary>
    private void SetItemCounts(int itemCount, bool keepSizes)
    {
        bool looping = itemCount < 0;
        if (looping && _loopCount <= 0)
        {
            ReportLoopNeedsCount();
            looping = false;
            itemCount = 0;
        }

        int count = looping ? _loopCount : Maths.Max(0, itemCount);
        if (keepSizes && !looping && !_looping)
        {
            _itemCount = count;
            _positions.SetCount(count);
            return;
        }

        _looping = looping;
        _itemCount = count;
        _positions.Reset(count, TemplateDefaultSize());
        if (looping) _positions.SetLoop(count, _paddingStart, _paddingEnd);
        ApplyLoopMode();
    }

    private void RefreshLoopPaddings() => _positions.SetLoop(_loopCount, _paddingStart, _paddingEnd);

    /// <summary>
    /// A looping list has no ends, so its ScrollRect must not clamp: the view switches it to Unrestricted
    /// while looping and takes its scrollbars off (they could not show a position) until the list is finite again.
    /// </summary>
    private void ApplyLoopMode()
    {
        ScrollRect? scrollRect = ScrollRectView;
        if (scrollRect == null) return;

        if (_looping)
        {
            if (_movementBeforeLoop == null) _movementBeforeLoop = scrollRect.Movement;
            scrollRect.Movement = ScrollRect.MovementType.Unrestricted;
            if (scrollRect.HorizontalScrollbar != null || scrollRect.VerticalScrollbar != null)
            {
                ReportLoopIgnoresScrollbars();
                _horizontalScrollbarBeforeLoop ??= scrollRect.HorizontalScrollbar;
                _verticalScrollbarBeforeLoop ??= scrollRect.VerticalScrollbar;
                if (_horizontalScrollbarBeforeLoop != null) _horizontalScrollbarBeforeLoop.GameObject.Enabled = false;
                if (_verticalScrollbarBeforeLoop != null) _verticalScrollbarBeforeLoop.GameObject.Enabled = false;
                scrollRect.HorizontalScrollbar = null;
                scrollRect.VerticalScrollbar = null;
            }
        }
        else if (_movementBeforeLoop != null)
        {
            scrollRect.Movement = _movementBeforeLoop.Value;
            _movementBeforeLoop = null;
            scrollRect.HorizontalScrollbar = _horizontalScrollbarBeforeLoop;
            scrollRect.VerticalScrollbar = _verticalScrollbarBeforeLoop;
            _horizontalScrollbarBeforeLoop = null;
            _verticalScrollbarBeforeLoop = null;
        }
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
    /// A negative count makes the list infinite (see <see cref="LoopCount"/>); a non-negative one ends looping.
    /// </summary>
    public void SetItemCount(int itemCount, bool resetPosition = true)
    {
        if (!IsInitialized) return;
        SetItemCounts(itemCount, keepSizes: true);
        UpdateContentSize();
        if (resetPosition) { RecycleAllShown(); JumpToStart(); }
        else { MarkItemsDirty(); UpdateLayout(force: true); }
    }

    /// <summary>Sets the size of an item before it is measured (items that are never shown still reserve their room) and reflows right away. While looping, every occurrence of the item gets the size.</summary>
    public void SetItemSize(int itemIndex, float size)
    {
        if (!IsInitialized) return;
        if (!_looping && (uint)itemIndex >= (uint)_itemCount) return;
        size = Maths.Max(0f, size);
        _positions.SetSize(itemIndex, size, GapOf(itemIndex));
        // Write the rects too, so the pass's measurement does not read the previous size back.
        for (int i = 0; i < ShownItemCount; i++)
        {
            ListItem item = ShownAt(i)!;
            if (item.Index != itemIndex && !(_looping && SameCell(item.Index, itemIndex))) continue;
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
    /// Not available while looping: a list without ends has no fraction, so it reads <see cref="float.NaN"/>
    /// and assigning does nothing — use <see cref="ScrollOffset"/>, <see cref="JumpToItem"/> or <see cref="ScrollToItem"/>.
    /// </summary>
    public float NormalizedPosition
    {
        get
        {
            if (_looping) return float.NaN;
            float extent = ScrollableExtent();
            if (extent <= 0.01f) return 0f;
            return Maths.Clamp(ScrollOffset / extent, 0f, 1f);
        }
        set
        {
            if (_looping) return;
            float extent = ScrollableExtent();
            JumpToOffset(Maths.Clamp(value, 0f, 1f) * extent);
        }
    }

    /// <summary>
    /// Item whose snap point is nearest to the viewport's snap point at the current scroll position, or −1
    /// when there are no items. While looping the answer is a raw index (it may be negative or past
    /// <see cref="LoopCount"/>).
    /// </summary>
    public int NearestSnapItemIndex
    {
        get
        {
            if (!IsInitialized || _itemCount == 0 || _viewport == null) return -1;
            int at = IndexAt(ScrollOffset + GetAxis(_viewport.ComputedRect.Size) * _viewportSnapPivot);
            int low = _looping ? at - 1 : Math.Max(0, at - 1);
            int high = _looping ? at + 1 : Math.Min(_itemCount - 1, at + 1);
            double current = ScrollOffset;
            int nearest = -1;
            double nearestDistance = double.MaxValue;
            // Snap points move strictly with the index, so the nearest item is the one under the
            // viewport point or one of its neighbours.
            for (int index = low; index <= high; index++)
            {
                double distance = Math.Abs(ClampScroll(SnapOffsetOf(index)) - current);
                if (distance < nearestDistance)
                {
                    nearestDistance = distance;
                    nearest = index;
                }
            }
            return nearest;
        }
    }

    /// <summary>
    /// Snaps to <paramref name="itemIndex"/> with the snap animation (<see cref="SnapSpeed"/>), placing
    /// the item's snap point on the viewport's plus <paramref name="offset"/> design pixels further along
    /// the arrange direction. Any running <see cref="ScrollToItem"/> animation ends.
    /// </summary>
    public void SetSnapTargetIndex(int itemIndex, float offset = 0f)
    {
        if (!IsInitialized || ScrollRectView == null) return;
        if (!_looping && (uint)itemIndex >= (uint)_itemCount) return;
        BeginSnap(itemIndex, offset);
    }

    /// <summary>Ends a pending or running snap where it is; the content stays where the animation left it.</summary>
    public void ClearSnapTarget() => CancelSnap();

    /// <summary>Puts the content on its snap target right away instead of animating there (a pending snap resolves to the nearest item).</summary>
    public void FinishSnapImmediately()
    {
        if (_snapPending && !_snapAnimating)
        {
            int nearest = NearestSnapItemIndex;
            if (nearest < 0) return;
            BeginSnap(nearest, 0f);
        }
        if (!_snapAnimating) return;
        double target = _snapTargetOffset;
        int finishedIndex = _snapTargetIndex;
        CancelSnap();
        JumpToOffset((float)target);
        Action<int>? handlers = SnapFinished;
        if (handlers != null)
        {
            try { handlers.Invoke(finishedIndex); }
            catch (Exception ex) { Debug.LogError($"[ListView] SnapFinished handler threw: {ex.Message}\n{ex.StackTrace}"); }
        }
    }

    /// <summary>
    /// Scrolls so the item's start edge is <paramref name="offset"/> design pixels past the viewport's
    /// start edge, easing out over <paramref name="duration"/> seconds (0 jumps). A drag or wheel input
    /// ends the animation. While looping the raw <paramref name="itemIndex"/> is meant, however far away.
    /// </summary>
    public void ScrollToItem(int itemIndex, float offset = 0f, float duration = 0.3f)
    {
        if (!IsInitialized || ScrollRectView == null) return;
        if (!_looping && (uint)itemIndex >= (uint)_itemCount) return;
        if (duration <= 0f)
        {
            JumpToItem(itemIndex, offset);
            return;
        }

        CancelSnap();
        _scrollStartOffset = ScrollOffset;
        _scrollTargetOffset = ClampScroll(ItemStart(itemIndex) + offset);
        _scrollDuration = duration;
        _scrollElapsed = 0f;
        _scrollAnimating = true;
        ScrollRectView.Velocity = Float2.Zero;
    }

    /// <summary><see cref="ScrollToItem"/> without animation: the item's start edge lands <paramref name="offset"/> pixels past the viewport's start edge.</summary>
    public void JumpToItem(int itemIndex, float offset = 0f)
    {
        if (!IsInitialized || ScrollRectView == null) return;
        if (!_looping && (uint)itemIndex >= (uint)_itemCount) return;
        CancelSnap();
        _scrollAnimating = false;
        JumpToOffset((float)ClampScroll(ItemStart(itemIndex) + offset));
    }

    /// <summary>
    /// The first live item and how far its start edge is past the viewport's start edge (negative while
    /// it still starts inside the viewport). With it a list can be rebuilt elsewhere and restored with
    /// <see cref="ScrollToItem"/> at duration 0.
    /// </summary>
    public void GetShownItemFirstIndexAndOffset(out int itemIndex, out float offset)
    {
        itemIndex = FirstShownItemIndex;
        offset = itemIndex >= 0 ? (float)(ScrollOffset - ItemStart(itemIndex)) : 0f;
    }

    /// <summary>Puts the viewport start at <paramref name="offset"/> (content coordinates along <see cref="Arrange"/>) without animation.</summary>
    private void JumpToOffset(float offset)
    {
        if (ScrollRectView == null || _content == null) return;
        EnsureContentRect();
        MoveTo(offset);
        UpdateLayout(force: true);
    }

    /// <summary>Moves the content so the viewport starts at <paramref name="offset"/>, through the ScrollRect so its clamping and notifications apply.</summary>
    private void MoveTo(double offset)
    {
        Float2 position = _content!.AnchoredPosition;
        float along = ScrollSign * (float)offset;
        position = AxisIndex == 0 ? new Float2(along, position.Y) : new Float2(position.X, along);
        ScrollRectView!.MoveContentTo(position);
    }

    private double ClampScroll(double offset) =>
        _looping ? offset : Maths.Clamp(offset, 0d, ScrollableExtent());

    /// <summary>Scroll offset at which the item's snap point sits on the viewport's snap point.</summary>
    private double SnapOffsetOf(int itemIndex)
    {
        double viewport = _viewport != null ? GetAxis(_viewport.ComputedRect.Size) : 0d;
        return ItemStart(itemIndex) + _positions.GetSize(itemIndex) * _itemSnapPivot - viewport * _viewportSnapPivot;
    }

    private void BeginSnap(int itemIndex, float offset)
    {
        _snapTargetIndex = itemIndex;
        _snapTargetOffset = ClampScroll(SnapOffsetOf(itemIndex) + offset);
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
    }

    /// <summary>
    /// The frame's share of the animated motions. A snap waits for the inertia to slow down (or for the
    /// wheel to rest) before it takes over; both motions move the content through <see cref="MoveTo"/>,
    /// and the layout pass that follows re-lays the window out.
    /// </summary>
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
                takeOver = !scrollRect.Inertia || MathF.Abs(GetAxis(scrollRect.Velocity)) <= _snapVelocityThreshold;
            }

            if (takeOver)
            {
                _snapPending = false;
                int nearest = NearestSnapItemIndex;
                if (nearest >= 0) BeginSnap(nearest, 0f);
            }
        }

        if (_snapAnimating)
        {
            double delta = _snapTargetOffset - ScrollOffset;
            if (Math.Abs(delta) < SnapEpsilon)
            {
                FinishSnapImmediately();
                return;
            }
            float share = Maths.Clamp(deltaTime * _snapSpeed, 0f, 1f);
            MoveTo(ScrollOffset + delta * share);
            return;
        }

        if (_scrollAnimating)
        {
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
    }

    private float ScrollableExtent()
    {
        if (_viewport == null) return 0f;
        float extent = TotalSize - GetAxis(_viewport.ComputedRect.Size);
        return Maths.Max(0f, extent);
    }

    /// <summary>Position where the item starts, padding (and whole cycles while looping) included.</summary>
    private double ItemStart(int itemIndex) => _looping ? _positions.GetStart(itemIndex) : _paddingStart + _positions.GetStart(itemIndex);

    private double ItemEnd(int itemIndex) => ItemStart(itemIndex) + _positions.GetSize(itemIndex);

    /// <summary>Index of the item covering a position in content coordinates (a gap belongs to the item before it).</summary>
    private int IndexAt(double position) => _looping ? _positions.GetIndexAt(position) : _positions.GetIndexAt(position - _paddingStart);

    private bool SameCell(int a, int b) => ((long)a - b) % _itemCount == 0;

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
    }

    protected override void OnWheelScrolled()
    {
        if (!_snapEnabled || !IsInitialized) return;
        _snapPending = true;
        _snapAfterWheel = true;
        _snapWheelTimer = WheelSnapDelay;
        _snapTargetIndex = -1;
    }

    protected override ListItem? RequestItem(int itemIndex) => _onGetItemByIndex?.Invoke(this, itemIndex);

    [HotPath]
    protected override void FramePass()
    {
        if (ScrollRectView != null) StepMotion(Time.UnscaledDeltaTime);
        UpdateLayout(force: false);
    }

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
        NotifyNearestSnapIfChanged();
    }

    private void NotifyNearestSnapIfChanged()
    {
        Action<int>? handlers = SnapNearestChanged;
        if (handlers == null) return;
        int nearest = NearestSnapItemIndex;
        if (nearest == _lastNotifiedSnapIndex) return;
        _lastNotifiedSnapIndex = nearest;
        try { handlers.Invoke(nearest); }
        catch (Exception ex) { Debug.LogError($"[ListView] SnapNearestChanged handler threw: {ex.Message}\n{ex.StackTrace}"); }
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
        // While looping every occurrence of the cell shares the recorded size; keep their records in
        // step so PositionShownItems gives them the new extent as well.
        if (_looping) PropagateSize(item.Index, actual);
    }

    private void PropagateSize(int itemIndex, float size)
    {
        for (int i = 0; i < ShownItemCount; i++)
        {
            ListItem other = ShownAt(i)!;
            if (other.Index != itemIndex && SameCell(other.Index, itemIndex)) other.Size = size;
        }
    }

    private void MeasureShownItems()
    {
        for (int i = 0; i < ShownItemCount; i++) MeasureItem(ShownAt(i)!);
    }

    private void RecycleOutsideWindow(float offset, float extent)
    {
        double windowStart = offset - _recycleDistance;
        double windowEnd = offset + extent + _recycleDistance;
        for (int i = ShownItemCount - 1; i >= 0; i--)
        {
            ListItem item = ShownAt(i)!;
            int index = item.Index;
            if (!_looping && index >= _itemCount) { RecycleItem(item); continue; }
            double start = ItemStart(index);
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
        int first = IndexAt(windowStart);
        int last = IndexAt(windowEnd);
        if (!_looping)
        {
            if (first < 0) first = 0;
            if (last >= _itemCount) last = _itemCount - 1;
        }
        // Skip what the window does not touch, with the same inclusive bounds the recycle pass uses:
        // an item ending at or before the window start (a gap lies in between) or starting at or after
        // its end is invisible. Without this the two passes would recycle and re-create such an item
        // every frame.
        while (first <= last && ItemEnd(first) <= windowStart) first++;
        while (last >= first && ItemStart(last) >= windowEnd) last--;
        if (first > last) return false;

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
            double start = ItemStart(item.Index) + GetAxis(item.StartPosOffset);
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

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ReportLoopNeedsCount() =>
        Debug.LogError($"[ListView] '{Name}': an infinite list needs LoopCount > 0 (the number of items per cycle) before Init(-1). The list stays empty.");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ReportLoopIgnoresScrollbars() =>
        Debug.LogWarning($"[ListView] '{Name}': a looping list has no ends, so its ScrollRect runs Unrestricted without scrollbars while it loops.");
}
