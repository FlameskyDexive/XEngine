using System;
using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.Runtime.UI;

/// <summary>
/// Wrapper attached to every instance an <see cref="ItemsView"/> creates. It carries the item's logical
/// position in the data source, the recycling state and user payloads, and turns pointer presses on the
/// item into click and long-press notifications on the view. One physical instance is reused for many
/// logical indices; read <see cref="Index"/> and the user fields every time it is bound.
/// </summary>
public sealed class ListItem : UIBehaviour, IPointerDownHandler, IPointerUpHandler, IPointerClickHandler
{
    [SerializeField] private float _longPressDuration = 0.5f;
    /// <summary>How long a pointer must rest on the item, without the view starting a drag, to raise a long-press.</summary>
    public float LongPressDuration { get => _longPressDuration; set => _longPressDuration = Maths.Max(0f, value); }

    [SerializeIgnore] private bool _pressed;
    [SerializeIgnore] private float _pressDuration;
    [SerializeIgnore] private bool _longPressFired;

    /// <summary>The view that owns this instance, or null while it is idle in a pool.</summary>
    public ItemsView? View { get; internal set; }

    /// <summary>Identity of the physical instance; stable across every recycling.</summary>
    public int Id { get; internal set; }

    /// <summary>Index in the data source, or -1 while the instance is idle.</summary>
    public int Index { get; internal set; } = -1;

    /// <summary>Row of a grid item, or -1 outside a grid.</summary>
    public int Row { get; internal set; } = -1;

    /// <summary>Column of a grid item, or -1 outside a grid.</summary>
    public int Column { get; internal set; } = -1;

    /// <summary>Column (vertical) or row (horizontal) a staggered item sits in, or -1 outside a staggered grid.</summary>
    public int GroupIndex { get; internal set; } = -1;

    /// <summary>Position of the item inside its <see cref="GroupIndex"/>, or -1 outside a staggered grid.</summary>
    public int IndexInGroup { get; internal set; } = -1;

    /// <summary>
    /// True only on the first binding after the instance was created (not when it came back from the
    /// pool). Use it to hook one-time listeners; it is reset when the item is bound.
    /// </summary>
    public bool IsNew { get; internal set; }

    /// <summary>Name of the template this instance was taken from.</summary>
    public string TemplateName { get; internal set; } = string.Empty;

    /// <summary>Gap after this item, per axis. Starts from the template's padding and may be changed while binding.</summary>
    public Float2 Padding { get; set; }

    /// <summary>Extra offset applied to the item's anchored position, per axis.</summary>
    public Float2 StartPosOffset { get; set; }

    /// <summary>Main-axis size the view last recorded for this item.</summary>
    public float Size { get; internal set; }

    /// <summary>The item's root RectTransform.</summary>
    public RectTransform RectTransform => GameObject.RectTransform!;

    /// <summary>Free payload slots for binding code, so most items need no extra component.</summary>
    public object? UserObjectData { get; set; }
    public int UserIntData1 { get; set; }
    public int UserIntData2 { get; set; }
    public string? UserStringData1 { get; set; }
    public string? UserStringData2 { get; set; }

    public override void GenerateMesh(UIMeshBuilder builder, in UIContext context) { }

    public override void OnDisable()
    {
        base.OnDisable();
        CancelPress();
    }

    public void OnPointerDown(PointerEventData e)
    {
        _pressed = true;
        _pressDuration = 0f;
        _longPressFired = false;
    }

    public void OnPointerUp(PointerEventData e) => _pressed = false;

    public void OnPointerClick(PointerEventData e) => View?.RaiseItemClicked(this);

    [HotPath]
    public override void Update()
    {
        if (!_pressed || _longPressFired) return;
        _pressDuration += Time.UnscaledDeltaTime;
        if (_pressDuration < _longPressDuration) return;
        _longPressFired = true;
        _pressed = false;
        View?.RaiseItemLongPressed(this);
    }

    internal void CancelPress()
    {
        _pressed = false;
        _longPressFired = false;
        _pressDuration = 0f;
    }
}
