using System;

namespace XEngine.Runtime.UI;

/// <summary>
/// Index ↔ position bookkeeping for a one-dimensional run of variable-size cells. A Fenwick tree over
/// the cell extents gives O(log n) for "where does item i start", "which item covers position p" and
/// size updates, so lists of a hundred thousand items scroll, jump and resize without O(n) work per
/// change. A cell is the item's size plus the gap that follows it; sizes that were never reported
/// fall back to <see cref="DefaultSize"/>. A run may also loop (<see cref="SetLoop"/>): the cells then
/// repeat forever in both directions and every integer index maps onto one of them.
/// </summary>
public sealed class ItemPositionManager
{
    private double[] _tree = new double[1];
    private float[] _sizes = new float[0];
    private float[] _gaps = new float[0];
    private float _defaultSize = 100f;
    private int _count;
    private int _loopCount;
    private double _loopPaddingStart;
    private double _loopPaddingEnd;

    /// <summary>Number of cells.</summary>
    public int Count => _count;

    /// <summary>Number of cells per cycle while looping, else 0.</summary>
    public int LoopCount => _loopCount;

    /// <summary>True while the run repeats forever in both directions.</summary>
    public bool IsLooping => _loopCount > 0;

    /// <summary>Length of one cycle while looping: start padding + every cell + end padding.</summary>
    public double CycleSize => _loopPaddingStart + TotalSize + _loopPaddingEnd;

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

    /// <summary>Re-creates the run as a finite run with every cell at <see cref="DefaultSize"/> and no gaps.</summary>
    public void Reset(int count, float defaultSize)
    {
        _count = Math.Max(0, count);
        _loopCount = 0;
        _loopPaddingStart = 0d;
        _loopPaddingEnd = 0d;
        _defaultSize = MathF.Max(0f, defaultSize);
        Array.Resize(ref _sizes, _count);
        Array.Resize(ref _gaps, _count);
        Array.Resize(ref _tree, _count + 1);
        Array.Fill(_sizes, -1f, 0, _count);
        Array.Fill(_gaps, 0f, 0, _count);
        Rebuild();
    }

    /// <summary>
    /// Makes the run repeat forever in both directions: every integer index maps onto one of the
    /// <paramref name="loopCount"/> cells (index −1 is the last cell of the previous cycle), and positions
    /// wrap every cycle of <paramref name="paddingStart"/> + cells + <paramref name="paddingEnd"/>. While
    /// looping, every index-based member accepts any index and the size of a cell is shared by all of its
    /// occurrences. Call it after <see cref="Reset"/>; pass 0 to return to a finite run.
    /// </summary>
    public void SetLoop(int loopCount, double paddingStart, double paddingEnd)
    {
        _loopCount = Math.Max(0, loopCount);
        _loopPaddingStart = Math.Max(0d, paddingStart);
        _loopPaddingEnd = Math.Max(0d, paddingEnd);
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

    /// <summary>True once a size was reported for the item (any of its occurrences while looping).</summary>
    public bool IsSizeKnown(int index)
    {
        int cell = CellOf(index);
        return cell >= 0 && cell < _count && _sizes[cell] >= 0f;
    }

    /// <summary>The item's reported size, or <see cref="DefaultSize"/> while it is unknown.</summary>
    public float GetSize(int index)
    {
        int cell = CellOf(index);
        return _sizes[cell] >= 0f ? _sizes[cell] : _defaultSize;
    }

    /// <summary>The gap that follows the item.</summary>
    public float GetGap(int index) => _gaps[CellOf(index)];

    /// <summary>Sets the item's size and gap; O(log n). While looping this applies to every occurrence.</summary>
    public void SetSize(int index, float size, float gap)
    {
        int cell = CellOf(index);
        if ((uint)cell >= (uint)_count) return;
        size = MathF.Max(0f, size);
        float known = _sizes[cell];
        if (known >= 0f && MathF.Abs(known - size) < 1e-4f && MathF.Abs(_gaps[cell] - gap) < 1e-4f) return;
        double old = Cell(cell);
        _sizes[cell] = size;
        _gaps[cell] = gap;
        Add(cell + 1, size + (double)gap - old);
    }

    /// <summary>
    /// Position where the item starts, measured from the start of the run. While looping the position
    /// includes the start padding and the cycles before the item, so index −1 ends where index 0 starts.
    /// </summary>
    public double GetStart(int index)
    {
        if (_loopCount == 0) return Prefix(index);
        int cell = CellOf(index);
        return CyclesBefore(index) * CycleSize + _loopPaddingStart + Prefix(cell);
    }

    /// <summary>Position where the item (gap excluded) ends.</summary>
    public double GetEnd(int index) => GetStart(index) + GetSize(index);

    /// <summary>
    /// Index of the item covering <paramref name="position"/> (a gap counts as part of the item before
    /// it); <see cref="Count"/> when the position lies beyond a finite run. While looping any integer
    /// index may come back: a position in the start padding of a cycle belongs to the previous cycle's
    /// last item, and one in the end padding to the next cycle's first.
    /// </summary>
    public int GetIndexAt(double position)
    {
        if (_count == 0) return 0;
        if (_loopCount == 0) return FiniteIndexAt(position);

        double cycle = CycleSize;
        if (cycle <= 0d) return 0;
        long cycles = (long)Math.Floor(position / cycle);
        double within = position - cycles * cycle - _loopPaddingStart;
        if (within < 0d) return SaturateInt((cycles - 1) * _loopCount + _count - 1);
        return SaturateInt(cycles * _loopCount + FiniteIndexAt(within));
    }

    /// <summary>The cell an index refers to: the index itself for a finite run, its residue while looping.</summary>
    private int CellOf(int index)
    {
        if (_loopCount == 0) return index;
        int cell = index % _loopCount;
        return cell < 0 ? cell + _loopCount : cell;
    }

    private long CyclesBefore(int index) => ((long)index - CellOf(index)) / _loopCount;

    private static int SaturateInt(long value) => value >= int.MaxValue ? int.MaxValue : value <= int.MinValue ? int.MinValue : (int)value;

    private int FiniteIndexAt(double position)
    {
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
