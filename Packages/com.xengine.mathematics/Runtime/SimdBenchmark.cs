using System;
using System.Diagnostics;
using XEngine.Vector;

namespace XEngine.Mathematics;

/// <summary>Measured result for a repeatable SIMD-versus-scalar add run.</summary>
public readonly record struct SimdBenchmarkReport(
    BatchMathBackend Backend,
    int Length,
    int Iterations,
    long SimdElapsedTicks,
    long ScalarElapsedTicks,
    long SimdAllocatedBytes,
    long ScalarAllocatedBytes,
    float SimdChecksum,
    float ScalarChecksum)
{
    public double SimdMilliseconds => SimdElapsedTicks * 1000d / Stopwatch.Frequency;
    public double ScalarMilliseconds => ScalarElapsedTicks * 1000d / Stopwatch.Frequency;
    public double Speedup => SimdElapsedTicks == 0 ? double.PositiveInfinity : (double)ScalarElapsedTicks / SimdElapsedTicks;
    public bool ResultsMatch => SimdChecksum == ScalarChecksum;
}

/// <summary>
/// Small benchmark harness used by CI and platform bring-up. Inputs are allocated once outside
/// the measured region. The report deliberately exposes both allocation counters and checksums so
/// a platform run can be archived without relying on intuition or a particular CPU model.
/// </summary>
public static class SimdBenchmark
{
    public static SimdBenchmarkReport RunAdd(int length, int iterations = 8)
    {
        if (length <= 0) throw new ArgumentOutOfRangeException(nameof(length));
        if (iterations <= 0) throw new ArgumentOutOfRangeException(nameof(iterations));

        var left = new Float3[length];
        var right = new Float3[length];
        var destination = new Float3[length];
        for (int i = 0; i < length; i++)
        {
            left[i] = new Float3(i * 0.25f, i * 0.5f, i * 0.75f);
            right[i] = new Float3(1f, 2f, 3f);
        }

        SimdMath.Add(left, right, destination);
        ScalarAdd(left, right, destination);

        long simdAllocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        long simdStart = Stopwatch.GetTimestamp();
        float simdChecksum = 0f;
        for (int iteration = 0; iteration < iterations; iteration++)
        {
            SimdMath.Add(left, right, destination);
            simdChecksum += destination[iteration % length].X;
        }
        long simdElapsed = Stopwatch.GetTimestamp() - simdStart;
        long simdAllocated = GC.GetAllocatedBytesForCurrentThread() - simdAllocatedBefore;

        long scalarAllocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        long scalarStart = Stopwatch.GetTimestamp();
        float scalarChecksum = 0f;
        for (int iteration = 0; iteration < iterations; iteration++)
        {
            ScalarAdd(left, right, destination);
            scalarChecksum += destination[iteration % length].X;
        }
        long scalarElapsed = Stopwatch.GetTimestamp() - scalarStart;
        long scalarAllocated = GC.GetAllocatedBytesForCurrentThread() - scalarAllocatedBefore;

        return new SimdBenchmarkReport(BatchMath.ActiveBackend, length, iterations, simdElapsed,
            scalarElapsed, simdAllocated, scalarAllocated, simdChecksum, scalarChecksum);
    }

    private static void ScalarAdd(ReadOnlySpan<Float3> left, ReadOnlySpan<Float3> right, Span<Float3> destination)
    {
        for (int i = 0; i < left.Length; i++) destination[i] = left[i] + right[i];
    }
}
