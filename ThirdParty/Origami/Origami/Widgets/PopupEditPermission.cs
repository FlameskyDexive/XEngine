using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;

namespace XEngine.OrigamiUI;

/// <summary>Preserve the drawing scope's permission through deferred input callbacks.</summary>
internal readonly struct PopupEditPermission
{
    private const string KeyEditable = "drop_editable";
    private readonly Paper _paper;
    private readonly int _id;
    private readonly bool _editable;
    private PopupEditPermission(Paper paper, int id, bool editable)
    {
        _paper = paper;
        _id = id;
        _editable = editable;
    }

    internal static PopupEditPermission Capture(Paper paper, ElementHandle trigger, bool editable)
    {
        // The storage is object-based; avoid boxing a bool on every unchanged frame.
        if (paper.GetElementStorage(trigger, KeyEditable, false) != editable)
            paper.SetElementStorage(trigger, KeyEditable, editable);
        if (!editable && paper.GetElementStorage(trigger, DropdownInternal.KeyOpen, false))
            paper.SetElementStorage(trigger, DropdownInternal.KeyOpen, false);
        return new(paper, trigger.Data.ID, editable);
    }
    internal bool TryGetEditableTrigger(out ElementHandle trigger)
    {
        trigger = default;
        if (!_editable) return false;
        trigger = _paper.FindElementByID(_id);
        return trigger.IsValid && _paper.GetElementStorage(trigger, KeyEditable, false);
    }
}
