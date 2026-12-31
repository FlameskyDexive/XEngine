#!/usr/bin/env dotnet
#:project ../XEngine.Runtime/XEngine.Runtime.csproj
#:property AssemblyName=XEngine.Runtime.Test
#:property PublishAot=false

// Verify ordered screen coverage compaction and restoration across multiple
// GPU pages. An odd texture size exercises the partial 2x2 reads at the edges.
using System.Runtime.InteropServices;
using XEngine.Runtime;
using XEngine.Runtime.Backends.Vulkan;
using XEngine.Runtime.Backends.WebGPU;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Rendering.VirtualGeometry;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Vector;

static void Require(bool ok, string reason)
{
    if (!ok) throw new InvalidOperationException(reason);
}

Require(WebGPUGraphicsDevice.AvoidGeometryCompaction(true, 0x5143, 0x44050A31) &&
    !WebGPUGraphicsDevice.AvoidGeometryCompaction(false, 0x5143, 0x44050A31) &&
    !WebGPUGraphicsDevice.AvoidGeometryCompaction(true, 0x5143, 0x44050A32) &&
    !WebGPUGraphicsDevice.AvoidGeometryCompaction(true, 0x10de, 0x44050A31),
    "Virtual geometry adapter exception leaked to other devices");

static byte[] Read(GraphicsBuffer buffer, int bytes) => Graphics.BackendDevice switch
{
    VulkanGraphicsDevice vk => vk.ReadBuffer(vk.Buffers[buffer.Handle], 0, bytes),
    WebGPUGraphicsDevice web => web.ReadBuffer(web.Buffers[buffer.Handle], 0, bytes),
    _ => throw new NotSupportedException()
};

var errors = new List<string>();
Debug.OnLog += (s, _, level) =>
{
    if (level is LogSeverity.Error or LogSeverity.Exception) errors.Add(s);
};
var backend = args.Length > 0 && !args[0].StartsWith("--", StringComparison.Ordinal) ? args[0] : "WebGPU";
GraphicsBackendSelection.Preferred = Enum.Parse<GraphicsBackend>(backend, true);
Graphics.UseDedicatedRenderThread = Array.IndexOf(args, "--threaded") >= 0;
Graphics.Initialize(debug: true);
try
{
    Require(Graphics.HasDedicatedRenderThread == Graphics.UseDedicatedRenderThread, "Incorrect threading mode");
    Require(!VirtualGeometryBatch.IsDense(299, 10, 10, false) &&
        VirtualGeometryBatch.IsDense(300, 10, 10, false) &&
        VirtualGeometryBatch.IsDense(200, 10, 10, true) &&
        !VirtualGeometryBatch.IsDense(199, 10, 10, true) &&
        !VirtualGeometryBatch.IsDense(int.MaxValue, 65536, 65536, true) &&
        !VirtualGeometryBatch.IsDense(999, 0, 100, false), "Incorrect visibility decision or hysteresis.");
    using var scene = new Scene();
    var go = new GameObject("Visible sections");
    scene.Add(go);
    using var material = new Material(Shader.LoadDefault(DefaultShader.Standard));
    using var extra = Graphics.CreateBuffer(BufferType.StructuredBuffer, new Float4[16]);
    const int count = 65535 + 373, width = 289, height = 231;
    const int large = 1536 * 263 + 3;
    static int MaterialAt(int i) => i < 35007 ? 0 : i < 65535 + 162 ? 2 : 3;
    static int SizeAt(int i) => i == 3 ? large : (i % 3 + 1) * 3;
    var ids = new uint[large + 9];
    for (int i = 0; i < ids.Length; i++) ids[i] = (uint)((i * 23) & 65535);
    foreach (bool packed in new[] { false, true })
    foreach (int slots in new[] { 2, 3, 4 })
    {
        var words = packed ? new uint[(ids.Length + 1) / 2] : ids;
        if (packed)
            for (int i = 0; i < ids.Length; i++) words[i >> 1] |= ids[i] << (16 * (i & 1));
        using var index = Graphics.CreateBuffer(BufferType.StructuredBuffer, words);
        var storage = new VirtualGeometryBatch.Storage(extra, index, extra, extra, ids.Length)
        {
            ExpansionBuffers = slots, FilterVisibleSections = VirtualGeometryBatch.SectionFilter.Enabled, PackedIndices = packed
        };
        using var batch = new VirtualGeometryBatch(go, default, storage, [material, material, material, material], []);
        using var texture = new Texture2D(width, height);
        var map = new uint[width * height];
        // Start with one physical partition. A second primary must take the
        // cached slot in the two-buffer case instead of exceeding the budget.
        map[0] = 0xff010000u;
        texture.SetData<uint>(map.AsMemory());
        batch.Begin();
        batch.Select(0, 0, 3, 0, 0, 0);
        batch.Publish();
        using (var seed = Graphics.GetCommandBuffer())
        {
            batch.Expand(seed);
            batch.CompactVisible(seed, texture);
            Graphics.SubmitAndWait(seed);
        }
        batch.Begin();
        for (int i = 0; i < count; i++)
            batch.Select(MaterialAt(i), i % 5, SizeAt(i), 0, i, 0);
        batch.Publish();
        var draws = new List<IRenderable>();
        batch.Collect(draws);
        var parts = new List<VirtualGeometryBatch.BatchDraw>();
        foreach (VirtualGeometryBatch.BatchDraw d in draws)
            if (parts.Count == 0 || d.Batch != parts[^1].Batch) parts.Add(d);
        Require(parts.Count == 2, "Expected two physical partitions.");
        Require(VirtualGeometryBatch.VisibilityOwner(draws, null) == null, "Ordinary shader must use regular draws.");
        foreach (int pattern in new[] { 0, 1, 2, 3 })
        {
            bool Selected(int i) => pattern switch
            {
                0 => true,
                1 => i % 5 == 3 || i is 0 or 255 or 256 or 65534 or 65535,
                2 => false,
                _ => i == count - 1
            };
            Array.Clear(map);
            for (int i = 0; i < count; i++)
                if (Selected(i)) map[i] = 0xff000000u | (uint)(((i / 65535 + 1) << 16) + i % 65535);
            if (pattern == 3)
            {
                map[^1] = map[count - 1];
                map[count - 1] = 0;
            }
            map[^2] = 0xffffffffu;
            texture.SetData<uint>(map.AsMemory());
            using (var cmd = Graphics.GetCommandBuffer())
            {
                foreach (var p in parts) p.Batch.Expand(cmd);
                batch.CompactVisible(cmd, texture);
                Graphics.SubmitAndWait(cmd);
            }
            Require(errors.Count == 0, string.Join("\n", errors));
            for (int part = 0; part < parts.Count; part++)
            {
                var p = parts[part];
                Require(p.Batch.CanDrawVisible(batch), "Partial draw lost.");
                Require((p.Batch.VisibleArray == p.VertexArray) == (part >= slots - parts.Count),
                    $"Cached index storage exceeded or underused {slots} slots.");
                var indirect = MemoryMarshal.Cast<byte, uint>(Read(p.Batch.VisibleArguments, 4 * 5 * 4).AsSpan());
                var expected = new List<uint>();
                int n0 = part * 65535, n1 = Math.Min(count, n0 + 65535);
                int pos = n0;
                for (int j = 0; j < 4; j++)
                {
                    int begin = expected.Count;
                    for (; pos < n1 && MaterialAt(pos) == j; ++pos)
                    {
                        if (!Selected(pos)) continue;
                        for (int a = 0; a < SizeAt(pos); a++) expected.Add(((uint)(pos - n0) << 16) | ids[pos % 5 + a]);
                    }
                    uint[] want = [(uint)(expected.Count - begin), 1, (uint)begin, 0, 0];
                    var got = indirect.Slice(j * 5, 5);
                    Require(got.SequenceEqual(want),
                        $"pattern={pattern} page={part} material={j} got {string.Join(',',got.ToArray())} expected {string.Join(',',want)}");
                }
                if (expected.Count == 0) continue;
                var indices = MemoryMarshal.Cast<byte, uint>(Read(p.Batch.VisibleArray.Indices!, expected.Count * 4).AsSpan());
                Require(indices.SequenceEqual(CollectionsMarshal.AsSpan(expected)), $"Order or index mismatch: {part}/{pattern}.");
            }
            using (var cmd = Graphics.GetCommandBuffer())
            {
                foreach (var p in parts) p.Batch.Expand(cmd);
                Graphics.SubmitAndWait(cmd);
            }
            for (int part = 0; part < parts.Count; part++)
            {
                var p = parts[part];
                int n0 = part * 65535, n1 = Math.Min(count, n0 + 65535);
                Require(!p.Batch.CanDrawVisible(batch), "Filtered buffer leaked into next camera.");
                var indices = MemoryMarshal.Cast<byte, uint>(Read(p.VertexArray.Indices!, p.Batch.PublishedIndices * 4).AsSpan());
                int written = 0;
                for (int i = n0; i < n1; ++i)
                    for (int a = 0; a < SizeAt(i); ++a)
                        Require(indices[written++] == (((uint)(i - n0) << 16) | ids[i % 5 + a]), "Restore");
                Require(written == indices.Length, "Restored count");
            }
            Require(errors.Count == 0, string.Join("\n", errors));
        }
        Console.WriteLine($"PASS {backend} visible sections: packed={packed}, {count} sections, odd edges, stable order and restore.");
    }
    using var coverageShader = Shader.LoadFromFile("Tools/VirtualGeometry/VisibleSections.shader");
    using var surface = new Material(coverageShader);
    using var tri = Graphics.CreateBuffer(BufferType.StructuredBuffer, new uint[] { 0, 1, 2 });
    using var target = new RenderTexture(97, 83, true, [TextureImageFormat.Color4b]);
    var storage3 = new VirtualGeometryBatch.Storage(extra, tri, extra, extra, 3);
    // Camera at the origin looks along +Z. A depth of one corresponds to
    // Z=10 and the narrow strip around Y=-3 covers the mirrored first box.
    var poses = new Float4[12];
    for (int i = 0; i < 3; ++i)
        VirtualGeometryInstance.Pack(poses.AsSpan(i * 4), new Float3(0, 3 - i * 3, 10),
            Quaternion.Identity, new Float3(-1, 1, 2), new Float3(.05f,.05f,.05f));
    using var transforms = Graphics.CreateBuffer(BufferType.StructuredBuffer, poses);
    using var depth = new RenderTexture(97, 83, true, [TextureImageFormat.Color4b]);
    using var reflected = new VirtualGeometryBatch(go, default,
        storage3 with { Instances = transforms, FilterReflections = true }, [surface], []);
    reflected.Begin();
    for (int i = 0; i < 3; ++i) reflected.Select(0, 0, 3, 0, i, 0);
    reflected.Publish();
    var reflectionItems = new List<IRenderable>();
    reflected.Collect(reflectionItems);
    Require(VirtualGeometryBatch.VisibilityOwner(reflectionItems, null) == null, "Reflections enabled main-view filtering");
    var plane = new PlanarReflectionView(default, Float3.UnitZ, Float3.UnitX, Float3.UnitY,
        new(1,1), .1f, 10, default, 0, new(-3.3f,-2.7f), default);
    void CheckPlane(PlanarReflectionView view, int expected, int first = 0, bool coverTop = false)
    {
        long before = reflected.VisibilityPasses;
        Graphics.BeginFrame();
        using (var cmd = Graphics.GetCommandBuffer("Check receiver"))
        {
            cmd.SetRenderTarget(depth.frameBuffer);
            cmd.SetViewport(0,0,97,83);
            cmd.ClearRenderTarget(ClearFlags.Color | ClearFlags.Depth, new Color(0,0,0,0));
            if (coverTop)
            {
                // An occluder close to the camera covers only the first
                // texture rows. A constant depth can't catch a Y flip used
                // consistently in both tile generation and projected bounds.
                cmd.SetViewport(0,0,97,41);
                reflected.DrawPass(cmd, "Standard");
            }
            cmd.SetRenderTarget(target.frameBuffer);
            cmd.SetViewport(0,0,97,83);
            cmd.ClearRenderTarget(ClearFlags.Color | ClearFlags.Depth, new Color(0,0,0,0));
            reflected.DrawPlanarReflection(cmd, "Standard", depth, view);
            Graphics.Submit(cmd);
        }
        Graphics.EndFrameAndWait();
        // A queued backend can still owe the current submission. The test
        // reads native storage directly, bypassing the ordinary readback queue.
        Graphics.Device.WaitIdle();
        Require(errors.Count == 0, string.Join("\n", errors));
        Require(reflected.VisibilityPasses == before + (expected < 0 ? 0 : 1), "Unexpected reflection fallback.");
        if (expected < 0) return;
        int drawn = BitConverter.ToInt32(Read(reflected.VisibleArguments, 20));
        Require(drawn == expected, $"Reflected index count {drawn}, expected {expected}.");
        if (expected > 0)
        {
            var data = Read(reflected.VisibleArray.Indices!, 12);
            Require((BitConverter.ToUInt32(data) >> 16) == first, "Incorrect surviving reflection section.");
        }
    }
    CheckPlane(plane, 3);
    CheckPlane(plane with { ReceiverHeights = new(2.7f,3.3f) }, 3, 2);
    CheckPlane(plane with { SampleRadius = new(0,.45f) }, 9);
    CheckPlane(plane with { ReceiverHeights = new(15,16) }, 0);
    CheckPlane(plane, 3, coverTop: true);
    CheckPlane(plane with { ReceiverHeights = new(2.7f,3.3f) }, 0, coverTop: true);
    CheckPlane(plane with { ReceiverFar = 5 }, 0);
    // Clear RGB = 0 encodes (-1,-1,-1) with absolute alignment 0.577.
    CheckPlane(plane with { MinimumUp = .7f }, 0);
    CheckPlane(plane with { MinimumUp = .5f }, 3);
    CheckPlane(plane with { Forward = Float3.UnitX }, -1);
    CheckPlane(plane with { MinimumUp = float.NaN }, -1);
    CheckPlane(plane with { HalfTangents = default }, -1);
    CheckPlane(plane with { ReceiverHeights = new(-.2f,.2f) }, 3, 1);
    CheckPlane(plane, 3);
    Console.WriteLine($"PASS {backend} receiver mask, odd viewport, empty, moving, padding and fallback.");
    var fixture = go.AddComponent<SectionFixture>();
    using var original = new VirtualGeometryBatch(go, default, storage3, [surface], []);
    using var filtered = new VirtualGeometryBatch(go, default, storage3 with {FilterVisibleSections = VirtualGeometryBatch.SectionFilter.Enabled}, [surface], []);
    var eye = new GameObject("View");
    scene.Add(eye);
    var camera = eye.AddComponent<Camera>();
    eye.Transform.Position = -eye.Transform.Forward * 3;
    camera.ClearFlags = CameraClearFlags.SolidColor;
    camera.Target = target;
    QualitySettings.HeavyImageEffectsEnabled = true;
    StandardAdditionalCameraData.GetOrAdd(camera).RenderPostProcessing = true;
    var probe = new CoverageProbe();
    camera.Effects.Add(probe);
    scene.Enable();

    byte[] Render(VirtualGeometryBatch view, bool cutout, bool publish = true)
    {
        fixture.View = view;
        if (publish)
        {
            view.Begin();
            view.Select(0, 0, 3, 0, 1, 0);
            view.Select(0, 0, 3, 0, cutout ? 3 : 2, 0);
            view.Publish();
        }
        RenderStats.BeginFrame();
        Graphics.BeginFrame();
        camera.Render();
        Graphics.EndFrameAndWait();
        RenderStats.EndFrame();
        Require(errors.Count == 0, string.Join("\n", errors));
        Require(probe.Attachments == (view == original || !view.SectionFilteringEnabled ? 2 : 3), $"Unexpected attachment count {probe.Attachments}.");
        var pixels = new byte[97 * 83 * 4];
        target.MainTexture.GetData<byte>(pixels);
        return pixels;
    }

    foreach (bool cutout in new[] { false, true, false })
    {
        var reference = Render(original, cutout);
        var pixels = Render(filtered, cutout);
        Require(pixels.AsSpan().SequenceEqual(reference), "Visible color differs from regular draw.");
        for (int y = 0; y < 83; y++)
        for (int x = 0; x < 97; x++)
        {
            int k = (y * 97 + x) * 4;
            bool red = cutout && x < 48;
            Require(pixels[k] == (red ? 255 : 0) && pixels[k + 1] == (red ? 0 : 255),
                $"Color mismatch at {x} {y}: {pixels[k]} {pixels[k + 1]}.");
        }
        Require(Render(filtered, cutout, publish: false).AsSpan().SequenceEqual(reference),
            "Stationary camera failed to restore full prepass geometry");
        int drawn = BitConverter.ToInt32(Read(filtered.VisibleArguments, 20));
        Require(drawn == (cutout ? 6 : 3), $"Indirect index count {drawn}.");
        long passes = filtered.VisibilityPasses;
        filtered.SectionFilteringEnabled = false;
        Require(Render(filtered, cutout, publish: false).AsSpan().SequenceEqual(reference) &&
            filtered.VisibilityPasses == passes, "Bypassing coverage reused stale indirect data.");
        filtered.SectionFilteringEnabled = true;
        Require(Render(filtered, cutout, publish: false).AsSpan().SequenceEqual(reference) &&
            filtered.VisibilityPasses == passes + 1, "Re-enabling coverage failed to refresh IDs.");
    }
    using var auto = new VirtualGeometryBatch(go, default,
        storage3 with { FilterVisibleSections = VirtualGeometryBatch.SectionFilter.Automatic }, [surface], []);
    var profile = new WorldDeviceProfile(false, false, true, true, 16384, 16L << 30, 32L << 30);
    camera.WorldBudget = new WorldRenderGovernor(profile);
    auto.Begin();
    for (int i = 0; i < 5; ++i) auto.Select(0, 0, 3, 0, 1, 0);
    auto.Publish();
    var automatic = new List<IRenderable>();
    auto.Collect(automatic);
    Require(VirtualGeometryBatch.VisibilityOwner(automatic, null, camera, 2, 1) == null &&
        VirtualGeometryBatch.VisibilityOwner(automatic, null, camera, 1, 1) == auto &&
        VirtualGeometryBatch.VisibilityOwner(automatic, null, camera, 2, 1) == auto &&
        VirtualGeometryBatch.VisibilityOwner(automatic, null, camera, 3, 1) == null,
        "Automatic section filter failed to use current camera target.");
    camera.WorldBudget = new WorldRenderGovernor(profile with { IsBrowser = true });
    Require(VirtualGeometryBatch.VisibilityOwner(automatic, null, camera, 1, 1) == null,
        "Browser camera ignored its budget.");
    var list = new List<IRenderable>();
    filtered.Collect(list);
    Require(VirtualGeometryBatch.VisibilityOwner(list, null) == filtered, "Eligible batch rejected");
    original.Collect(list);
    Require(VirtualGeometryBatch.VisibilityOwner(list, null) == null, "Mixed scene must use ordinary draws");
    Require(VirtualGeometryBatch.VisibilityOwner(list, [false, true]) == filtered, "Culled incompatible draw should be ignored");
    Require(VirtualGeometryBatch.VisibilityOwner(list, [true, true]) == null, "Empty views must have no ID target");
    Console.WriteLine($"PASS {backend} camera coverage, masked foreground, exact stationary redraw, fallback and indirect counts, threaded={Graphics.HasDedicatedRenderThread}.");
}
finally
{
    RenderTexture.DisposeTemporaryPool();
    Graphics.FlushDeferredDisposes();
    Graphics.Dispose();
}

public sealed class SectionFixture : MonoBehaviour
{
    public VirtualGeometryBatch? View;
    public override void OnRenderCollect(Camera camera, List<IRenderable> renderables, List<IRenderableLight> lights)
        => View?.Collect(renderables);
}

sealed class CoverageProbe : ImageEffect
{
    public int Attachments;
    public override RenderFeatureRequirements Requirements => RenderFeatureRequirements.Depth | RenderFeatureRequirements.MotionVectors;
    public override void OnRenderEffect(RenderContext context) => Attachments = context.DepthNormals.InternalTextures.Length;
}
