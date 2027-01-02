using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.Runtime.UI;

/// <summary>
/// Shared half of the virtualized views. The view sits next to a <see cref="XGUI.ScrollRect"/>, which
/// keeps owning input, inertia and scrollbars; the view sizes the content, keeps only the items near
/// the viewport alive and recycles the rest through per-template pools. Subclasses decide where the
/// item with a given index goes and run their own layout pass every frame the scroll offset changes.
/// Items exist only while the view is initialized at runtime; nothing is virtualized in edit mode.
/// </summary>
public abstract class ItemsView : UIBehaviour
{
    [SerializeField] private List<ItemTemplateData> _itemTemplates = new();
    /// <summary>
    /// Templates items are taken from, by <see cref="ItemTemplateData.Name"/>. Edit the list before
    /// <see cref="IsInitialized"/> (the inspector edits the same list).
    /// </summary>
    public List<ItemTemplateData> ItemTemplates => _itemTemplates;

    [SerializeIgnore] protected ScrollRect? _scrollRect;
    [SerializeIgnore] protected RectTransform? _content;
    [SerializeIgnore] protected RectTransform? _viewport;
    [SerializeIgnore] private ItemPool[] _pools = Array.Empty<ItemPool>();
    [SerializeIgnore] private readonly List<ListItem> _shownItems = new(64);
    [SerializeIgnore] private int _nextItemId = 1;
    [SerializeIgnore] private bool _isInitialized;
    [SerializeIgnore] protected bool _itemsDirty = true;
    [SerializeIgnore] private int _refreshIndex = -1;

    /// <summary>The <see cref="ScrollRect"/> this view drives.</summary>
    public ScrollRect? ScrollRectView => _scrollRect;

    /// <summary>The rect whose children are the live items (the ScrollRect's content).</summary>
    public RectTransform? Content => _content;

    /// <summary>The rect items are kept visible inside (the ScrollRect's viewport).</summary>
    public RectTransform? Viewport => _viewport;

    /// <summary>True once the subclass has been initialized with a data source.</summary>
    public bool IsInitialized => _isInitialized;

    /// <summary>Items currently instantiated and positioned, ordered by index.</summary>
    public IReadOnlyList<ListItem> ShownItems => _shownItems;

    /// <summary>Number of live items.</summary>
    public int ShownItemCount => _shownItems.Count;

    /// <summary>Instances alive across every pool (live + idle).</summary>
    public int InstantiatedItemCount
    {
        get
        {
            int count = 0;
            for (int i = 0; i < _pools.Length; i++) count += _pools[i].CreatedCount;
            return count;
        }
    }

    /// <summary>Instances waiting in the pools.</summary>
    public int IdleItemCount
    {
        get
        {
            int count = 0;
            for (int i = 0; i < _pools.Length; i++) count += _pools[i].IdleCount;
            return count;
        }
    }

    /// <summary>A live item was clicked (press and release on the same item).</summary>
    public event Action<ListItem>? ItemClicked;

    /// <summary>A pointer rested on a live item past its <see cref="ListItem.LongPressDuration"/> without the view starting a drag.</summary>
    public event Action<ListItem>? ItemLongPressed;

    public override void GenerateMesh(UIMeshBuilder builder, in UIContext context) { }

    public override void OnEnable()
    {
        base.OnEnable();
        AttachToScrollRect();
    }

    public override void OnDisable()
    {
        DetachFromScrollRect();
        base.OnDisable();
    }

    public override void OnRemovedFromScene()
    {
        DetachFromScrollRect();
        DestroyAllItems();
        _shownItems.Clear();
        _isInitialized = false;
        _itemsDirty = true;
    }

    [HotPath]
    public override void LateUpdate()
    {
        if (!_isInitialized || _content == null) return;
        FramePass();
    }

    /// <summary>
    /// Takes an instance of the named template for the item being bound. Call it from the
    /// <c>onGetItem</c> callback, fill the instance, and return it. The instance is live, parented
    /// under the content and carries the template defaults; <see cref="ListItem.IsNew"/> tells whether
    /// it was just created or came back from the pool. Returns null (with an error) for an unknown name.
    /// </summary>
    public ListItem? NewItem(string templateName)
    {
        // While an item is being refreshed, the callback takes the live instance again instead of
        // creating a second one for the same index.
        if (_refreshIndex >= 0)
        {
            int position = FindShown(_refreshIndex);
            if (position >= 0)
            {
                ListItem live = _shownItems[position];
                if (string.Equals(live.TemplateName, templateName, StringComparison.Ordinal))
                {
                    live.IsNew = false;
                    return live;
                }
            }
        }

        ItemPool? pool = FindPool(templateName);
        if (pool == null)
        {
            ReportUnknownTemplate(in templateName);
            return null;
        }
        return pool.Get();
    }

    /// <summary>The live item bound to <paramref name="itemIndex"/>, or null when that index is not on screen.</summary>
    public ListItem? GetShownItem(int itemIndex)
    {
        int position = FindShown(itemIndex);
        return position >= 0 ? _shownItems[position] : null;
    }

    /// <summary>The live item at <paramref name="shownIndex"/> in <see cref="ShownItems"/> order.</summary>
    public ListItem? GetShownItemByIndex(int shownIndex) =>
        (uint)shownIndex < (uint)_shownItems.Count ? _shownItems[shownIndex] : null;

    /// <summary>
    /// Asks the data source for the item at <paramref name="itemIndex"/> again, keeping its position.
    /// Nothing happens while that index is not on screen.
    /// </summary>
    public void RefreshItem(int itemIndex)
    {
        int position = FindShown(itemIndex);
        if (position < 0) return;
        ListItem current = _shownItems[position];
        _refreshIndex = itemIndex;
        ListItem? replacement;
        try { replacement = RequestItem(itemIndex); }
        finally { _refreshIndex = -1; }

        if (replacement == null)
        {
            RecycleItem(current);
            _itemsDirty = true;
            return;
        }

        if (!ReferenceEquals(replacement, current))
        {
            // The callback handed back a different template for this index: swap the instance.
            RecycleItem(current);
            replacement.Index = itemIndex;
            InsertShown(replacement);
        }
        _itemsDirty = true;
    }

    /// <summary>Asks the data source for every live item again (for example after the whole list changed).</summary>
    public void RefreshAllShownItems()
    {
        for (int i = _shownItems.Count - 1; i >= 0; i--) RefreshItem(_shownItems[i].Index);
        _itemsDirty = true;
    }

    /// <summary>Recycles every live item. The view re-populates from its data source on the next frame.</summary>
    public void ReleaseAllItems()
    {
        RecycleAllShown();
        _itemsDirty = true;
    }

    /// <summary>The subclass layout pass; runs every frame once initialized.</summary>
    protected abstract void FramePass();

    /// <summary>Asks the data source for the item at <paramref name="itemIndex"/>; null means "no item here".</summary>
    protected abstract ListItem? RequestItem(int itemIndex);

    /// <summary>A drag or wheel input is taking over; drop any animated motion.</summary>
    protected virtual void OnUserMotionBegan() { }

    /// <summary>Forces the next frame pass to re-run the layout even if the scroll offset did not move.</summary>
    protected void MarkItemsDirty() => _itemsDirty = true;

    /// <summary>True when something asked for a re-layout since the last pass.</summary>
    protected bool ItemsDirty => _itemsDirty;

    /// <summary>Clears the dirty flag; call at the end of a pass that consumed it.</summary>
    protected void ClearItemsDirty() => _itemsDirty = false;

    /// <summary>Connects to the sibling ScrollRect and takes its content and viewport.</summary>
    protected void AttachToScrollRect()
    {
        if (_scrollRect != null) return;
        ScrollRect? scrollRect = GameObject.GetComponent<ScrollRect>();
        if (scrollRect == null)
        {
            ReportMissingScrollRect();
            return;
        }

        _scrollRect = scrollRect;
        _content = scrollRect.Content;
        _viewport = scrollRect.Viewport;
        scrollRect.OnDragBegan += HandleDragBegan;
        scrollRect.OnWheelScrolled += HandleWheelScrolled;
        scrollRect.OnDragEnded += HandleDragEnded;
    }

    private void DetachFromScrollRect()
    {
        if (_scrollRect == null) return;
        _scrollRect.OnDragBegan -= HandleDragBegan;
        _scrollRect.OnWheelScrolled -= HandleWheelScrolled;
        _scrollRect.OnDragEnded -= HandleDragEnded;
        _scrollRect = null;
    }

    private void HandleDragBegan()
    {
        CancelItemPresses();
        OnUserMotionBegan();
    }

    private void HandleWheelScrolled()
    {
        OnUserMotionBegan();
        OnWheelScrolled();
    }

    private void HandleDragEnded()
    {
        CancelItemPresses();
        OnDragEnded();
    }

    /// <summary>The drag gesture on the ScrollRect ended; snap-to-item starts from here.</summary>
    protected virtual void OnDragEnded() { }

    /// <summary>A wheel or trackpad scroll moved the content; runs after <see cref="OnUserMotionBegan"/>.</summary>
    protected virtual void OnWheelScrolled() { }

    /// <summary>Re-reads the ScrollRect's content and viewport (after they were reassigned) and refreshes the content rect.</summary>
    protected void RefreshScrollRectTargets()
    {
        if (_scrollRect == null) return;
        _content = _scrollRect.Content;
        _viewport = _scrollRect.Viewport;
        EnsureContentRect();
    }

    /// <summary>
    /// Recomputes the content rect from the viewport rect right away, so ScrollRect clamping and the
    /// scrollbar see a size the view just wrote without waiting for the canvas layout pass.
    /// </summary>
    protected void EnsureContentRect()
    {
        if (_content == null) return;
        RectTransform parent = _content.GameObject.Transform?.Parent?.GameObject.RectTransform ?? _viewport;
        if (parent != null) _content.ComputeRect(parent.ComputedRect);
    }

    protected void SetInitialized(bool initialized) => _isInitialized = initialized;

    /// <summary>Builds one pool per template that has a source and pre-warms them.</summary>
    protected void BuildPools()
    {
        DestroyAllItems();
        List<ItemPool> pools = new(_itemTemplates.Count);
        for (int i = 0; i < _itemTemplates.Count; i++)
        {
            ItemTemplateData template = _itemTemplates[i];
            if (!template.HasSource) continue;
            ItemPool pool = new(this, template);
            pool.Prewarm(template.PrewarmCount);
            pools.Add(pool);
        }
        _pools = pools.ToArray();
    }

    protected ItemPool? FindPool(string templateName)
    {
        for (int i = 0; i < _pools.Length; i++)
        {
            if (string.Equals(_pools[i].Name, templateName, StringComparison.Ordinal)) return _pools[i];
        }
        return null;
    }

    protected ItemPool? FindPoolOf(ListItem item)
    {
        for (int i = 0; i < _pools.Length; i++)
        {
            if (string.Equals(_pools[i].Name, item.TemplateName, StringComparison.Ordinal)) return _pools[i];
        }
        return null;
    }

    /// <summary>Binary search over <see cref="ShownItems"/> (ordered by <see cref="ListItem.Index"/>).</summary>
    protected int FindShown(int itemIndex)
    {
        int low = 0, high = _shownItems.Count - 1;
        while (low <= high)
        {
            int mid = low + ((high - low) >> 1);
            int value = _shownItems[mid].Index;
            if (value == itemIndex) return mid;
            if (value < itemIndex) low = mid + 1;
            else high = mid - 1;
        }
        return ~low;
    }

    protected ListItem? ShownAt(int position) =>
        (uint)position < (uint)_shownItems.Count ? _shownItems[position] : null;

    protected void InsertShown(ListItem item)
    {
        int position = FindShown(item.Index);
        if (position >= 0) position++;
        else position = ~position;
        _shownItems.Insert(position, item);
    }

    protected void RemoveShownAt(int position)
    {
        if ((uint)position >= (uint)_shownItems.Count) return;
        _shownItems.RemoveAt(position);
    }

    protected void RecycleItem(ListItem item)
    {
        int position = FindShown(item.Index);
        if (position >= 0 && ReferenceEquals(_shownItems[position], item)) _shownItems.RemoveAt(position);
        ItemPool? pool = FindPoolOf(item);
        if (pool != null) pool.Recycle(item);
        else if (!item.GameObject.IsDisposed) item.GameObject.Dispose();
    }

    protected void RecycleAllShown()
    {
        for (int i = _shownItems.Count - 1; i >= 0; i--) RecycleItem(_shownItems[i]);
    }

    protected void DestroyAllItems()
    {
        _shownItems.Clear();
        for (int i = 0; i < _pools.Length; i++) _pools[i].Clear();
        _pools = Array.Empty<ItemPool>();
    }

    protected void CancelItemPresses()
    {
        for (int i = 0; i < _shownItems.Count; i++) _shownItems[i].CancelPress();
    }

    internal int AllocateItemId() => _nextItemId++;

    internal ListItem? CreateItemInstance(ItemTemplateData template)
    {
        GameObject? instance = null;
        if (template.Prefab != null)
        {
            instance = template.Prefab.Instantiate();
            instance?.EnsureRectTransform();
        }
        else if (template.Template != null && !template.Template.GameObject.IsDisposed)
        {
            EchoObject snapshot = Serializer.Serialize(typeof(GameObject), template.Template.GameObject);
            instance = Serializer.Deserialize<GameObject>(snapshot);
            instance?.EnsureRectTransform();
        }

        if (instance == null)
        {
            ReportUnusableTemplate(template.Name);
            return null;
        }

        instance.Enabled = false;
        if (_content != null) instance.SetParent(_content.GameObject, worldPositionStays: false);
        return instance.AddComponent<ListItem>();
    }

    internal void RaiseItemClicked(ListItem item)
    {
        Action<ListItem>? handlers = ItemClicked;
        if (handlers == null) return;
        try { handlers.Invoke(item); }
        catch (Exception ex) { ReportHandlerError("ItemClicked", ex); }
    }

    internal void RaiseItemLongPressed(ListItem item)
    {
        Action<ListItem>? handlers = ItemLongPressed;
        if (handlers == null) return;
        try { handlers.Invoke(item); }
        catch (Exception ex) { ReportHandlerError("ItemLongPressed", ex); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ReportUnknownTemplate(in string templateName) =>
        Debug.LogError($"[ItemsView] '{Name}': no item template named '{templateName}'. Known: {DescribeTemplates()}");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ReportMissingScrollRect() =>
        Debug.LogError($"[ItemsView] '{Name}' ({GetType().Name}) needs a ScrollRect on the same GameObject.");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ReportUnusableTemplate(string name) =>
        Debug.LogError($"[ItemsView] item template '{name}' has neither a scene Template nor a Prefab.");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ReportHandlerError(string eventName, Exception ex) =>
        Debug.LogError($"[ItemsView] {eventName} handler threw: {ex.Message}\n{ex.StackTrace}");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private string DescribeTemplates()
    {
        var names = new List<string>(_pools.Length);
        for (int i = 0; i < _pools.Length; i++) names.Add(_pools[i].Name);
        return names.Count == 0 ? "(none)" : string.Join(", ", names);
    }
}
