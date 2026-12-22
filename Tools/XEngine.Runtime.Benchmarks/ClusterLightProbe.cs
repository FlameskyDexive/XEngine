using System.Globalization;
using System.Text.Json;

using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Vector;

namespace XEngine.Runtime.Benchmarks;

/// <summary>
/// GPU frame-cost A/B probe for the clustered light list (P3.2): renders a many-point-light,
/// many-object scene at 1920x1080 through the full StandardRenderPipeline on a real Vulkan device
/// and reports per-frame cost with the clustered lookup path
/// (<see cref="SceneLightSystem.ClusteredLightingEnabled"/> = true) versus the per-fragment BVH
/// walk (false).
///
/// <para>
/// Measurement note: the Vulkan backend only writes its timestamp query pool when a real
/// swapchain is present (<c>SubmitTimestampFrameStart</c> early-outs on <c>!HasSwapchain</c>), so
/// an offscreen probe cannot read <c>Graphics.LastGpuTimestampFrame</c>. Instead every command
/// buffer is submitted with <c>wait: true</c>, which blocks on a <c>vkWaitForFences</c> until the
/// GPU has retired that submission. Wall-clock per frame is therefore fully GPU-serialized: in
/// this deliberately fragment-bound scene (1920x1080, 400 lit cubes, 32/64 overlapping point
/// lights) the delta between the two legs is dominated by fragment shading cost. This is a
/// GPU-bound proxy, not a pure GPU timestamp; it is labelled as such in the report.
/// </para>
///
/// <para>
/// One leg per process: without a swapchain <c>BeginFrameLocked</c> also skips
/// <c>ResetDescriptorPools</c>, so descriptor sets accumulate until the pool cap. Running a
/// single (lights, path, round) leg per invocation keeps each run well inside that budget and
/// gives both legs an identically cold process.
/// </para>
/// </summary>
internal static class ClusterLightProbe
{
    private const int RenderWidth = 1920;
    private const int RenderHeight = 1080;
    private const float FieldWidth = 70f;
    private const float FieldDepth = 70f;
    private const float FieldHeight = 30f;

    private static bool _sparse;

    public static void RunLeg(string outputPath, int lightCount, bool clustered, int round, int warmupFrames, int measuredFrames, bool sparse)
    {
        _sparse = sparse;
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        string? directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        bool previousPlaying = Application.IsPlaying;
        GraphicsBackend? previousBackend = GraphicsBackendSelection.Preferred;
        bool previousClustered = SceneLightSystem.ClusteredLightingEnabled;

        try
        {
            Application.IsPlaying = true;
            GraphicsBackendSelection.Preferred = GraphicsBackend.Vulkan;
            Graphics.Initialize(debug: false);
            SceneLightSystem.ClusteredLightingEnabled = clustered;

            using var scenario = new Scenario(lightCount);

            for (int i = 0; i < warmupFrames; i++)
                scenario.RenderFrame();

            var frameMs = new List<double>(measuredFrames);
            double clusterBuildTotalMs = 0;
            long clusterEntriesTotal = 0;

            for (int i = 0; i < measuredFrames; i++)
            {
                RenderStats.BeginFrame();
                long start = System.Diagnostics.Stopwatch.GetTimestamp();
                scenario.RenderFrame();
                Graphics.Device!.WaitIdle();
                long end = System.Diagnostics.Stopwatch.GetTimestamp();
                RenderStats.EndFrame();

                frameMs.Add((end - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
                clusterBuildTotalMs += RenderStats.Last.LightClusterBuildMs;
                clusterEntriesTotal += RenderStats.Last.LightClusterEntries;
            }

            frameMs.Sort();
            var record = new
            {
                scenario = "StandardRenderPipeline.PointLightField",
                distribution = _sparse ? "sparse" : "dense",
                renderTarget = $"{RenderWidth}x{RenderHeight}",
                objects = 2,
                lights = lightCount,
                path = clustered ? "cluster" : "bvh",
                round,
                warmupFrames,
                measuredFrames,
                frameMeanMs = frameMs.Average(),
                frameMedianMs = Percentile(frameMs, 0.5),
                frameP95Ms = Percentile(frameMs, 0.95),
                frameMinMs = frameMs[0],
                clusterBuildMeanMs = clusterBuildTotalMs / measuredFrames,
                clusterEntriesMean = clusterEntriesTotal / measuredFrames,
                // The measured frame window includes the CPU-side cluster build, which is pure
                // added cost on the clustered leg. Subtracting it isolates the GPU/draw side so
                // the two legs' shading cost can be compared directly.
                frameMeanMinusBuildMs = frameMs.Average() - clusterBuildTotalMs / measuredFrames,
                frameMedianMinusBuildMs = Percentile(frameMs, 0.5) - clusterBuildTotalMs / measuredFrames,
                generatedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
            };

            File.AppendAllText(outputPath, JsonSerializer.Serialize(record) + Environment.NewLine);
            Console.WriteLine(
                $"lights={lightCount} range={(_sparse ? "sparse" : "dense")} path={(clustered ? "cluster" : "bvh")} round={round}: " +
                $"mean {record.frameMeanMs:F3} ms, median {record.frameMedianMs:F3} ms, p95 {record.frameP95Ms:F3} ms, " +
                $"min {record.frameMinMs:F3} ms, build {record.clusterBuildMeanMs:F4} ms, " +
                $"gpu(mean-build) {record.frameMeanMinusBuildMs:F3} ms, entries {record.clusterEntriesMean}");
        }
        finally
        {
            SceneLightSystem.ClusteredLightingEnabled = previousClustered;
            if (Graphics.Device != null)
                Graphics.Dispose();
            GraphicsBackendSelection.Preferred = previousBackend;
            Application.IsPlaying = previousPlaying;
        }
    }

    private static double Percentile(List<double> sorted, double p)
    {
        if (sorted.Count == 0) return 0;
        double rank = p * (sorted.Count - 1);
        int lo = (int)rank;
        int hi = Math.Min(lo + 1, sorted.Count - 1);
        double frac = rank - lo;
        return sorted[lo] * (1 - frac) + sorted[hi] * frac;
    }

    /// <summary>A field of lit cubes under many overlapping point lights, rendered offscreen at
    /// 1920x1080 through the full StandardRenderPipeline.</summary>
    private sealed class Scenario : IDisposable
    {
        private readonly Scene _scene;
        private readonly Camera _camera;
        private readonly RenderTexture _target;
        private readonly Mesh _cube;
        private readonly Material _material;

        public Scenario(int lightCount)
        {
            _scene = new Scene();
            _scene.Skybox.Mode = Scene.SkyboxMode.SolidColor;
            _scene.Fog.Mode = Scene.FogParams.FogMode.Off;
            _scene.Ambient.Mode = Scene.AmbientLightParams.AmbientMode.Uniform;
            _scene.Ambient.Strength = 0.1f;
            _scene.Ambient.Color = new Float4(1f, 1f, 1f, 1f);

            var cameraObject = new GameObject("Probe camera");
            _camera = cameraObject.AddComponent<Camera>();
            _target = new RenderTexture(RenderWidth, RenderHeight, true, [TextureImageFormat.Color4b]);
            _camera.Target = _target;
            _camera.ClearFlags = CameraClearFlags.SolidColor;
            _camera.ClearColor = new Color(0.02f, 0.02f, 0.04f, 1f);
            _camera.Pipeline = new StandardRenderPipeline();
            // Low, shallow-angle view so the floor slab fills the frame: every pixel is a lit
            // fragment that must resolve its local light set.
            cameraObject.Transform.Position = new Float3(0f, 4f, -6f);
            cameraObject.Transform.LocalEulerAngles = new Float3(10f, 0f, 0f);
            _scene.Add(cameraObject);

            _cube = Mesh.CreateCube(Float3.One);
            _material = new Material(Shader.LoadDefault(DefaultShader.Standard));
            _material.SetColor("_MainColor", new Color(0.75f, 0.75f, 0.75f, 1f));

            // Few draws, maximum fragment coverage: a large floor slab plus a backdrop wall fill
            // the viewport, so per-fragment lighting cost dominates rather than draw submission.
            // (A field of many small cubes makes the probe submission-bound and buries the signal.)
            var floorObject = new GameObject("Floor");
            MeshRenderer floorRenderer = floorObject.AddComponent<MeshRenderer>();
            floorRenderer.Mesh = _cube;
            floorRenderer.Material = _material;
            floorObject.Transform.Position = new Float3(0f, -0.5f, FieldDepth * 0.5f);
            floorObject.Transform.LocalScale = new Float3(FieldWidth, 1f, FieldDepth);
            _scene.Add(floorObject);

            var wallObject = new GameObject("Backdrop");
            MeshRenderer wallRenderer = wallObject.AddComponent<MeshRenderer>();
            wallRenderer.Mesh = _cube;
            wallRenderer.Material = _material;
            wallObject.Transform.Position = new Float3(0f, FieldHeight * 0.5f, FieldDepth);
            wallObject.Transform.LocalScale = new Float3(FieldWidth, FieldHeight, 1f);
            _scene.Add(wallObject);

            // Two light distributions:
            //  dense  - large overlapping ranges, so a typical fragment sits inside many light
            //           volumes. Both paths must evaluate all of them; shading dominates.
            //  sparse - many small localized lights spread over the field, so a fragment is
            //           inside only one or two while the BVH still has a deep tree to descend.
            //           This is the case clustered light lists are supposed to win.
            var rng = new Random(20260818);
            for (int i = 0; i < lightCount; i++)
            {
                var lightObject = new GameObject($"Point {i}");
                PointLight light = lightObject.AddComponent<PointLight>();
                light.CastShadows = false;
                light.Range = _sparse
                    ? 1.5f + (float)rng.NextDouble() * 1.5f
                    : 8f + (float)rng.NextDouble() * 8f;
                light.Intensity = 0.25f + (float)rng.NextDouble() * 0.5f;
                light.Color = new Color(
                    0.25f + (float)rng.NextDouble() * 0.75f,
                    0.25f + (float)rng.NextDouble() * 0.75f,
                    0.25f + (float)rng.NextDouble() * 0.75f,
                    1f);
                lightObject.Transform.Position = new Float3(
                    ((float)rng.NextDouble() - 0.5f) * FieldWidth,
                    1.5f + (float)rng.NextDouble() * 5f,
                    (float)rng.NextDouble() * FieldDepth);
                _scene.Add(lightObject);
            }

            _scene.Enable();
        }

        public void RenderFrame()
        {
            Graphics.BeginFrame();
            _camera.Pipeline!.Render(_camera, new RenderingData { SkipUI = true });
            Graphics.EndFrameAndWait();
        }

        public void Dispose()
        {
            _scene.Dispose();
            _material.Dispose();
            _cube.Dispose();
            _target.Dispose();
        }
    }
}
