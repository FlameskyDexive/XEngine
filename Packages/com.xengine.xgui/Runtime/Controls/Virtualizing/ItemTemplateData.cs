using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime.UI;

/// <summary>
/// One item template of an <see cref="ItemsView"/>: where instances come from, how much room an item
/// of this template occupies before it is measured, and the gap that follows it. Items are taken by
/// name through <see cref="ItemsView.NewItem"/>.
/// </summary>
public sealed class ItemTemplateData
{
    [SerializeField] private string _name = "Item";
    /// <summary>Key passed to <see cref="ItemsView.NewItem"/> to take an instance of this template.</summary>
    public string Name { get => _name; set => _name = value ?? string.Empty; }

    [SerializeField] private RectTransform? _template;
    /// <summary>
    /// Scene object cloned for every instance. Keep it as a disabled child of the view (the
    /// <see cref="Dropdown.ItemTemplate"/> pattern); it never renders and is never bound.
    /// </summary>
    public RectTransform? Template { get => _template; set => _template = value; }

    [SerializeField] private PrefabAsset? _prefab;
    /// <summary>Alternative to <see cref="Template"/>: a prefab asset instantiated for every instance.</summary>
    public PrefabAsset? Prefab { get => _prefab; set => _prefab = value; }

    [SerializeField] private Float2 _padding;
    /// <summary>Gap after an item of this template, per axis. Overridable per item through <see cref="ListItem.Padding"/>.</summary>
    public Float2 Padding { get => _padding; set => _padding = value; }

    [SerializeField] private Float2 _offset;
    /// <summary>Position offset applied to every item of this template (see <see cref="ListItem.StartPosOffset"/>).</summary>
    public Float2 Offset { get => _offset; set => _offset = value; }

    [SerializeField] private int _prewarmCount;
    /// <summary>Instances created up front when the view initializes, so the first scrolls do not instantiate.</summary>
    public int PrewarmCount { get => _prewarmCount; set => _prewarmCount = Maths.Max(0, value); }

    [SerializeField] private Float2 _defaultSize;
    /// <summary>
    /// Size assumed for an item of this template before it is measured; a view uses the component along
    /// its arrange axis. Zero (the default) takes the scene template's authored size instead, so an item
    /// authored 48 px tall is never stretched to a stale default. Required for prefab sources.
    /// </summary>
    public Float2 DefaultSize { get => _defaultSize; set => _defaultSize = value; }

    /// <summary>True when the entry can produce instances.</summary>
    public bool HasSource => Template != null || Prefab != null;

    /// <summary>The size unseen items are assumed to have: <see cref="DefaultSize"/>, or the scene template's authored size when it is zero.</summary>
    public Float2 ResolveDefaultSize()
    {
        if (_defaultSize.X > 0f || _defaultSize.Y > 0f) return _defaultSize;
        RectTransform? template = Template;
        return template != null && !template.GameObject.IsDisposed ? template.SizeDelta : new Float2(100f, 100f);
    }
}
