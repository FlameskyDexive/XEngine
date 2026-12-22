using System.Numerics;

using BenchmarkDotNet.Attributes;

using XEngine.Vector;

namespace XEngine.Runtime.Benchmarks;

public enum BatchBufferAlignment
{
    Natural,
    PlusOneFloat,
}

[MemoryDiagnoser]
public class BatchMathBenchmarks
{
    [Params(1, 8, 256, 4096)]
    public int Count { get; set; }

    [Params(false, true)]
    public bool InPlace { get; set; }

    [Params(BatchBufferAlignment.Natural)]
    public BatchBufferAlignment Alignment { get; set; }

    private float[] _left = null!;
    private float[] _right = null!;
    private float[] _destination = null!;
    private int _offset;

    [GlobalSetup]
    public void Setup()
    {
        _offset = Alignment == BatchBufferAlignment.PlusOneFloat ? 1 : 0;
        _left = new float[Count + _offset];
        _right = new float[Count + _offset];
        _destination = new float[Count + _offset];
        for (int i = 0; i < Count; i++)
        {
            _left[i + _offset] = i * 0.25f + 1f;
            _right[i + _offset] = i * 0.5f + 2f;
        }
    }

    [Benchmark(Baseline = true)]
    public float ScalarAdd()
    {
        float[] destination = InPlace ? _left : _destination;
        int end = _offset + Count;
        for (int i = _offset; i < end; i++)
            destination[i] = _left[i] + _right[i];
        return destination[end - 1];
    }

    [Benchmark]
    public float IntrinsicAdd()
    {
        Span<float> destination = InPlace
            ? _left.AsSpan(_offset, Count)
            : _destination.AsSpan(_offset, Count);
        BatchMath.Add(
            _left.AsSpan(_offset, Count),
            _right.AsSpan(_offset, Count),
            destination);
        return destination[Count - 1];
    }

    [Benchmark]
    public float SystemNumericsAdd()
    {
        float[] destination = InPlace ? _left : _destination;
        int vectorWidth = Vector<float>.Count;
        int i = 0;
        for (; i <= Count - vectorWidth; i += vectorWidth)
        {
            var left = new Vector<float>(_left, _offset + i);
            var right = new Vector<float>(_right, _offset + i);
            (left + right).CopyTo(destination, _offset + i);
        }

        for (; i < Count; i++)
            destination[_offset + i] = _left[_offset + i] + _right[_offset + i];
        return destination[_offset + Count - 1];
    }
}
