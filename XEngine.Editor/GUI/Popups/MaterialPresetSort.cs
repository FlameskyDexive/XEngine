using System;
using System.Collections.Generic;

namespace XEngine.Editor.GUI.Popups;

/// <summary>Two-column Search header sort descriptions, retained by the current picker.</summary>
internal sealed class MaterialPresetSort
{
    internal readonly record struct Column(int Index, bool Descending);
    private readonly List<Column> _columns = new(2);
    internal bool Active { get; private set; }
    internal int Count => _columns.Count;
    internal Column this[int index] => _columns[index];

    internal int Order(int column)
    {
        for (int i = 0; i < _columns.Count; i++) if (_columns[i].Index == column) return i;
        return -1;
    }

    internal void Click(int column, bool shiftOnly, bool actionOnly)
    {
        if ((uint)column > 1) return;
        Active = true;
        int order = Order(column);
        if (shiftOnly && order >= 0) { _columns.RemoveAt(order); return; }
        var next = new Column(column, order >= 0 && !_columns[order].Descending);
        if (!actionOnly) { _columns.Clear(); _columns.Add(next); }
        else if (order >= 0) _columns[order] = next;
        else _columns.Add(next);
    }

    internal static int CompareValue(string? a, string? b, bool descending)
    {
        if (a == null) return b == null ? 0 : 1;
        if (b == null) return -1;
        int comparison = StringComparer.OrdinalIgnoreCase.Compare(a, b);
        return descending ? -comparison : comparison;
    }
}
