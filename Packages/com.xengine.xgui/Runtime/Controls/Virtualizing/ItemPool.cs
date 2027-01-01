using System;
using System.Collections.Generic;
using XEngine.Runtime;

namespace XEngine.Runtime.UI;

/// <summary>
/// Free list of <see cref="ListItem"/> instances for one <see cref="ItemTemplateData"/>. Instances are
/// never destroyed while the view lives; a recycled item is deactivated and handed out again later.
/// </summary>
public sealed class ItemPool
{
    private readonly ItemsView _view;
    private readonly ItemTemplateData _template;
    private readonly List<ListItem> _idle = new(32);
    private readonly List<ListItem> _created = new(32);
    private XEngine.Vector.Float2 _authoredSize;
    private bool _hasAuthoredSize;

    public ItemPool(ItemsView view, ItemTemplateData template)
    {
        _view = view;
        _template = template;
    }

    public ItemTemplateData Template => _template;

    /// <summary>Key items are taken by (<see cref="ItemTemplateData.Name"/>).</summary>
    public string Name => _template.Name;

    /// <summary>Instances waiting to be handed out.</summary>
    public int IdleCount => _idle.Count;

    /// <summary>Every instance this pool ever created (shown + idle).</summary>
    public int CreatedCount => _created.Count;

    /// <summary>
    /// Takes an idle instance or creates one. The instance comes back active, parented under the
    /// content, with the template defaults applied; <see cref="ListItem.IsNew"/> is true only when it
    /// was just created.
    /// </summary>
    public ListItem Get()
    {
        ListItem item;
        int last = _idle.Count - 1;
        if (last >= 0)
        {
            item = _idle[last];
            _idle.RemoveAt(last);
            item.IsNew = false;
            if (_hasAuthoredSize) item.RectTransform.SizeDelta = _authoredSize;
        }
        else
        {
            item = _view.CreateItemInstance(_template) ?? throw new InvalidOperationException(
                $"Item template '{_template.Name}' of '{_view.Name}' has no usable Template or Prefab.");
            if (!_hasAuthoredSize)
            {
                _authoredSize = item.RectTransform.SizeDelta;
                _hasAuthoredSize = true;
            }
            item.Id = _view.AllocateItemId();
            _created.Add(item);
            item.IsNew = true;
        }

        if (!item.GameObject.Enabled) item.GameObject.Enabled = true;
        item.View = _view;
        item.Index = -1;
        item.Row = -1;
        item.Column = -1;
        item.GroupIndex = -1;
        item.IndexInGroup = -1;
        item.TemplateName = _template.Name;
        item.Padding = _template.Padding;
        item.StartPosOffset = _template.Offset;
        item.Size = 0f;
        return item;
    }

    /// <summary>Deactivates the item and keeps it for the next <see cref="Get"/>.</summary>
    public void Recycle(ListItem item)
    {
        item.View = null;
        item.Index = -1;
        item.GameObject.Enabled = false;
        _idle.Add(item);
    }

    /// <summary>Creates up to <paramref name="count"/> idle instances without activating them.</summary>
    public void Prewarm(int count)
    {
        for (int i = _idle.Count; i < count; i++)
        {
            ListItem? item = _view.CreateItemInstance(_template);
            if (item == null) return;
            if (!_hasAuthoredSize)
            {
                _authoredSize = item.RectTransform.SizeDelta;
                _hasAuthoredSize = true;
            }
            item.Id = _view.AllocateItemId();
            _created.Add(item);
            _idle.Add(item);
        }
    }

    /// <summary>Destroys every instance this pool created.</summary>
    public void Clear()
    {
        for (int i = 0; i < _created.Count; i++)
        {
            ListItem item = _created[i];
            if (item.IsDisposed || item.GameObject.IsDisposed) continue;
            item.GameObject.Dispose();
        }
        _created.Clear();
        _idle.Clear();
    }
}
