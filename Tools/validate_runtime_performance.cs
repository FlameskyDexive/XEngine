#!/usr/bin/env dotnet
#:project ../XEngine.Runtime/XEngine.Runtime.csproj
#:property AssemblyName=XEngine.Runtime.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_runtime_performance.cs [-- local-video [vertex.metallib fragment.metallib]]
// dotnet run --file Tools/validate_runtime_performance.cs -- --metal-upload
// dotnet run --file Tools/validate_runtime_performance.cs -- --metal-threaded-upload
using System.Buffers;
using XEngine.Async;
using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Runtime.Profiling;
using XEngine.Runtime.Rendering.Shaders;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Runtime.RHI.Shaders;
using XEngine.Runtime.Backends.Metal;
using XEngine.Runtime.Video;

static void Check(bool ok, string message)
{
    if (!ok) throw new InvalidOperationException(message);
}

static void WaitFor(Func<bool> ready, string message)
{
    if (!SpinWait.SpinUntil(ready, 5000)) throw new TimeoutException(message);
}

static void CheckPoster(VideoPlaybackSession player, string uri)
{
    List<double> pts = [];
    player.FramePresented += frame => pts.Add(frame.PtsSeconds);
    string? error = null;
    player.PlaybackFailed += (code, message) => error = message;
    var first = player.PrepareAsync(uri).GetAwaiter();
    var duplicate = player.PrepareAsync(uri).GetAwaiter();
    WaitFor(() => first.IsCompleted && duplicate.IsCompleted, "prime");
    first.GetResult();
    duplicate.GetResult();
    Check(player.State == VideoPlaybackState.Ready, $"not ready: {error}");
    WaitFor(() => player.QueuedFrameCount == VideoPlaybackSession.FrameQueueCapacity, "background fill");
    player.Pump();
    player.Pump();
    Check(pts.Count == 1 && Math.Abs(pts[0] - player.Metadata.StartTimeSeconds) < 0.001, "poster skipped");
    Check(player.QueuedFrameCount >= 3, "poster consumed future frames");
    Check(player.PrepareAsync(uri).GetAwaiter().IsCompleted, "ready source should be cached");
    player.Pump();
    Check(pts.Count == 1, "poster uploaded twice");
    player.Play();
    player.Pump();
    player.Stop();
    WaitFor(() => player.QueuedFrameCount > 0, "rewind refill");
    player.Pump();
    Check(pts.Count >= 2 && pts[^1] == pts[0], "stop must rewind");
}

if (args is ["--metal-upload" or "--metal-threaded-upload"])
{
    var backend = new MetalGraphicsDevice(new GraphicsDeviceOptions { Backend = GraphicsBackend.Metal });
    using IGraphicsDevice metal = args[0] == "--metal-threaded-upload"
        ? new RenderThreadGraphicsDevice(backend) { MaxQueuedFrames = 1 }
        : backend;
    metal.Initialize(null);
    var property = typeof(Graphics).GetProperty(nameof(Graphics.Device))!;
    property.SetValue(null, metal);
    try
    {
        const int width = 2048, height = 1024;
        byte[] pixels = new byte[width * height * 4];
        new Random(42).NextBytes(pixels);
        using var image = new Texture2D(width, height, generateMipmaps: true);
        var upload = new TextureUpload(image, pixels, 0, true, TextureMin.Linear, TextureMag.Linear);
        image.PendingUpload = upload;
        upload.Enqueue();
        AssetLoadingConfig.TextureUploadBytesPerFrame = 1024 * 1024;
        AssetLoadingConfig.TextureUploadBudgetMilliseconds = 1000;
        for (int i = 0; i < 8; i++)
        {
            Check(!image.IsReadyForRendering, "partial Metal upload exposed early");
            TextureUpload.Tick();
        }
        Check(image.IsReadyForRendering, "Metal upload did not finish within the byte budget");
        var result = new byte[pixels.Length];
        image.GetData<byte>(result);
        Check(pixels.AsSpan().SequenceEqual(result), "Metal row data or ordering mismatch");
        Console.WriteLine("Metal verified 8 MiB in eight frames with exact GPU readback.");

        using var odd = new Texture2D(259, 65, imageFormat: TextureImageFormat.Byte);
        using var cube = new Cubemap(32, imageFormat: TextureImageFormat.Color4b);
        var expected = new byte[259 * 65];
        var actual = new byte[expected.Length];
        byte[] strip = new byte[257];
        byte[] face = new byte[cube.FaceByteSize(0)];
        metal.WaitIdle();
        ulong before = metal.GetFenceValue();
        metal.BeginFrame();
        odd.SetData<byte>(expected);
        if (OperatingSystem.IsMacOS())
            Check(metal.GetFenceValue() == before, "Metal SetData forced a synchronous submit");
        metal.WaitFence(before + 1);
        Check(metal.GetFenceValue() > before, "explicit fence did not submit the open batch");
        for (int y = 1; y <= 63; ++y)
        {
            strip.AsSpan().Fill((byte)y);
            odd.SetData<byte>(strip, 1, y, 257, 1);
            strip.CopyTo(expected, y * 259 + 1);
        }
        for (int i = 0; i < 6; ++i)
        {
            face.AsSpan().Fill((byte)(i + 1));
            cube.SetFaceData<byte>(i, face);
        }
        // Force a mid-frame flush, then verify each slice and untouched border.
        odd.GetData<byte>(actual);
        Check(actual.AsSpan().SequenceEqual(expected), "Metal partial upload or padded pitch");
        for (int i = 0; i < 6; ++i)
        {
            Array.Clear(face);
            cube.GetFaceData(i, face);
            Check(!face.AsSpan().ContainsAnyExcept((byte)(i + 1)), "Metal cube face ordering");
        }
        metal.EndFrame();

        // Saturate the staging pool in one batch, then overwrite the same
        // destination on the next frame to exercise retirement and page reuse.
        for (int pass = 0; pass < 2; ++pass)
        {
            metal.BeginFrame();
            new Random(43 + pass).NextBytes(pixels);
            image.SetData<byte>(pixels); // Larger than a single staging page.
            if (pass == 0)
            {
                image.GetData<byte>(result);
                Check(pixels.AsSpan().SequenceEqual(result), "Metal oversized update");
            }
            for (int y = 0; y < height; y += 64)
            {
                var rows = pixels.AsMemory(y * width * 4, 64 * width * 4);
                rows.Span.Fill((byte)(y / 64 + pass));
                image.SetData(rows, 0, y, width, 64);
            }
            pixels.AsSpan(0, 64 * width * 4).Fill(255);
            image.SetData(pixels.AsMemory(0, 64 * width * 4), 0, 0, width, 64);
            if (pass == 0) metal.WaitIdle();
            metal.EndFrame();
            image.GetData<byte>(result);
            Check(pixels.AsSpan().SequenceEqual(result), "Metal staging page reused before completion");
        }
        Console.WriteLine("Metal batch, cube, odd pitch, pool overflow and page reuse passed.");
    }
    finally { property.SetValue(null, null); }
    return;
}

var factory = new DecoderFactory();
using (var player = new VideoPlaybackSession(factory, () => 0))
{
    CheckPoster(player, "fake");
    Check(factory.Opened == 1, "duplicate decoder");
}
if (args.Length > 0)
{
    using var native = new VideoPlaybackSession(() => 0);
    CheckPoster(native, args[0]);
}
Console.WriteLine("Video poster, predecode and rewind passed.");

var db = new StreamingBackend();
AssetDatabase.Current = db;
try
{
    using var source = new Scene();
    var root = new GameObject("dependencies");
    var links = root.AddComponent<StreamLinks>();
    links.First = links.Repeated = new AssetRef<Mesh>(db.First);
    links.Second = new AssetRef<Mesh>(db.Second);
    links.NeverFollow = new AssetRef<Scene>(db.Ignored);
    source.Add(root);
    db.SceneData = Serializer.Serialize(typeof(object), source);
    AssetLoadingConfig.DependencyRequestsPerFrame = 1;
    var op = Scene.LoadSceneAsync(Guid.NewGuid());
    op.AllowSceneActivation = false;
    for (int i = 0; i < 100 && op.Progress < 0.9f; i++) SceneLoadOperation.Tick();
    Check(op.Progress >= 0.9f && op.Error == null, "scene staging");
    AssetLoader.Tick();
    WaitFor(() => db.Loaded == 1, "first prefetch");
    Check(db.GetCached(db.Nested) is null, "preload admission budget");
    WaitFor(() => { AssetLoader.Tick(); return db.Loaded >= 3; }, "transitive prefetch");
    Check(db.GetReloadCount(db.First) == 1 && db.GetReloadCount(db.Second) == 1 &&
          db.GetReloadCount(db.Nested) == 1 && db.GetReloadCount(db.Ignored) == 0, "dedup, cycles, scene exclusion");
    op.Cancel();
    AssetLoader.Stop();
    AssetLoadingConfig.PreloadDependencies = false;
    AssetLoader.Prefetch(db.Ignored);
    AssetLoader.Tick();
    Check(db.GetCached(db.Ignored) is null, "disabled preload");
    AssetLoadingConfig.PreloadDependencies = true;

    var cold = db.GetCached(db.First)!;
    long single = AssetMemory.EstimateBytes(cold);
    Check(single >= 42, "mesh byte estimate");
    AssetDatabase.LockPermanent(db.Second);
    AssetDatabase.ForceIdle(db.First);
    AssetDatabase.ForceIdle(db.Second);
    AssetLoadingConfig.CacheBudgetBytes = single;
    AssetLoadingConfig.CacheEvictionsPerFrame = 1;
    db.TrimCache();
    Check(db.BudgetEvictions == 1 && cold.IsDisposed && db.EstimatedCacheBytes == single * 2,
        "one pressure eviction");
    db.TrimCache();
    Check(db.GetCached(db.Nested) is not null && db.GetCached(db.Second) is not null && db.BudgetEvictions == 1,
        "recent and locked assets retained");
    AssetDatabase.Unlock(db.Second);
    AssetDatabase.ForceIdle(db.Second);
    AssetDatabase.ForceIdle(db.Nested);
    db.TrimCache();
    Check(db.BudgetEvictions == 2 && db.EstimatedCacheBytes == single, "per-step eviction limit");
    AssetLoadingConfig.CacheBudgetBytes = 0;
    db.TrimCache();
    Check(db.BudgetEvictions == 2, "budget disabled");
    Console.WriteLine("Dependency graph and cache pressure passed.");
}
finally { AssetLoader.Stop(); AssetDatabase.Current = null; }

FrameStutterDiagnostics.Clear();
FrameStutterDiagnostics.ThresholdMilliseconds = 30;
long ms = System.Diagnostics.Stopwatch.Frequency / 1000;
ProfilerFrames.Entry SpanOf(string name, int from, int to, byte depth) => new()
{
    Id = ProfilerFrames.Intern(name), StartTicks = from * ms, EndTicks = to * ms, Depth = depth
};
ProfilerFrames.Entry[] scopes = [SpanOf("Update", 0, 60, 0), SpanOf("Render", 0, 52, 1),
    SpanOf("Upload", 2, 40, 2), SpanOf("Other", 52, 58, 1), SpanOf("Next", 70, 80, 0)];
FrameStutterDiagnostics.Analyze(1, scopes.AsSpan(4));
Check(FrameStutterDiagnostics.Count == 0, "fast frame");
using (new FrameStutterDiagnostics.Callback(new StreamLinks(), "Update")) Thread.SpinWait(500);
FrameStutterDiagnostics.Analyze(2, scopes);
var slow = FrameStutterDiagnostics.Get();
Check(slow.Operation == "Upload" && Math.Abs(slow.SelfMilliseconds - 38) < 0.1 &&
    Math.Abs(slow.CpuMilliseconds - 70) < 0.1 && slow.Script == "StreamLinks.Update", "exclusive time + callback");
for (int i = 3; i <= 100; i++) FrameStutterDiagnostics.Analyze(i, scopes);
Check(FrameStutterDiagnostics.Count == 64 && FrameStutterDiagnostics.Get(63).Frame == 37, "bounded history");
FrameStutterDiagnostics.Clear();
FrameStutterDiagnostics.RecordPresentation(new(127, 114, 110, 18, 4096));
FrameStutterDiagnostics.Analyze(101, scopes.AsSpan(4));
var tail = FrameStutterDiagnostics.Get();
Check(tail.Operation == "EndFrame" && tail.CpuMilliseconds == 127 && tail.EndFrameMilliseconds == 114 &&
    tail.RenderThreadWaitMilliseconds == 110 && tail.GcPauseMilliseconds == 18 &&
    tail.MainThreadAllocatedBytes == 4096, "end-of-frame stall with overlapping GC pause");
FrameStutterDiagnostics.Analyze(102, scopes.AsSpan(4));
Check(FrameStutterDiagnostics.Count == 1, "presentation timing leaked into the next frame");
FrameStutterDiagnostics.Clear();
Console.WriteLine("CPU hitch attribution passed.");

// Hold the consumer briefly so both submissions and the sync boundary
// are guaranteed to be queued before it looks for more work.
var recorder = new RecordingDevice();
using (var thread = new RenderThreadGraphicsDevice(recorder))
using (var gate = new ManualResetEventSlim())
{
    recorder.Gate = gate;
    thread.Execute(CommandBufferPool.Rent("hold"), false);
    thread.Execute(CommandBufferPool.Rent("first"), false);
    thread.Execute(CommandBufferPool.Rent("last"), false);
    gate.Set();
    thread.Execute(CommandBufferPool.Rent("sync"), true);
    thread.Execute(CommandBufferPool.Rent("lone"), false);
    thread.WaitIdle();
    Check(recorder.Submissions.SequenceEqual(["hold", "first+", "last", "sync!", "lone"]),
        "queued submissions crossed a barrier, reordered, or stranded the last upload");
    Check(thread.ExecutedCommandBuffers == 5, "batched command accounting");
    Console.WriteLine("Render queue batching, FIFO, synchronous submit and idle barrier passed.");
}

// Run a real shader-pass lookup and render-thread dispatch with a recording device.
var device = new RecordingDevice();
using (var threaded = new RenderThreadGraphicsDevice(device))
{
    var property = typeof(Graphics).GetProperty(nameof(Graphics.Device))!;
    property.SetValue(null, threaded);
    try
    {
        ShaderPass Pass(string name) => new(name, null, null, default, "void main() {}", "void main() {}", "");
        using var shader = new Shader("warm", [], [Pass("A"), Pass("B")]);
        using var mat = new Material(shader);
        using var mesh = StreamingBackend.Triangle();
        mesh.Upload();
        mesh.VertexArrayObject!.Handle = 42;
        string before = mat.KeywordKey;
        ShaderWarmup.Request(mat, mesh);
        ShaderWarmup.Request(mat, mesh);
        Check(ShaderWarmup.PendingCount == 1, "duplicate warmup");
        ShaderWarmup.Tick();
        threaded.WaitIdle();
        Check(device.Keys.Count == 1 && ShaderWarmup.PendingCount == 1, "one pass per frame");
        ShaderWarmup.Tick();
        threaded.WaitIdle();
        Check(device.Keys.Count == 2 && ShaderWarmup.PendingCount == 0, "all passes prepared");
        Check(device.Keys[0].VertexLayoutId == mesh.VertexArrayObject.Format.LayoutId &&
            device.Keys[0].VertexArrayHandle == 42 && mat.KeywordKey == before &&
            device.ExecutingThread != Environment.CurrentManagedThreadId, "exact key and render-thread affinity");
        using var staged = new Scene();
        var model = new GameObject("mesh");
        var renderer = model.AddComponent<MeshRenderer>();
        renderer.Mesh = new AssetRef<Mesh>(mesh);
        renderer.Materials.Add(new AssetRef<Material>(mat));
        renderer.Materials.Add(new AssetRef<Material>(mat));
        foreach (var step in staged.RestoreObjects([model], preload: true)) { }
        Check(ShaderWarmup.PendingCount == 1, "automatic collection and submesh dedup");
        ShaderWarmup.Tick();
        threaded.WaitIdle();
        Check(device.Keys.Count == 3 && device.Keys[2].Equals(device.Keys[0]),
            "scene collection and explicit warmup should share a variant");
        staged.Dispose();
        ShaderWarmup.Tick();
        threaded.WaitIdle();
        Check(ShaderWarmup.PendingCount == 0 && device.Keys.Count == 3, "drop canceled scene warmup");
    }
    finally { ShaderWarmup.Clear(); property.SetValue(null, null); }
}
Console.WriteLine("Shader passes and render-thread PSO dispatch passed.");

// Optional on macOS. Each single-stage library uses main0 and the vertex input is float3 at location 0.
if (args.Length >= 3)
{
    using var metal = new MetalGraphicsDevice(new GraphicsDeviceOptions { Backend = GraphicsBackend.Metal });
    metal.Initialize(null);
    var property = typeof(Graphics).GetProperty(nameof(Graphics.Device))!;
    property.SetValue(null, metal);
    try
    {
        using var variant = new ShaderVariant(new CompiledShaderBytecode(ShaderLanguage.Hlsl,
            ShaderBytecodeFormat.MetalLib, File.ReadAllBytes(args[1]), File.ReadAllBytes(args[2])));
        using var mesh = StreamingBackend.Triangle();
        using var target = new RenderTexture(32, 32, true, [TextureImageFormat.Color4b]);
        mesh.Upload();
        var vao = mesh.VertexArrayObject!;
        var raster = new RasterizerState();
        bool i32 = mesh.IndexFormat == IndexFormat.UInt32;
        var pipeline = new PipelineWarmup(variant, vao, mesh.MeshTopology, raster, i32, target.frameBuffer);
        pipeline.Execute(metal);
        Check(metal.PipelineCreateCount == 1, "native pipeline creation");
        var draw = Graphics.GetCommandBuffer();
        draw.SetRenderTarget(target.frameBuffer);
        draw.SetRasterState(raster);
        draw.SetShader(variant);
        draw.DrawIndexed(vao, mesh.MeshTopology, 3, index32bit: i32);
        Graphics.SubmitAndWait(draw);
        Check(metal.PipelineCreateCount == 1 && metal.PipelineCacheHitCount >= 1, "draw missed warmed Metal PSO");
        Console.WriteLine("Metal offscreen draw reused warmed PSO.");
        XTaskLoopHelper.Initialize(Environment.CurrentManagedThreadId);
        Application.IsPlaying = true;
        using var staged = new Scene();
        var screen = new GameObject("auto video");
        var video = screen.AddComponent<VideoPlayer>();
        video.AudioOutputMode = VideoAudioOutputMode.None;
        video.Source = VideoSource.Url;
        video.Url = args[0];
        video.PlayOnAwake = true;
        foreach (var step in staged.RestoreObjects([screen], preload: true)) { }
        WaitFor(() =>
        {
            XTaskLoopHelper.Tick(FrameTiming.Update);
            return video.Texture is not null;
        }, "staged video upload");
        var poster = video.Texture!;
        Check(!video.IsPlaying && video.IsReady && poster.IsReadyForRendering && !video.HasBeenEnabled,
            "staged poster became visible before activation");
        var rgba = new byte[poster.Width * poster.Height * 4];
        poster.GetData<byte>(rgba);
        Check(rgba[3] == 255, "empty poster readback");
        staged.Dispose();
        Check(poster.IsDisposed && video.Texture is null && !video.IsReady, "staged video leaked on cancellation");
        Application.IsPlaying = false;
        Console.WriteLine("Staged video texture readback and cancellation passed.");
    }
    finally { property.SetValue(null, null); }
}

public sealed class StreamLinks : MonoBehaviour
{
    public AssetRef<Mesh> First, Repeated, Second;
    public AssetRef<Scene> NeverFollow;
}

sealed class StreamingBackend : AssetBackendBase
{
    public readonly Guid First = Guid.NewGuid(), Second = Guid.NewGuid(), Nested = Guid.NewGuid(), Ignored = Guid.NewGuid();
    public EchoObject? SceneData;
    public volatile int Loaded;
    protected internal override Task<EchoObject?> ReadSceneAsync(Guid guid) => Task.FromResult(SceneData);
    public static Mesh Triangle() => new() { Vertices = [default, default, default], Indices = [0, 1, 2] };
    protected override EngineObject LoadFresh(Guid id)
    {
        var data = EchoObject.NewCompound();
        data["AssetID"] = new EchoObject((id == First ? Nested : First).ToString());
        new AssetRef<Mesh>().Deserialize(data, new SerializationContext());
        var mesh = Triangle();
        mesh.AssetID = id;
        SetLoaded(id, mesh);
        Loaded++;
        return mesh;
    }
}

sealed class DecoderFactory : IVideoDecoderFactory
{
    internal int Opened;
    public IVideoDecoder Create(IAudioPcmSink? sink, int rate, int channels) => new Decoder(this);

    sealed class Decoder(DecoderFactory factory) : IVideoDecoder
    {
        private int _index;
        public VideoMediaInfo Metadata { get; } = new()
        {
            Container = "fake", CanSeek = true, DurationSeconds = 2,
            Video = new() { Width = 1, Height = 1, CodedWidth = 1, CodedHeight = 1, Codec = "raw", Fps = 30 }
        };
        public bool HasAudio => false;
        public void Open(string uri, CancellationToken token) => factory.Opened++;
        public void ConfigureAudio(IAudioPcmSink sink, int rate, int channels) { }
        public void SetAudioSpeed(float speed) { }
        public VideoFrame DecodeFirstFrame(CancellationToken token) => throw new NotSupportedException();
        public PooledVideoFrame? DecodeNextFrame(CancellationToken token, ArrayPool<byte> pool) =>
            new PooledVideoFrame(pool, pool.Rent(4), 4, 1, 1, _index++ / 30.0);
        public void Seek(double seconds, CancellationToken token) => _index = 0;
        public void Dispose() { }
    }
}

sealed class RecordingDevice : IGraphicsDevice, IPipelineWarmer, IQueuedCommandBatch
{
    internal readonly List<GraphicsPipelineKey> Keys = [];
    public int ExecutingThread;
    public GraphicsBackend Backend => GraphicsBackend.OpenGL;
    public GraphicsDeviceCapabilities Capabilities { get; } = new() { MaxTextureSize = 4096 };
    public bool IsInitialized => true;
    public void Initialize(IWindowSurface? surface) { }
    public void Shutdown() { }
    public void BeginFrame() { }
    public void EndFrame() { }
    public ManualResetEventSlim? Gate;
    public List<string> Submissions = [];
    public bool CanBatchOutsideFrame => Gate != null;
    public void ExecuteBeforeNext(CommandBuffer commands) => Record(commands, "+");
    public void Execute(CommandBuffer commands, bool wait) => Record(commands, wait ? "!" : "");
    private void Record(CommandBuffer commands, string suffix)
    {
        if (commands.Name == "hold")
        {
            if (Gate?.Wait(5000) != true) throw new TimeoutException();
            suffix = "";
        }
        Submissions.Add(commands.Name + suffix);
        CommandBufferPool.Return(commands);
    }
    public void Warmup(PipelineWarmup job) { ExecutingThread = Environment.CurrentManagedThreadId; Keys.Add(job.Key()); }
    public void WaitIdle() { }
    public ulong GetFenceValue() => 0;
    public void WaitFence(ulong value) { }
    public void Dispose() { }
}
