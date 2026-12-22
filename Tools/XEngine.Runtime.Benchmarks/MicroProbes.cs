using System.Diagnostics;
using System.Globalization;
using System.Text;

using XEngine.Echo;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime.Benchmarks;

/// <summary>
/// Shared measurement core for the small deterministic probes (same method as FrameLoopProbe:
/// warmed iterations measured with GC.GetAllocatedBytesForCurrentThread + Stopwatch).
/// </summary>
internal static class ProbeMeasure
{
    public readonly record struct Row(
        string Scenario, int OpsPerIteration,
        double BytesMean, long BytesP95,
        double MsMean, double MsP50, double MsP95);

    public static Row Measure(string scenario, int opsPerIteration, Action iteration, int warmup, int measured)
    {
        for (int i = 0; i < warmup; i++)
            iteration();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        var bytes = new long[measured];
        var ticks = new long[measured];
        for (int i = 0; i < measured; i++)
        {
            long b0 = GC.GetAllocatedBytesForCurrentThread();
            long t0 = Stopwatch.GetTimestamp();
            iteration();
            ticks[i] = Stopwatch.GetTimestamp() - t0;
            bytes[i] = GC.GetAllocatedBytesForCurrentThread() - b0;
        }

        Array.Sort(bytes);
        Array.Sort(ticks);
        return new Row(scenario, opsPerIteration,
            Mean(bytes), Percentile(bytes, 0.95),
            ToMs(Mean(ticks)), ToMs(Percentile(ticks, 0.50)), ToMs(Percentile(ticks, 0.95)));
    }

    public static void Write(string outputDirectory, string fileName, List<Row> rows, int warmup, int measured)
    {
        Directory.CreateDirectory(outputDirectory);
        var csv = new StringBuilder();
        csv.AppendLine("Scenario,OpsPerIteration,WarmupIterations,MeasuredIterations,BytesMean,BytesP95,MsMean,MsP50,MsP95");
        foreach (Row r in rows)
        {
            csv.Append(r.Scenario).Append(',')
                .Append(r.OpsPerIteration.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(warmup.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(measured.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(r.BytesMean.ToString("F2", CultureInfo.InvariantCulture)).Append(',')
                .Append(r.BytesP95.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(r.MsMean.ToString("F6", CultureInfo.InvariantCulture)).Append(',')
                .Append(r.MsP50.ToString("F6", CultureInfo.InvariantCulture)).Append(',')
                .AppendLine(r.MsP95.ToString("F6", CultureInfo.InvariantCulture));
        }
        File.WriteAllText(Path.Combine(outputDirectory, fileName), csv.ToString());

        Console.WriteLine($"{fileName}: {warmup} warmup, {measured} measured iterations");
        Console.WriteLine("Scenario                              Ops     B/iter mean      B/iter p95    ms/iter mean     ms/iter p95");
        foreach (Row r in rows)
            Console.WriteLine($"{r.Scenario,-36} {r.OpsPerIteration,5} {r.BytesMean,15:F2} {r.BytesP95,15} {r.MsMean,15:F6} {r.MsP95,15:F6}");
    }

    private static double Mean(long[] v)
    {
        long sum = 0;
        foreach (long x in v) sum += x;
        return sum / (double)v.Length;
    }

    private static long Percentile(long[] sorted, double p)
    {
        int i = (int)Math.Ceiling(p * sorted.Length) - 1;
        return sorted[Math.Clamp(i, 0, sorted.Length - 1)];
    }

    private static double ToMs(double ticks) => ticks * 1_000.0 / Stopwatch.Frequency;
}

/// <summary>
/// Transform hierarchy micro-probe: cached vs uncached matrix paths at several depths.
/// Each iteration performs 1,000 operations so per-op cost is Ms/1000.
/// </summary>
internal static class TransformProbe
{
    private const int OpsPerIteration = 1_000;
    private static float s_sink;

    public static void Run(string outputDirectory, int warmup, int measured)
    {
        var rows = new List<ProbeMeasure.Row>();
        foreach (int depth in (int[])[4, 32])
        {
            (GameObject root, Transform leaf) = BuildChain(depth);
            try
            {
                rows.Add(ProbeMeasure.Measure($"LocalToWorldMatrix.CacheHit.D{depth}", OpsPerIteration, () =>
                {
                    for (int i = 0; i < OpsPerIteration; i++)
                        s_sink += leaf.LocalToWorldMatrix.c0.X;
                }, warmup, measured));

                rows.Add(ProbeMeasure.Measure($"WorldToLocalMatrix.D{depth}", OpsPerIteration, () =>
                {
                    for (int i = 0; i < OpsPerIteration; i++)
                        s_sink += leaf.WorldToLocalMatrix.c0.X;
                }, warmup, measured));

                rows.Add(ProbeMeasure.Measure($"Rotation.D{depth}", OpsPerIteration, () =>
                {
                    for (int i = 0; i < OpsPerIteration; i++)
                        s_sink += leaf.Rotation.W;
                }, warmup, measured));

                rows.Add(ProbeMeasure.Measure($"LossyScale.D{depth}", OpsPerIteration, () =>
                {
                    for (int i = 0; i < OpsPerIteration; i++)
                        s_sink += leaf.LossyScale.X;
                }, warmup, measured));

                rows.Add(ProbeMeasure.Measure($"InverseTransformPoint.D{depth}", OpsPerIteration, () =>
                {
                    for (int i = 0; i < OpsPerIteration; i++)
                        s_sink += leaf.InverseTransformPoint(Float3.One).X;
                }, warmup, measured));

                Transform rootTransform = root.Transform;
                float wobble = 0f;
                rows.Add(ProbeMeasure.Measure($"LocalToWorldMatrix.Dirty.D{depth}", OpsPerIteration, () =>
                {
                    for (int i = 0; i < OpsPerIteration; i++)
                    {
                        wobble += 0.001f;
                        rootTransform.LocalPosition = new Float3(wobble, 0f, 0f);
                        s_sink += leaf.LocalToWorldMatrix.c3.X;
                    }
                }, warmup, measured));
            }
            finally
            {
                root.Dispose();
            }
        }

        ProbeMeasure.Write(outputDirectory, "transform-probe.csv", rows, warmup, measured);
    }

    private static (GameObject root, Transform leaf) BuildChain(int depth)
    {
        var root = new GameObject("Chain root");
        GameObject current = root;
        for (int i = 1; i < depth; i++)
        {
            var child = new GameObject($"Chain {i}");
            child.SetParent(current, worldPositionStays: false);
            child.Transform.LocalPosition = new Float3(0.1f, 0.2f, 0.3f);
            child.Transform.LocalEulerAngles = new Float3(0f, 10f, 0f);
            current = child;
        }
        return (root, current.Transform);
    }
}

/// <summary>
/// Scene serialization probe: Echo round-trip cost for a hierarchy of plain GameObjects.
/// Measures the reflection serializer that scene load / play-mode enter / undo snapshots use.
/// </summary>
internal static class SceneLoadProbe
{
    private const int ObjectCount = 512;

    public static void Run(string outputDirectory, int warmup, int measured)
    {
        Scene scene = BuildScene(ObjectCount);
        EchoObject serialized = Serializer.Serialize(scene);
        string text = serialized.WriteToString();
        Console.WriteLine($"Scene text size: {text.Length:N0} chars for {ObjectCount} objects");

        // Component-rich variant: every object also carries a high-frequency built-in component,
        // matching what real scenes serialize (MeshRenderer/Camera/lights/SpriteRenderer).
        Scene compScene = BuildComponentScene(ObjectCount);
        EchoObject compSerialized = Serializer.Serialize(compScene);
        string compText = compSerialized.WriteToString();
        Console.WriteLine($"Component scene text size: {compText.Length:N0} chars for {ObjectCount} objects");

        var rows = new List<ProbeMeasure.Row>();
        object? sink = null;

        rows.Add(ProbeMeasure.Measure("Serialize.512", ObjectCount, () =>
        {
            sink = Serializer.Serialize(scene);
        }, warmup, measured));

        rows.Add(ProbeMeasure.Measure("WriteToString.512", ObjectCount, () =>
        {
            sink = serialized.WriteToString();
        }, warmup, measured));

        rows.Add(ProbeMeasure.Measure("ReadFromString.512", ObjectCount, () =>
        {
            sink = EchoObject.ReadFromString(text);
        }, warmup, measured));

        rows.Add(ProbeMeasure.Measure("Deserialize.512", ObjectCount, () =>
        {
            Scene? loaded = Serializer.Deserialize<Scene>(serialized);
            loaded?.Dispose();
            sink = loaded;
        }, warmup, measured));

        rows.Add(ProbeMeasure.Measure("SerializeComp.512", ObjectCount, () =>
        {
            sink = Serializer.Serialize(compScene);
        }, warmup, measured));

        rows.Add(ProbeMeasure.Measure("WriteToStringComp.512", ObjectCount, () =>
        {
            sink = compSerialized.WriteToString();
        }, warmup, measured));

        rows.Add(ProbeMeasure.Measure("ReadFromStringComp.512", ObjectCount, () =>
        {
            sink = EchoObject.ReadFromString(compText);
        }, warmup, measured));

        rows.Add(ProbeMeasure.Measure("DeserializeComp.512", ObjectCount, () =>
        {
            Scene? loaded = Serializer.Deserialize<Scene>(compSerialized);
            loaded?.Dispose();
            sink = loaded;
        }, warmup, measured));

        GC.KeepAlive(sink);
        scene.Dispose();
        compScene.Dispose();

        var meta = new StringBuilder();
        meta.AppendLine($"ObjectCount,{ObjectCount}");
        meta.AppendLine($"SceneTextChars,{text.Length}");
        meta.AppendLine($"CompSceneTextChars,{compText.Length}");
        Directory.CreateDirectory(outputDirectory);
        File.WriteAllText(Path.Combine(outputDirectory, "scene-load-meta.csv"), meta.ToString());

        ProbeMeasure.Write(outputDirectory, "scene-load-probe.csv", rows, warmup, measured);
    }

    private static Scene BuildComponentScene(int count)
    {
        var scene = new Scene();
        GameObject? currentParent = null;
        for (int i = 0; i < count; i++)
        {
            var go = new GameObject($"Comp probe {i}");
            go.Transform.LocalPosition = new Float3(i * 0.5f, 1f, -2f);
            go.Transform.LocalEulerAngles = new Float3(0f, i % 360, 0f);
            switch (i % 5)
            {
                case 0:
                    var mr = go.AddComponent<MeshRenderer>();
                    mr.LightmapIndex = i;
                    break;
                case 1:
                    var cam = go.AddComponent<Camera>();
                    cam.FieldOfView = 50f + (i % 40);
                    break;
                case 2:
                    var pl = go.AddComponent<PointLight>();
                    pl.Range = 5f + (i % 10);
                    break;
                case 3:
                    var sl = go.AddComponent<SpotLight>();
                    sl.SpotAngle = 20f + (i % 40);
                    break;
                case 4:
                    var sr = go.AddComponent<SpriteRenderer>();
                    sr.SortingOrder = i;
                    break;
            }
            if (currentParent != null && i % 4 != 0)
                go.SetParent(currentParent, worldPositionStays: false);
            else
                scene.Add(go);
            if (i % 4 == 0)
                currentParent = go;
        }
        return scene;
    }

    private static Scene BuildScene(int count)
    {
        var scene = new Scene();
        GameObject? currentParent = null;
        for (int i = 0; i < count; i++)
        {
            var go = new GameObject($"Load probe {i}");
            go.Transform.LocalPosition = new Float3(i * 0.5f, 1f, -2f);
            go.Transform.LocalEulerAngles = new Float3(0f, i % 360, 0f);
            if (currentParent != null && i % 4 != 0)
                go.SetParent(currentParent, worldPositionStays: false);
            else
                scene.Add(go);
            if (i % 4 == 0)
                currentParent = go;
        }
        return scene;
    }
}
