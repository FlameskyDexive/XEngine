using System;
using XEngine.PaperUI;

namespace XEngine.Editor.GUI.Popups;

internal enum MaterialPresetViewMode { List, Grid, Table }

/// <summary>Installed SearchPicker descriptor rules. View changes never author the selected asset.</summary>
internal sealed class MaterialPresetView
{
    internal float Size { get; private set; } = 1;
    internal MaterialPresetViewMode Mode => Size == 129 ? MaterialPresetViewMode.Table
        : Size >= 33 ? MaterialPresetViewMode.Grid : MaterialPresetViewMode.List;
    internal bool Compact => Size == 1;
    internal bool HasSlider => Mode != MaterialPresetViewMode.Table;
    internal float RowHeight => Mode == MaterialPresetViewMode.Table ? 22 : Compact ? 20 : 40;

    internal bool SetSize(float value)
    {
        // Unity's floating slider has a genuine descriptor gap between 32 and 33.
        if (!float.IsFinite(value) || !((value >= 1 && value <= 32) || (value >= 33 && value <= 129))
            || (value > 128 && value != 129) || value == Size) return false;
        Size = value; return true;
    }

    internal bool Switch(MaterialPresetViewMode mode)
    {
        if (!Enum.IsDefined(mode) || mode == Mode) return false;
        Size = mode == MaterialPresetViewMode.List ? 32 : mode == MaterialPresetViewMode.Grid ? 96 : 129;
        return true;
    }

    internal int Columns(float width) => Mode == MaterialPresetViewMode.Grid
        ? Math.Max(1, (int)MathF.Floor(MathF.Max(0, width) / Size)) : 1;

    internal (float Top, float Height) Range(int visibleIndex, float width)
    {
        int row = Math.Max(0, visibleIndex) / Columns(width);
        float height = Mode == MaterialPresetViewMode.Grid ? Size + 23 : RowHeight;
        return (row * height, height);
    }

    internal float ContentHeight(int count, float width)
    {
        int columns = Columns(width);
        int rows = count <= 0 ? 0 : 1 + (count - 1) / columns;
        return rows * (Mode == MaterialPresetViewMode.Grid ? Size + 23 : RowHeight);
    }

    internal int Navigate(PaperKey key, int selected, int count, float width, float height, bool resultsFocused)
    {
        if (count <= 0) return -1;
        int columns = Columns(width);
        int capacity = Math.Max(1, (int)(height / Range(0, width).Height) * columns);
        int page = Math.Max(1, capacity - 1);
        bool down = key == PaperKey.Down, up = key == PaperKey.Up;
        bool nextPage = key == PaperKey.PageDown, previousPage = key == PaperKey.PageUp;
        if (!resultsFocused && !(down || up || nextPage || previousPage)) return -1;
        if (selected < 0)
            return down ? 0 : up || previousPage ? count - 1 : nextPage ? Math.Min(page, count - 1)
                : key == PaperKey.Home || key == PaperKey.Right ? 0 : key == PaperKey.End || key == PaperKey.Left ? count - 1 : -1;
        int stride = resultsFocused && Mode == MaterialPresetViewMode.Grid ? columns : 1;
        int target = down ? selected + stride : up ? selected - stride : nextPage ? selected + page
            : previousPage ? selected - page : key == PaperKey.Home ? 0 : key == PaperKey.End ? count - 1
            : key == PaperKey.Right ? selected + 1 : key == PaperKey.Left ? selected - 1 : -1;
        return target == -1 && !(up || previousPage || key == PaperKey.Left) ? -1 : Math.Clamp(target, 0, count - 1);
    }
}
