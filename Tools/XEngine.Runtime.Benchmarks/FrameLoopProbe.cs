using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Vector;

namespace XEngine.Runtime.Benchmarks;

internal static class FrameLoopProbe
{
    private const int UpdateComponentCount = 128;
    private const int LitRendererCount = 100;
    private const int SkinnedRendererCount = 32;
    private const int MorphRendererCount = 256;
    private static long s_sink;
    private static readonly AllocTraceListener? s_allocTrace = AllocTraceListener.TryCreate();

    public static void Run(string outputDirectory, int warmupFrames, int measuredFrames)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        Directory.CreateDirectory(outputDirectory);

        bool previousPlaying = Application.IsPlaying;
        GraphicsBackend? previousBackend = GraphicsBackendSelection.Preferred;
        var runs = new List<ProbeRun>(3);

        try
        {
            Application.IsPlaying = true;

            runs.Add(Measure(
                "Harness.NoOp",
                0,
                static () => s_sink++,
                warmupFrames,
                measuredFrames));

            using (var update = new UpdateScenario(UpdateComponentCount))
            {
                runs.Add(Measure(
                    "Scene.Update",
                    UpdateComponentCount,
                    update.RunFrame,
                    warmupFrames,
                    measuredFrames));
            }

            GraphicsBackendSelection.Preferred = GraphicsBackend.Null;
            Graphics.Initialize(debug: false);
            using (var render = new EmptyRenderScenario())
            {
                runs.Add(Measure(
                    "StandardRenderPipeline.Empty",
                    0,
                    render.RunFrame,
                    warmupFrames,
                    measuredFrames));
            }

            using (var lit = new LitRenderersScenario(LitRendererCount))
            {
                runs.Add(Measure(
                    "StandardRenderPipeline.Lit",
                    LitRendererCount,
                    lit.RunFrame,
                    warmupFrames,
                    measuredFrames));
            }

            using (var skinned = new SkinnedRenderersScenario(SkinnedRendererCount))
            {
                runs.Add(Measure(
                    "StandardRenderPipeline.Skinned",
                    SkinnedRendererCount,
                    skinned.RunFrame,
                    warmupFrames,
                    measuredFrames));
            }

            // 2605 N7 - 256 skinned instances with an animated morph weight each (palette upload
            // + per-instance morph fetch) versus the same crowd without blend shapes.
            using (var skinnedMorph = new SkinnedRenderersScenario(MorphRendererCount, morphEnabled: true, morphActiveFrom: 0))
            {
                runs.Add(Measure(
                    "StandardRenderPipeline.SkinnedMorph",
                    MorphRendererCount,
                    skinnedMorph.RunFrame,
                    warmupFrames,
                    measuredFrames));
            }

            using (var skinnedNoMorph = new SkinnedRenderersScenario(MorphRendererCount))
            {
                runs.Add(Measure(
                    "StandardRenderPipeline.SkinnedNoMorph",
                    MorphRendererCount,
                    skinnedNoMorph.RunFrame,
                    warmupFrames,
                    measuredFrames));
            }

            // 2605 N8 - static weights: the dirty check must skip every palette upload, landing
            // close to the no-morph baseline instead of the animated cost.
            using (var skinnedMorphStatic = new SkinnedRenderersScenario(MorphRendererCount, morphEnabled: true, morphActiveFrom: 0, animateMorph: false))
            {
                runs.Add(Measure(
                    "StandardRenderPipeline.SkinnedMorphStatic",
                    MorphRendererCount,
                    skinnedMorphStatic.RunFrame,
                    warmupFrames,
                    measuredFrames));
            }
        }
        finally
        {
            Graphics.Dispose();
            GraphicsBackendSelection.Preferred = previousBackend;
            Application.IsPlaying = previousPlaying;
        }

        WriteSummaryCsv(Path.Combine(outputDirectory, "frame-loop-probe.csv"), runs, warmupFrames, measuredFrames);
        WriteSamplesCsv(Path.Combine(outputDirectory, "frame-loop-samples.csv"), runs);
        WriteEnvironment(Path.Combine(outputDirectory, "environment.json"), warmupFrames, measuredFrames);
        PrintResults(runs, warmupFrames, measuredFrames);
    }

    private static ProbeRun Measure(
        string scenario,
        int itemCount,
        Action runFrame,
        int warmupFrames,
        int measuredFrames)
    {
        for (int i = 0; i < warmupFrames; i++)
            runFrame();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        var allocatedBytes = new long[measuredFrames];
        var elapsedTicks = new long[measuredFrames];
        int gen0Before = GC.CollectionCount(0);
        int gen1Before = GC.CollectionCount(1);
        int gen2Before = GC.CollectionCount(2);

        s_allocTrace?.BeginScenario();
        for (int i = 0; i < measuredFrames; i++)
        {
            long allocationBefore = GC.GetAllocatedBytesForCurrentThread();
            long started = Stopwatch.GetTimestamp();
            runFrame();
            elapsedTicks[i] = Stopwatch.GetTimestamp() - started;
            allocatedBytes[i] = GC.GetAllocatedBytesForCurrentThread() - allocationBefore;
        }
        if (s_allocTrace != null)
        {
            Console.WriteLine($"  [alloc-trace] {scenario} sampled types (top 15):");
            List<KeyValuePair<string, long>> rows = s_allocTrace.EndScenario();
            for (int i = 0; i < rows.Count && i < 15; i++)
                Console.WriteLine($"    {rows[i].Value,14:N0} B  {rows[i].Key}");
        }

        long[] sortedAllocatedBytes = (long[])allocatedBytes.Clone();
        long[] sortedElapsedTicks = (long[])elapsedTicks.Clone();
        Array.Sort(sortedAllocatedBytes);
        Array.Sort(sortedElapsedTicks);

        var result = new ProbeResult(
            scenario,
            itemCount,
            Mean(sortedAllocatedBytes),
            Percentile(sortedAllocatedBytes, 0.50),
            Percentile(sortedAllocatedBytes, 0.95),
            TicksToMilliseconds(Mean(sortedElapsedTicks)),
            TicksToMilliseconds(Percentile(sortedElapsedTicks, 0.50)),
            TicksToMilliseconds(Percentile(sortedElapsedTicks, 0.95)),
            GC.CollectionCount(0) - gen0Before,
            GC.CollectionCount(1) - gen1Before,
            GC.CollectionCount(2) - gen2Before);
        return new ProbeRun(result, allocatedBytes, elapsedTicks);
    }

    private static double Mean(long[] values)
    {
        long sum = 0;
        for (int i = 0; i < values.Length; i++)
            sum += values[i];
        return sum / (double)values.Length;
    }

    private static long Percentile(long[] sortedValues, double percentile)
    {
        int index = (int)Math.Ceiling(percentile * sortedValues.Length) - 1;
        return sortedValues[Math.Clamp(index, 0, sortedValues.Length - 1)];
    }

    private static double TicksToMilliseconds(double ticks) => ticks * 1_000.0 / Stopwatch.Frequency;

    private static void WriteSummaryCsv(
        string path,
        List<ProbeRun> runs,
        int warmupFrames,
        int measuredFrames)
    {
        var csv = new StringBuilder();
        csv.AppendLine("Scenario,ItemCount,WarmupFrames,MeasuredFrames,AllocatedBytesMean,AllocatedBytesP50,AllocatedBytesP95,FrameTimeMsMean,FrameTimeMsP50,FrameTimeMsP95,Gen0,Gen1,Gen2");
        for (int i = 0; i < runs.Count; i++)
        {
            ProbeResult result = runs[i].Result;
            csv.Append(result.Scenario).Append(',')
                .Append(result.ItemCount.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(warmupFrames.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(measuredFrames.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(result.AllocatedBytesMean.ToString("F2", CultureInfo.InvariantCulture)).Append(',')
                .Append(result.AllocatedBytesP50.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(result.AllocatedBytesP95.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(result.FrameTimeMsMean.ToString("F6", CultureInfo.InvariantCulture)).Append(',')
                .Append(result.FrameTimeMsP50.ToString("F6", CultureInfo.InvariantCulture)).Append(',')
                .Append(result.FrameTimeMsP95.ToString("F6", CultureInfo.InvariantCulture)).Append(',')
                .Append(result.Gen0.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(result.Gen1.ToString(CultureInfo.InvariantCulture)).Append(',')
                .AppendLine(result.Gen2.ToString(CultureInfo.InvariantCulture));
        }
        File.WriteAllText(path, csv.ToString());
    }

    private static void WriteSamplesCsv(string path, List<ProbeRun> runs)
    {
        var csv = new StringBuilder();
        csv.AppendLine("Scenario,Frame,AllocatedBytes,ElapsedTicks");
        for (int runIndex = 0; runIndex < runs.Count; runIndex++)
        {
            ProbeRun run = runs[runIndex];
            for (int frame = 0; frame < run.AllocatedBytes.Length; frame++)
            {
                csv.Append(run.Result.Scenario).Append(',')
                    .Append(frame.ToString(CultureInfo.InvariantCulture)).Append(',')
                    .Append(run.AllocatedBytes[frame].ToString(CultureInfo.InvariantCulture)).Append(',')
                    .AppendLine(run.ElapsedTicks[frame].ToString(CultureInfo.InvariantCulture));
            }
        }
        File.WriteAllText(path, csv.ToString());
    }

    private static void WriteEnvironment(string path, int warmupFrames, int measuredFrames)
    {
        var environment = new
        {
            CapturedUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            Runtime = RuntimeInformation.FrameworkDescription,
            RuntimeVersion = Environment.Version.ToString(),
            OS = RuntimeInformation.OSDescription,
            ProcessArchitecture = RuntimeInformation.ProcessArchitecture.ToString(),
            Processor = Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? "unknown",
            ProcessorCount = Environment.ProcessorCount,
            ServerGC = GCSettings.IsServerGC,
            LatencyMode = GCSettings.LatencyMode.ToString(),
            StopwatchFrequency = Stopwatch.Frequency,
            RuntimeAssembly = typeof(Scene).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
            ProbeAssembly = typeof(FrameLoopProbe).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
#if DEBUG
            BuildConfiguration = "Debug",
#else
            BuildConfiguration = "Release",
#endif
            TieredCompilation = Environment.GetEnvironmentVariable("DOTNET_TieredCompilation") ?? "runtimeconfig",
            TieredPGO = Environment.GetEnvironmentVariable("DOTNET_TieredPGO") ?? "runtimeconfig",
            WarmupFrames = warmupFrames,
            MeasuredFrames = measuredFrames,
        };
        File.WriteAllText(path, JsonSerializer.Serialize(environment, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static void PrintResults(List<ProbeRun> runs, int warmupFrames, int measuredFrames)
    {
        Console.WriteLine($"Frame loop probe: {warmupFrames} warmup, {measuredFrames} measured frames");
        Console.WriteLine("Scenario                         Items    B/frame mean   B/frame p95   ms/frame mean   ms/frame p95");
        for (int i = 0; i < runs.Count; i++)
        {
            ProbeResult result = runs[i].Result;
            Console.WriteLine(
                $"{result.Scenario,-32} {result.ItemCount,5} {result.AllocatedBytesMean,15:F2} {result.AllocatedBytesP95,13} {result.FrameTimeMsMean,15:F6} {result.FrameTimeMsP95,14:F6}");
        }
    }

    private readonly record struct ProbeResult(
        string Scenario,
        int ItemCount,
        double AllocatedBytesMean,
        long AllocatedBytesP50,
        long AllocatedBytesP95,
        double FrameTimeMsMean,
        double FrameTimeMsP50,
        double FrameTimeMsP95,
        int Gen0,
        int Gen1,
        int Gen2);

    private sealed record ProbeRun(ProbeResult Result, long[] AllocatedBytes, long[] ElapsedTicks);

    private sealed class UpdateScenario : IDisposable
    {
        private readonly Scene _scene = new();

        public UpdateScenario(int componentCount)
        {
            for (int i = 0; i < componentCount; i++)
            {
                var gameObject = new GameObject($"Update probe {i}");
                gameObject.AddComponent<ProbeBehaviour>();
                _scene.Add(gameObject);
            }
            _scene.Enable();
        }

        public void RunFrame() => _scene.Update();

        public void Dispose()
        {
            if (_scene.IsActive)
                _scene.Disable();
            _scene.Dispose();
        }
    }

    private sealed class EmptyRenderScenario : IDisposable
    {
        private static readonly RenderingData s_renderingData = new() { SkipUI = true };
        private readonly Scene _scene = new();
        private readonly Camera _camera;
        private readonly RenderTexture _target;
        private readonly StandardRenderPipeline _pipeline = new();

        public EmptyRenderScenario()
        {
            var cameraObject = new GameObject("Render probe camera");
            _camera = cameraObject.AddComponent<Camera>();
            _target = new RenderTexture(64, 64, true, [TextureImageFormat.Color4b]);
            _camera.Target = _target;
            _camera.ClearFlags = CameraClearFlags.SolidColor;
            _camera.Pipeline = _pipeline;
            _scene.Add(cameraObject);
            _scene.Enable();
        }

        public void RunFrame()
        {
            RenderStats.BeginFrame();
            _pipeline.Render(_camera, in s_renderingData);
            RenderStats.EndFrame();
        }

        public void Dispose()
        {
            if (_scene.IsActive)
                _scene.Disable();
            _scene.Dispose();
            _target.Dispose();
            _pipeline.Dispose();
        }
    }

    private sealed class ProbeBehaviour : MonoBehaviour
    {
        private long _value;

        public override void Update()
        {
            _value = unchecked((_value * 31) + 17);
            s_sink ^= _value;
        }
    }

    /// <summary>
    /// N frustum-visible lit MeshRenderers sharing one Standard material plus one shadow-casting
    /// directional light. Exercises the per-object render-collect and per-draw instance-property
    /// path that the empty scenario cannot see (renderable/property snapshots, matrix opcodes).
    /// </summary>
    private sealed class LitRenderersScenario : IDisposable
    {
        private static readonly RenderingData s_renderingData = new() { SkipUI = true };
        private readonly Scene _scene = new();
        private readonly Camera _camera;
        private readonly RenderTexture _target;
        private readonly StandardRenderPipeline _pipeline = new();
        private readonly Mesh _mesh;
        private readonly Material _material;

        public LitRenderersScenario(int count)
        {
            var cameraObject = new GameObject("Lit probe camera");
            _camera = cameraObject.AddComponent<Camera>();
            _target = new RenderTexture(64, 64, true, [TextureImageFormat.Color4b]);
            _camera.Target = _target;
            _camera.ClearFlags = CameraClearFlags.SolidColor;
            _camera.Pipeline = _pipeline;
            cameraObject.Transform.Position = new Float3(0f, 0f, -16f);
            _scene.Add(cameraObject);

            var lightObject = new GameObject("Lit probe light");
            lightObject.Transform.LocalEulerAngles = new Float3(-45f, 45f, 0f);
            DirectionalLight light = lightObject.AddComponent<DirectionalLight>();
            light.CastShadows = true;
            _scene.Add(lightObject);

            _mesh = Mesh.CreateCube(Float3.One);
            _material = new Material(Shader.LoadDefault(DefaultShader.Standard));
            _material.SetColor("_MainColor", new Color(0.8f, 0.4f, 0.1f, 1f));

            int side = (int)Math.Ceiling(Math.Sqrt(count));
            for (int i = 0; i < count; i++)
            {
                var go = new GameObject($"Lit probe cube {i}");
                MeshRenderer renderer = go.AddComponent<MeshRenderer>();
                renderer.Mesh = _mesh;
                renderer.Material = _material;
                go.Transform.Position = new Float3(
                    (i % side - side * 0.5f) * 1.5f,
                    (i / side - side * 0.5f) * 1.5f,
                    0f);
                _scene.Add(go);
            }

            _scene.Enable();
        }

        public void RunFrame()
        {
            RenderStats.BeginFrame();
            _pipeline.Render(_camera, in s_renderingData);
            RenderStats.EndFrame();
        }

        public void Dispose()
        {
            if (_scene.IsActive)
                _scene.Disable();
            _scene.Dispose();
            _target.Dispose();
            _pipeline.Dispose();
            _mesh.Dispose();
        }
    }

    /// <summary>
    /// N skinned renderers over a shared two-bone mesh; one bone rotates every frame so the
    /// skeleton version changes and the full skin-matrix recompute plus bone-texture upload runs,
    /// on top of the per-camera render-collect path.
    /// </summary>
    private sealed class SkinnedRenderersScenario : IDisposable
    {
        private static readonly RenderingData s_renderingData = new() { SkipUI = true };
        private readonly Scene _scene = new();
        private readonly Camera _camera;
        private readonly RenderTexture _target;
        private readonly StandardRenderPipeline _pipeline = new();
        private readonly Mesh _mesh;
        private readonly Material _material;
        private readonly Transform[] _animatedBones;
        private float _angle;
        private readonly bool _morphEnabled;
        private readonly bool _animateMorph;
        private readonly int _morphActiveFrom;
        private readonly List<SkinnedMeshRenderer> _renderers = new();

        public SkinnedRenderersScenario(int count, bool morphEnabled = false, int morphActiveFrom = int.MaxValue, bool animateMorph = true)
        {
            _morphEnabled = morphEnabled;
            _morphActiveFrom = morphActiveFrom;
            _animateMorph = animateMorph;
            var cameraObject = new GameObject("Skinned probe camera");
            _camera = cameraObject.AddComponent<Camera>();
            _target = new RenderTexture(64, 64, true, [TextureImageFormat.Color4b]);
            _camera.Target = _target;
            _camera.ClearFlags = CameraClearFlags.SolidColor;
            _camera.Pipeline = _pipeline;
            cameraObject.Transform.Position = new Float3(0f, 0f, -16f);
            _scene.Add(cameraObject);

            _mesh = CreateTwoBoneMesh();
            _material = new Material(Shader.LoadDefault(DefaultShader.Standard));
            _animatedBones = new Transform[count];
            if (_morphEnabled)
            {
                // ★ N7 - one morph shape with a uniform +Y delta over all vertices.
                _mesh.BlendShapes =
                [
                    new BlendShape
                    {
                        Name = "Bench",
                        Frames =
                        [
                            new BlendShapeFrame
                            {
                                Weight = 100f,
                                DeltaVertices = new Float3[]
                                {
                                    new(0f, 0.25f, 0f), new(0f, 0.25f, 0f),
                                    new(0f, 0.25f, 0f), new(0f, 0.25f, 0f),
                                    new(0f, 0.25f, 0f), new(0f, 0.25f, 0f),
                                },
                            },
                        ],
                    },
                ];
            }

            int side = (int)Math.Ceiling(Math.Sqrt(count));
            for (int i = 0; i < count; i++)
            {
                var root = new GameObject($"Skinned probe root {i}");
                root.Transform.Position = new Float3(
                    (i % side - side * 0.5f) * 2f,
                    (i / side - side * 0.5f) * 2f,
                    0f);

                var boneA = new GameObject("Bone A");
                boneA.SetParent(root, worldPositionStays: false);
                var boneB = new GameObject("Bone B");
                boneB.SetParent(boneA, worldPositionStays: false);
                boneB.Transform.LocalPosition = new Float3(0f, 1f, 0f);

                var rendererObject = new GameObject("Skinned probe renderer");
                rendererObject.SetParent(root, worldPositionStays: false);
                SkinnedMeshRenderer renderer = rendererObject.AddComponent<SkinnedMeshRenderer>();
                renderer.SharedMesh = _mesh;
                renderer.Materials.Add(_material);
                renderer.SetBones([boneA.Transform, boneB.Transform], boneA.Transform);
                if (_morphEnabled) _renderers.Add(renderer);

                _animatedBones[i] = boneB.Transform;
                _scene.Add(root);
            }

            _scene.Enable();
        }

        private static Mesh CreateTwoBoneMesh()
        {
            var mesh = new Mesh
            {
                Vertices =
                [
                    new Float3(-0.5f, 0f, 0f), new Float3(0.5f, 0f, 0f),
                    new Float3(-0.5f, 1f, 0f), new Float3(0.5f, 1f, 0f),
                    new Float3(-0.5f, 2f, 0f), new Float3(0.5f, 2f, 0f),
                ],
                Normals =
                [
                    new Float3(0f, 0f, -1f), new Float3(0f, 0f, -1f),
                    new Float3(0f, 0f, -1f), new Float3(0f, 0f, -1f),
                    new Float3(0f, 0f, -1f), new Float3(0f, 0f, -1f),
                ],
                BoneIndices =
                [
                    new Float4(0f, 0f, 0f, 0f), new Float4(0f, 0f, 0f, 0f),
                    new Float4(0f, 1f, 0f, 0f), new Float4(0f, 1f, 0f, 0f),
                    new Float4(1f, 0f, 0f, 0f), new Float4(1f, 0f, 0f, 0f),
                ],
                BoneWeights =
                [
                    new Float4(1f, 0f, 0f, 0f), new Float4(1f, 0f, 0f, 0f),
                    new Float4(0.5f, 0.5f, 0f, 0f), new Float4(0.5f, 0.5f, 0f, 0f),
                    new Float4(1f, 0f, 0f, 0f), new Float4(1f, 0f, 0f, 0f),
                ],
                Indices = [0, 2, 1, 1, 2, 3, 2, 4, 3, 3, 4, 5],
                BindPoses = [Float4x4.Identity, Float4x4.CreateTranslation(new Float3(0f, -1f, 0f))],
            };
            return mesh;
        }

        public void RunFrame()
        {
            _angle += 0.01f;
            for (int i = 0; i < _animatedBones.Length; i++)
                _animatedBones[i].LocalEulerAngles = new Float3(0f, 0f, _angle * 57.29578f);

            // ★ N7 — animate one instance's morph weight per frame so the batch palette upload
            // and the per-instance morph fetch run at full cost every frame.
            if (_morphEnabled && _animateMorph)
            {
                for (int i = 0; i < _renderers.Count; i++)
                {
                    if (i < _morphActiveFrom) continue;
                    _renderers[i].SetBlendShapeWeight(0, 50f + 50f * MathF.Sin(_angle * 8f + i));
                }
            }


            RenderStats.BeginFrame();
            _pipeline.Render(_camera, in s_renderingData);
            RenderStats.EndFrame();
        }

        public void Dispose()
        {
            if (_scene.IsActive)
                _scene.Disable();
            _scene.Dispose();
            _target.Dispose();
            _pipeline.Dispose();
            _mesh.Dispose();
        }
    }
}
