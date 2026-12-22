using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace XEngine.Runtime.Benchmarks;

/// <summary>Compares the original sorted-insert scan to the ordered-append fast path.
/// Input key objects are shared so this isolates collection construction, not sampling.</summary>
internal static class CurveLoadProbe
{
    public static void Run(string output)
    {
        var rows = new List<object>();
        foreach (int count in new[] { 0, 1, 16, 242, 1000, 10000 })
        {
            var keys = new KeyFrame[count];
            for (int i = 0; i < count; i++) keys[i] = new KeyFrame(i, i);
            int iterations = Math.Clamp(1_000_000 / Math.Max(1, count), 10, 2000);
            for (int i = 0; i < 20; i++) { Baseline(keys); Candidate(keys); }
            foreach (bool baseline in new[] { true, false })
            {
                for (int round = 0; round < 5; round++)
                {
                    long allocated = GC.GetAllocatedBytesForCurrentThread();
                    int gen0 = GC.CollectionCount(0), gen1 = GC.CollectionCount(1);
                    long start = Stopwatch.GetTimestamp();
                    int checksum = 0;
                    for (int i = 0; i < iterations; i++)
                        checksum += baseline ? Baseline(keys) : Candidate(keys);
                    double ns = Stopwatch.GetElapsedTime(start).TotalNanoseconds / iterations;
                    rows.Add(new { count, baseline, round, iterations, nsPerOp = ns,
                        bytesPerOp = (GC.GetAllocatedBytesForCurrentThread() - allocated) / iterations,
                        gen0 = GC.CollectionCount(0) - gen0, gen1 = GC.CollectionCount(1) - gen1, checksum });
                }
            }
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        File.WriteAllText(output, JsonSerializer.Serialize(new
        {
            runtime = RuntimeInformation.FrameworkDescription, os = RuntimeInformation.OSDescription,
            cpuCount = Environment.ProcessorCount, serverGc = GCSettings.IsServerGC, rows,
        }, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static int Candidate(KeyFrame[] keys)
    {
        var collection = new CurveKeyCollection();
        for (int i = 0; i < keys.Length; i++) collection.Add(keys[i]);
        return collection.Count;
    }

    private static int Baseline(KeyFrame[] keys)
    {
        var collection = new List<KeyFrame>();
        for (int i = 0; i < keys.Length; i++)
        {
            KeyFrame key = keys[i];
            int at = 0;
            while (at < collection.Count && !(key.Position < collection[at].Position)) at++;
            collection.Insert(at, key);
        }
        return collection.Count;
    }
}
