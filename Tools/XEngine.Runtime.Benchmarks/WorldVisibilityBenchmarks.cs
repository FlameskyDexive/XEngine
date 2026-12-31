// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using BenchmarkDotNet.Attributes;

using XEngine.Runtime.Rendering.VirtualGeometry;
using XEngine.Vector;

namespace XEngine.Runtime.Benchmarks;

// Frame-sized batches. Return aggregate visibility and verify each decision
// against the unsquared perspective bound before collecting timings.
public class WorldVisibilityBenchmarks
{
    private const int Count = 65536;
    private const float Near = .1f;
    private const float Tolerance = .36f * 2 * .6f / 2160;
    private readonly (float Radius, float Depth, float DistanceSq)[] _spheres = new (float, float, float)[Count];

    [GlobalSetup]
    public void Setup()
    {
        var rng = new Random(63218);
        int visible = 0;
        for (int i = 0; i < Count; ++i)
        {
            float z = Near + 1200 * rng.NextSingle();
            float x = z * (rng.NextSingle() * 2 - 1);
            float y = z * (rng.NextSingle() * 1.2f - .6f);
            var position = new Float3(x, y, z);
            float d2 = Float3.Dot(position, position);
            float radius = .001f + rng.NextSingle() * .12f;
            _spheres[i] = (radius, z, d2);
            bool test = VirtualGeometryProjection.MayCoverPixels(radius, z, d2, Near, Tolerance);
            if (test != Reference(radius, z, d2))
                throw new InvalidOperationException($"Inconsistent projection at {i}.");
            if (test) ++visible;
        }
        if (visible == 0 || visible == Count) throw new InvalidOperationException("Missing mixed coverage.");
    }

    private static bool Reference(float radius, float depth, float distanceSq)
    {
        float z = MathF.Max(Near, depth - radius);
        return 2 * radius * (MathF.Sqrt(distanceSq) + radius) >= z * (z * Tolerance);
    }

    [Benchmark(Baseline = true)]
    public int PerspectiveWithDistance()
    {
        int visible = 0;
        foreach (var sphere in _spheres)
            if (Reference(sphere.Radius, sphere.Depth, sphere.DistanceSq)) ++visible;
        return visible;
    }

    [Benchmark]
    public int PerspectiveWithSquaredDistance()
    {
        int visible = 0;
        foreach (var sphere in _spheres)
            if (VirtualGeometryProjection.MayCoverPixels(sphere.Radius, sphere.Depth, sphere.DistanceSq, Near, Tolerance)) ++visible;
        return visible;
    }
}
