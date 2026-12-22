using System;

namespace XEngine.Editor.GUI.Popups;

/// <summary>Current picker column widths; cross-opening saved configuration is a separate surface.</summary>
internal sealed class MaterialPresetTable
{
    internal float LabelWidth { get; private set; } = 145;
    internal float DescriptionWidth { get; private set; } = 145;
    internal float Width => LabelWidth + DescriptionWidth;
    internal bool Reversed { get; private set; }
    private float _labelNominalWidth = 145;
    private float _descriptionNominalWidth = 145;
    private float _lastDelta;
    private int _resizingColumn = -1;

    internal int ColumnAt(int displayIndex) => Reversed ? 1 - displayIndex : displayIndex;
    internal float GetWidth(int column) => column == 0 ? LabelWidth : DescriptionWidth;
    internal float GetLeft(int column) => column == ColumnAt(0) ? 0 : GetWidth(ColumnAt(0));

    internal bool MoveColumn(int column, int displayIndex)
    {
        if ((uint)column > 1 || (uint)displayIndex > 1) return false;
        bool reversed = column == 0 ? displayIndex == 1 : displayIndex == 0;
        if (Reversed == reversed) return false;
        Reversed = reversed; return true;
    }

    private void SetWidth(int column, float width, bool nominal)
    {
        if (column == 0) { LabelWidth = width; if (nominal) _labelNominalWidth = width; }
        else { DescriptionWidth = width; if (nominal) _descriptionNominalWidth = width; }
    }

    internal void BeginResize(int column)
    {
        _resizingColumn = (uint)column <= 1 ? column : -1;
        _lastDelta = 0;
    }

    internal bool DragResize(float totalDelta, float viewportWidth)
    {
        if (_resizingColumn < 0 || !float.IsFinite(totalDelta) || !float.IsFinite(viewportWidth) || viewportWidth <= 0) return false;
        float beforeLabel = LabelWidth, beforeDescription = DescriptionWidth;
        float width = GetWidth(_resizingColumn);
        float delta = Math.Clamp(width + (totalDelta - _lastDelta), 35, 8_388_608) - width;
        _lastDelta = totalDelta; // Consume pointer motion even when a minimum blocks resizing.
        if (_resizingColumn == ColumnAt(1))
            SetWidth(_resizingColumn, width + delta, nominal: true);
        else
        {
            int right = ColumnAt(1);
            float rightWidth = GetWidth(right), nominalWidth = right == 0 ? _labelNominalWidth : _descriptionNominalWidth;
            // Distribution follows display order, while both widths follow column identity.
            if (delta < 0)
                rightWidth += MathF.Min(-delta, MathF.Max(0, nominalWidth - rightWidth));
            else if (Width + delta >= viewportWidth)
            {
                delta = MathF.Min(delta, rightWidth - 35);
                rightWidth -= delta;
            }
            SetWidth(right, rightWidth, nominal: false);
            SetWidth(_resizingColumn, width + delta, nominal: true);
        }
        return LabelWidth != beforeLabel || DescriptionWidth != beforeDescription;
    }

    internal void EndResize() => _resizingColumn = -1;
}
