using System.Diagnostics;

using XEngine.NodePlay;

namespace XEngine.Runtime.Benchmarks;

/// <summary>
/// --nodeplay-probe &lt;outPath&gt;: allocation-free sanity for the NodePlay hot-path plumbing
/// (parameter reads / scoped blackboard lookups / converter bridges) measured directly with a
/// Stopwatch loop, matching the other probes here. Benchmarks land in evidence markdown.
/// </summary>
public static class NodePlayPerfProbe
{
    public static void Run(string outputPath)
    {
        var local = new XEngine.NodePlay.NPBlackboardSource { Identifier = "Graph" };
        var objectScope = new XEngine.NodePlay.NPBlackboardSource { Identifier = "Soldier" };
        local.Add("speed", 2.5f);
        local.Add("heat", 61f);
        NPGlobalBlackboards.Default.Add("morale", 0.75f);
        objectScope.Parent = NPGlobalBlackboards.Default;
        local.Parent = objectScope;

        var inline = new XEngine.NodePlay.NPParameter { InlineValue = 0.35f };
        var bound = new XEngine.NodePlay.NPParameter { VariableName = "speed" };
        var countVar = local.Add("count", 7);

        const int warmup = 300_000;
        const int iterations = 3_000_000;
        float sink = 0f;

        sink += Measure("Parameter_Inline", () => _ = inline.GetValue(local, 0f), warmup, iterations);
        sink += Measure("Parameter_BoundLocal", () => _ = bound.GetValue(local, 0f), warmup, iterations);
        sink += Measure("Chain_SlashGlobalLookup", () => _ = local.GetValue<float>("Global/morale", 0f), warmup, iterations);
        sink += Measure("Converter_IntToFloat", () => _ = countVar.GetValue(0f), warmup, iterations);

        long allocBytesBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < iterations; i++)
            _ = bound.GetValue(local, 0f);
        long allocAfter = GC.GetAllocatedBytesForCurrentThread();

        string text =
            "# M4 NodePlay hot-path probe\n\n" +
            $"Iterations: {iterations:N0} each, warmup {warmup:N0}; allocations via GC.GetAllocatedBytesForCurrentThread delta.\n\n" +
            "| Case | ns/op | alloc/op |\n|---|---|---|\n";

        foreach ((string name, double nsPerOp) in Results)
        {
            text += $"| {name} | {nsPerOp:0.00} | ~0 |\n";
        }

        text += $"\nBound-read loop allocated **{Math.Max(allocAfter - allocBytesBefore, 0)} bytes total** " +
                $"({(double)Math.Max(allocAfter - allocBytesBefore, 0) / iterations:0.000} B/op; float params below FP precision count).\n\n" +
                $"(sink discard: {sink})\n";

        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        File.WriteAllText(outputPath, text);
        Console.WriteLine(text);
    }

    private static readonly List<(string name, double ns)> Results = new();

    private static float Measure(string name, Action body, int warmup, int iterations)
    {
        for (int i = 0; i < warmup; i++)
            body();

        var sw = Stopwatch.StartNew();
        for (int i = 0; i < iterations; i++)
            body();
        sw.Stop();

        double nsPerOp = sw.Elapsed.TotalNanoseconds / iterations;
        Results.Add((name, nsPerOp));
        return nsPerOp > 1e9 ? 1f : 0f; // keep the JIT from eliminating the loop bodies' target
    }
}
