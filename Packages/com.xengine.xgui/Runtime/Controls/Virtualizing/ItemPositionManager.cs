using System;

namespace XEngine.Runtime.UI;

/// <summary>
/// Index ↔ position bookkeeping for a one-dimensional run of variable-size cells. A Fenwick tree over
/// the cell extents gives O(log n) for "where does item i start", "which item covers position p" and
/// size updates, so lists of a hundred thousand items scroll, jump and resize without O(n) work per
/// change. A cell is the item's size plus the gap that follows it; sizes that were never reported
/// fall back to <see cref="DefaultSize"/>.
/// </summary>
public sealed class ItemPositionManager
{
    private double[] _tree = new double[1];
    private float[] _sizes = new float[0];
    private float[] _gaps = new float[0];
    private float _defaultSize = 100f;
    private int _count;

    /// <summary>Number of cells.</summary>
    public int Count => _count;

    /// <summary>Size assumed for every cell whose size was never reported.</summary>
    public float DefaultSize
    {
        get => _defaultSize;
        set
        {
            if (MathF.Abs(value - _defaultSize) < 1e-6f) return;
            _defaultSize = MathF.Max(0f, value);
            Rebuild();
        }
    }

    /// <summary>Sum of every cell.</summary>
    public double TotalSize => _count == 0 ? 0d : Prefix(_count);

    /// <summary>Re-creates the run with every cell at <see cref="DefaultSize"/> and no gaps.</summary>
    public void Reset(int count, float defaultSize)
    {
        _count = Math.Max(0, count);
        _defaultSize = MathF.Max(0f, defaultSize);
        Array.Resize(ref _sizes, _count);
        Array.Resize(ref _gaps, _count);
        Array.Resize(ref _tree, _count + 1);
        Array.Fill(_sizes, -1f, 0, _count);
        Array.Fill(_gaps, 0f, 0, _count);
        Rebuild();
    }

    /// <summary>
    /// Grows or shrinks the run, keeping every size already reported. New cells start at
    /// <see cref="DefaultSize"/>. O(n).
    /// </summary>
    public void SetCount(int count)
    {
        count = Math.Max(0, count);
        if (count == _count) return;
        int keep = Math.Min(count, _count);
        float[] sizes = new float[count];
        float[] gaps = new float[count];
        Array.Fill(sizes, -1f);
        Array.Copy(_sizes, sizes, keep);
        Array.Copy(_gaps, gaps, keep);
        _sizes = sizes;
        _gaps = gaps;
        _count = count;
        Array.Resize(ref _tree, _count + 1);
        Rebuild();
    }

    /// <summary>True once a size was reported for the item.</summary>
    public bool IsSizeKnown(int index) => index >= 0 && index < _count && _sizes[index] >= 0f;

    /// <summary>The item's reported size, or <see cref="DefaultSize"/> while it is unknown.</summary>
    public float GetSize(int index) => _sizes[index] >= 0f ? _sizes[index] : _defaultSize;

    /// <summary>The gap that follows the item.</summary>
    public float GetGap(int index) => _gaps[index];

    /// <summary>Sets the item's size and gap; O(log n).</summary>
    public void SetSize(int index, float size, float gap)
    {
        if ((uint)index >= (uint)_count) return;
        size = MathF.Max(0f, size);
        float known = _sizes[index];
        if (known >= 0f && MathF.Abs(known - size) < 1e-4f && MathF.Abs(_gaps[index] - gap) < 1e-4f) return;
        double old = Cell(index);
        _sizes[index] = size;
        _gaps[index] = gap;
        Add(index + 1, size + (double)gap - old);
    }

    /// <summary>Position where the item starts, measured from the start of the run.</summary>
    public double GetStart(int index) => Prefix(index);

    /// <summary>Position where the item (gap excluded) ends.</summary>
    public double GetEnd(int index) => Prefix(index) + GetSize(index);

    /// <summary>
    /// Index of the item covering <paramref name="position"/>; <see cref="Count"/> when the position
    /// lies beyond the run.
    /// </summary>
    public int GetIndexAt(double position)
    {
        if (_count == 0) return 0;
        int pos = 0;
        int bit = 1;
        while ((bit << 1) <= _count) bit <<= 1;
        for (; bit > 0; bit >>= 1)
        {
            int next = pos + bit;
            if (next > _count) continue;
            if (_tree[next] > position) continue;
            pos = next;
            position -= _tree[next];
        }
        return pos;
    }

    private double Cell(int index)
    {
        float size = _sizes[index];
        return (size >= 0f ? size : _defaultSize) + (double)_gaps[index];
    }

    private double Prefix(int count)
    {
        double sum = 0d;
        for (; count > 0; count -= count & -count) sum += _tree[count];
        return sum;
    }

    private void Add(int i, double delta)
    {
        for (; i <= _count; i += i & -i) _tree[i] += delta;
    }

    private void Rebuild()
    {
        Array.Clear(_tree, 0, _tree.Length);
        for (int i = 0; i < _count; i++) Add(i + 1, Cell(i));
    }
}
