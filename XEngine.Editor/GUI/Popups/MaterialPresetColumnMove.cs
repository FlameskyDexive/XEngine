using System;

namespace XEngine.Editor.GUI.Popups;

/// <summary>Captured header gesture, with the installed strict horizontal threshold and midpoint rule.</summary>
internal sealed class MaterialPresetColumnMove
{
    internal int Column { get; private set; } = -1;
    internal bool Active => Column >= 0;
    internal bool Moving { get; private set; }
    private bool _cancelled;
    private float _startX, _lastX, _sourceLeft;
    private int _destination;
    internal float GhostLeft => _sourceLeft + _lastX - _startX;
    internal float InsertX { get; private set; }

    internal void Begin(MaterialPresetTable table, int column, float x)
    {
        if (Active || (uint)column > 1 || !float.IsFinite(x)) return;
        Column = column; Moving = _cancelled = false; _startX = _lastX = x;
        _sourceLeft = table.GetLeft(column);
    }

    internal void Move(MaterialPresetTable table, float x)
    {
        if (!Active || _cancelled || !float.IsFinite(x)) return;
        _lastX = x;
        if (!Moving && MathF.Abs(x - _startX) <= 5) return;
        Moving = true;
        float firstWidth = table.GetWidth(table.ColumnAt(0));
        int gap = x < firstWidth * .5f ? 0 : x < firstWidth + table.GetWidth(table.ColumnAt(1)) * .5f ? 1 : 2;
        InsertX = gap == 0 ? 0 : gap == 1 ? firstWidth : table.Width;
        int source = Column == table.ColumnAt(0) ? 0 : 1;
        _destination = gap > source ? gap - 1 : gap;
    }

    internal void Cancel() { if (Active) { _cancelled = true; Moving = false; } }
    internal void Abort() { Column = -1; Moving = _cancelled = false; }

    internal bool End(MaterialPresetTable table, out bool click)
    {
        click = Active && !Moving && !_cancelled;
        bool changed = Moving && !_cancelled && table.MoveColumn(Column, _destination);
        Abort(); return changed;
    }
}
