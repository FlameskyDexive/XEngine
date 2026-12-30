#!/usr/bin/env dotnet
#:project ../XEngine.Runtime/XEngine.Runtime.csproj
#:property AssemblyName=XEngine.Runtime.Test
#:property PublishAot=false

// Run with dotnet run --file Tools/validate_world_rendering.cs. No GPU required.
// GPU readback coverage lives in validate_webgpu_compute.cs.
using XEngine.Runtime;
using XEngine.Runtime.Backends.WebGL2;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Rendering.VirtualGeometry;
using XEngine.Runtime.RHI;
using XEngine.Vector;

CheckExpansion();
CheckIndexStaging();
CheckSelection();
CheckNeighborhood();
CheckWorkingSet();
CheckValidation();
CheckFrameLifetime();
CheckOcclusion();
CheckReflection();
CheckProperties();
CheckBrowserShaders();
Console.WriteLine("PASS: page indexing, stable scene selection, portal visibility, frame boundaries, history, shader globals and WebGL2 interfaces.");

static void Check(bool condition, string detail)
{
    if (!condition) throw new InvalidOperationException(detail);
}

static void CheckIndexStaging()
{
    using var command = Graphics.GetCommandBuffer("Test index expansion");
    using var buffer = new GraphicsBuffer(BufferType.ElementsBuffer, 16384 * sizeof(uint), sizeof(uint), null);
    var prefix = command._store.Park(new byte[] { 1, 2, 3 });
    Span<uint> payload = command.ReserveIndexUpdate(buffer, 8193);
    uint[] page = [3, 42, 65535];
    for (int i = 0; i < payload.Length; i += 3)
        VirtualGeometryBatch.ExpandCpu(page, payload.Slice(i, 3), (uint)(i / 3));
    var reference = System.Runtime.InteropServices.MemoryMarshal.Read<TransientStore.Ref>(
        command._stream.AsSpan(command._streamPos - System.Runtime.CompilerServices.Unsafe.SizeOf<TransientStore.Ref>()));
    command._store.Park(new byte[1024 * 1024]);
    Check(command._store.Read(prefix).SequenceEqual(new byte[] { 1, 2, 3 }), "Index staging overwrote prior commands.");
    var actual = command._store.Read<uint>(reference);
    Check(actual.Length == 8193 && actual[2] == 65535 && actual[^1] == ((2730u << 16) | 65535u),
        "Expansion must fill exactly the encoded byte range, including the final cluster.");
    int before = command._streamPos;
    try
    {
        command.ReserveIndexUpdate(buffer, 16385);
        throw new InvalidOperationException("Oversized index upload accepted.");
    }
    catch (ArgumentException) { }
    Check(before == command._streamPos, "Invalid update left a partial command.");
}

static void CheckReflection()
{
    var field = new VirtualGeometryOcclusion();
    for (int sign = -1; sign <= 1; sign += 2)
    {
        var eye = new Float3(0, -4, 0);
        var target = new Float3(0, 4, 80 * sign);
        var raised = new VerticalOccluder(new(-8, 20 * sign), new(8, 20 * sign), 4, 7);
        field.Build(eye, [raised], margin:.1f);
        Check(!field.IsOccluded(target, .1f), "A conventional view intersected a raised wall.");
        field.BuildReflection(eye, 2, [raised], margin:.1f);
        Check(field.IsOccluded(target, .1f), "Missed a blocker between the real eye and surface.");
        Check(!field.IsOccluded(new(0, 20, 80 * sign), .1f), "Closed the opening under a raised wall.");
        Check(field.IsOccluded(new(0, 34, 80 * sign), .1f), "Missed a wall beyond the reflection point.");
        Check(!field.IsOccluded(new(0, 48, 80 * sign), .1f), "Roof line cut off.");
        field.BuildReflection(eye, 2, [new(raised.EndXZ, raised.StartXZ, 1, 7)], margin:.1f);
        Check(field.IsOccluded(new(0, 20, 80 * sign), .1f), "Lost a blocker that touches the surface.");
        field.BuildReflection(eye, 2, [new(raised.StartXZ, raised.EndXZ, -5, 1)], margin:.1f);
        Check(!field.IsOccluded(target, .1f), "Submerged geometry blocked an above-surface ray.");
        field.BuildReflection(eye, 2, [raised], 5f, .1f);
        Check(!field.IsOccluded(target, .1f), "Far wall retained outside occluder build range.");
        field.BuildReflection(eye, 2, [raised], margin:.1f);
        field.BuildReflection(new(0, 3, 0), 2, [raised], margin:.1f);
        Check(!field.IsOccluded(target, .1f), "Stale visibility for an invalid reflected eye.");
    }
}

static void CheckOcclusion()
{
    var buffer = new VirtualGeometryOcclusion();
    var eye = new Float3(0, 2, 0);
    Check(!buffer.IsOccluded(new(0, 2, 20), 1), "An uninitialized buffer hid an object.");
    for (int side = -1; side <= 1; side += 2)
    {
        // Two jambs and a lintel. Repeat on the angular wrap seam with reversed winding.
        float z = side * 10;
        VerticalOccluder[] entrance = [
            new(new(-14, z), new(-2, z), -5, 16),
            new(new(2, z), new(14, z), -5, 16),
            new(new(-2, z), new(2, z), 5, 16),
            new(new(0, z), new(0, z), 0, 100)
        ];
        buffer.Build(eye, entrance, margin:.2f);
        Check(!buffer.IsOccluded(new(0, 2, z * 2), .6f), "Entrance has been filled.");
        Check(!buffer.IsOccluded(new(4, 2, z * 2), 1.5f), "Partial doorway coverage hid an object.");
        Check(!buffer.IsOccluded(new(7, 2, z * .85f), .7f), "A nearer object was culled.");
        Check(!buffer.IsOccluded(new(10, 40, z * 2), .5f), "Skyline was cut off.");
        Check(buffer.IsOccluded(new(11, 2, z * 2), 1f), "Opaque jamb was ignored.");
        Check(buffer.IsOccluded(new(0, 15, z * 2), .1f), "Opaque lintel was ignored.");
        buffer.Build(new(0, -20, 0), entrance, margin:.2f);
        Check(!buffer.IsOccluded(new(11, 2, z * 2), 1f), "A reflected eye inherited primary visibility.");
    }
    buffer.Build(eye, []);
    Check(!buffer.IsOccluded(new(11, 2, 20), 1f), "Empty buffer retained a stale occluder.");
}

static void CheckExpansion()
{
    foreach (int count in new[] { 1, 63, 65535, 65536, 65537, 81343, 152916 })
    {
        var (x, y) = VirtualGeometryBatch.ExpansionGrid(count);
        Check(x is >= 1 and <= 65535 && y is >= 1 and <= 65535 &&
            x * y >= count && x * (y - 1) < count, $"Invalid grid for {count} clusters.");
    }
    uint[] source = [0, 1, 65535, 42, 17, 128];
    Span<uint> result = stackalloc uint[source.Length];
    foreach (uint section in new uint[] { 0, 32768, 65534 })
    {
        VirtualGeometryBatch.ExpandCpu(source, result, section);
        for (int i = 0; i < source.Length; i++)
            Check((result[i] >> 16) == section && (result[i] & 65535) == source[i], "Page-local index mismatch.");
    }
    try
    {
        VirtualGeometryBatch.ExpandCpu(source, result, 65535);
        throw new InvalidOperationException("Reserved restart index was reachable.");
    }
    catch (ArgumentOutOfRangeException) { }
}

static void CheckSelection()
{
    Float3[] triangle = [new(0, 0, 0), new(0, 0, 1), new(1, 0, 0)];
    uint[] indices = [0, 1, 2];
    using var a = new SurfaceCacheRayScene();
    using var b = new SurfaceCacheRayScene();
    static void Place(SurfaceCacheRayScene scene, int id, Float3[] triangle, uint[] indices)
    {
        var offset = new Float3(id % 6, id == 0 ? 6 : 0, id / 6);
        scene.AddOrUpdateInstance(id, triangle, indices, Float4x4.CreateTranslation(offset), Float3.One);
    }
    for (int id = 0; id < 36; id++)
    {
        Place(a, id, triangle, indices);
        Place(b, 35 - id, triangle, indices);
    }
    a.EnsureTlasBuilt();
    b.EnsureTlasBuilt();
    var picker = new SurfaceCacheSeedSelector();
    int[] Selection(SurfaceCacheRayScene scene, Float3 eye, float radius)
    {
        var selected = picker.Select(scene, eye, radius, 12);
        int[] ids = new int[selected.Length];
        for (int i = 0; i < ids.Length; i++)
            ids[i] = scene.TlasInstances[selected[i]].Id;
        return ids;
    }
    var local = Selection(a, Float3.Zero, 5);
    Check(local.Length == 12 && new HashSet<int>(local).Count == 12, "Selection count or uniqueness.");
    Check(Array.IndexOf(local, 0) < 0, "An outside mesh displaced a local mesh.");
    Check(local.AsSpan().SequenceEqual(Selection(b, Float3.Zero, 5)), "Seed order changed with insertion order.");
    var airborne = Selection(a, new Float3(0, 7, 0), 4);
    Check(airborne.Length == 12, "One high roof starved the neighborhood.");
    Check(Selection(a, new Float3(0, 200, 0), 4).Length == 12, "Missing distant fallback.");
    Check(picker.Select(a, Float3.Zero, 1, 0).IsEmpty, "Zero budget seeded a patch.");
}

static void CheckNeighborhood()
{
    using var scene = new SurfaceCacheRayScene();
    Float3[] vertices = [new(0, 0, 0), new(0, 0, 1), new(1, 0, 0)];
    uint[] indices = [0, 1, 2];
    for (int k = 0; k < 4096; k++)
    {
        var pos = new Float3(k % 64 - 32, k % 13, k / 64 - 32);
        scene.AddOrUpdateInstance(k, vertices, indices, Float4x4.CreateTranslation(pos), Float3.One);
    }
    scene.EnsureTlasBuilt();
    var picker = new SurfaceCacheSeedSelector();
    const float radius = 26;
    var candidates = new List<(float Score, int Index)>();
    for (int j = 0; j < 16; j++)
    {
        int capacity = 32 + 17 * j;
        var eye = new Float3(-26 + 3.7f * j, j, 20 - j * 2);
        candidates.Clear();
        for (int i = 0; i < scene.TlasInstances.Length; i++)
        {
            var instance = scene.TlasInstances[i];
            float dx = Math.Max(Math.Max(instance.WorldMin.X - eye.X, eye.X - instance.WorldMax.X), 0f);
            float dy = Math.Max(Math.Max(instance.WorldMin.Y - eye.Y, eye.Y - instance.WorldMax.Y), 0f);
            float dz = Math.Max(Math.Max(instance.WorldMin.Z - eye.Z, eye.Z - instance.WorldMax.Z), 0f);
            float d = dx * dx + dy * dy + dz * dz;
            if (d > radius * radius) continue;
            float score = SurfaceCacheSeedSelector.Priority(instance.Id, d, radius * radius,
                Float3.DistanceSquared(instance.WorldMin, instance.WorldMax));
            candidates.Add((score, i));
        }
        candidates.Sort(static (x, y) => y.Score.CompareTo(x.Score));
        var actual = picker.Select(scene, eye, radius, capacity);
        Check(actual.Length == capacity && candidates.Count >= capacity, "Unexpected selection length.");
        for (int i = 0; i < actual.Length; i++)
            Check(actual[i] == candidates[i].Index, $"A pruned subtree changed selection at {j}/{i}.");
    }

    var settings = new SurfaceCacheSettings(true, GiTraceMode.Software, GiQuality.Low, 1, radius, 1, 16, 2, true);
    using var gi = new SurfaceCacheGiContext(settings, scene);
    gi.BeginFrame(Float3.Zero, Float3.UnitZ);
    var next = new Float3(21, 9, 26);
    gi.PrefetchNeighborhood(next);
    Check(gi.Patches.Count == 0, "Prefetch changed visible lighting.");
    gi.BeginFrame(next, Float3.UnitZ);
    var selected = gi.SelectNeighborhood(next).ToArray();
    Check(selected.AsSpan().SequenceEqual(picker.Select(scene, next, radius, 16)), "Prefetch disagreed with a cold selection.");
    gi.PrefetchNeighborhood(next);
    foreach (int i in selected)
        scene.AddOrUpdateInstance(scene.TlasInstances[i].Id, vertices, indices,
            Float4x4.CreateTranslation(new Float3(500, 1000, 0)), Float3.One);
    scene.EnsureTlasBuilt();
    Check(gi.SelectNeighborhood(next).SequenceEqual(picker.Select(scene, next, radius, 16)), "Prefetch ignored a scene edit.");
}

static void CheckWorkingSet()
{
    var cache = new SurfaceCachePatchCache(4);
    static SurfaceCachePatchKey Key(int id) => new(id, 0, 0, 0, Float3.UnitY);
    for (int i = 0; i < 4; i++)
    {
        var k = Key(i);
        ref var patch = ref cache.GetOrAdd(in k, Float3.Zero, Float3.UnitY, out _);
        patch.Confidence = 1;
    }
    uint layout = cache.LayoutVersion, mutation = cache.MutationVersion;
    cache.MarkLightingUpdated();
    Check(layout == cache.LayoutVersion && mutation != cache.MutationVersion, "Lighting invalidated the gather grid.");
    cache.BeginWorkingSet();
    for (int i = 2; i < 6; i++) cache.Retain(Key(i));
    cache.EndWorkingSet();
    for (int i = 2; i < 6; i++) cache.GetOrAdd(Key(i), Float3.Zero, Float3.UnitY, out _);
    Check(layout != cache.LayoutVersion && cache.Count == 4, "Neighborhood failed to replace outgoing surfaces.");
    for (int i = 2; i < 6; i++)
        Check(cache.TryGet(Key(i), out var p) && p.Confidence == (i < 4 ? 1 : 0), "Retained or incoming patch was lost.");
}

static void CheckValidation()
{
    using var scene = new SurfaceCacheRayScene();
    Float3[] vertices = [Float3.Zero, Float3.UnitZ, Float3.UnitX];
    uint[] indices = [0, 1, 2];
    var settings = new SurfaceCacheSettings(true, GiTraceMode.Software, GiQuality.Low, 1, 26, 1, 16, 2, true);
    using var gi = new SurfaceCacheGiContext(settings, scene);
    void Create() => scene.AddOrUpdateInstance(2, vertices, indices, Float4x4.Identity, Float3.One);
    SurfaceCachePatchKey Seed()
    {
        Check(scene.TryGetGeometryVersion(2, out uint version), "Missing test geometry.");
        var key = new SurfaceCachePatchKey(2, 0, 0, 0, Float3.UnitY, version);
        gi.RequestPatch(key, Float3.Zero, Float3.UnitY, out bool added).Confidence = 1;
        Check(added && gi.InvalidateStaleGeometry() == 0, "Fresh patch rejected.");
        return key;
    }
    Create();
    var initial = Seed();
    gi.Patches.MarkLightingUpdated();
    for (int i = 0; i < 100; i++)
        Check(gi.InvalidateStaleGeometry() == 0 && gi.Patches.Count == 1, "Stable scene invalidated.");
    scene.RemoveInstance(2);
    Create();
    Check(gi.InvalidateStaleGeometry() == 1, "Recycled instance id retained old lighting.");
    Seed();
    gi.RequestPatch(initial, Float3.Zero, Float3.UnitY, out _);
    Check(gi.InvalidateStaleGeometry() == 1 && gi.Patches.Count == 1, "Layout change skipped validation.");
    scene.UpdateInstanceMaterial(2, Float3.UnitX, Float3.One, false);
    Check(gi.InvalidateStaleGeometry() == 1, "Material update retained old lighting.");
    Seed();
    scene.UpdateInstanceTransform(2, Float4x4.CreateTranslation(Float3.UnitY));
    Check(gi.InvalidateStaleGeometry() == 1, "Moved geometry retained old lighting.");
    Seed();
    scene.RemoveInstance(2);
    Check(gi.InvalidateStaleGeometry() == 1 && gi.Patches.Count == 0, "Missing geometry retained.");
}

static void CheckFrameLifetime()
{
    var properties = new PropertyState();
    properties.SetFloat("_FastResolve", 1);
    var uniforms = MaterialUniformPacking.PackTAA(properties, null);
    Check(System.Runtime.CompilerServices.Unsafe.SizeOf<TAAUniformsData>() == 48 &&
        System.Runtime.InteropServices.Marshal.OffsetOf<TAAUniformsData>("_FastResolve").ToInt32() == 32 &&
        uniforms._FastResolve == 1f, "TAAResolvePS uniform layout.");
    long start = RenderStats.FrameIndex;
    for (int i = 1; i <= 4; i++)
    {
        if (i != 2) RenderStats.AdvanceFrameIndex();
        RenderStats.BeginFrame();
        Check(RenderStats.FrameIndex == start + i, "One frame advanced the material snapshot index twice.");
        RenderStats.EndFrame();
    }
    Check(TAAEffect.HistoryWeight(0.95f, 0) == 0f && TAAEffect.HistoryWeight(0.95f, 1) == 0.5f &&
        TAAEffect.HistoryWeight(0.95f, 3) == 0.75f && TAAEffect.HistoryWeight(0.95f, 100) == 0.95f,
        "History weights after a cut.");
}

static void CheckProperties()
{
    var table = new GlobalPropertyTable<Float4x4>();
    static void Consistent(Float4x4 m) => Check(m.c0.X == m.c1.Y && m.c1.Y == m.c2.Z && m.c2.Z == m.c3.W,
        "Torn global shader matrix.");
    Parallel.For(0, 6, worker =>
    {
        for (int i = 0; i < 20000; i++)
        {
            if ((worker & 1) == 0)
            {
                if (i % 13 == 0) table.Clear();
                table["vp"] = new Float4x4(worker * 20000 + i);
            }
            else
            {
                if (table.TryGetValue("vp", out var m)) Consistent(m);
                foreach (var entry in table) Consistent(entry.Value);
            }
        }
    });
    table["vp"] = Float4x4.Identity;
    Check(table.TryRemove("vp", out _) && table.IsEmpty, "Property clear/remove.");
}

static void CheckBrowserShaders()
{
    const string vs = """
        #version 300 es
        layout(location = 0) in vec4 vPos;
        layout(location = 3) flat out vec3 entryPointParam_main_tint_0;
        void main() { entryPointParam_main_tint_0 = vPos.xyz; gl_Position = vPos; }
        """;
    const string ps = """
        #version 300 es
        layout(location = 3) flat in vec3 fragment_tint_0;
        layout(location = 0) out vec4 entryPointParam_main_color_0;
        layout(binding=1) uniform texture2D atlas;
        layout(binding=2) uniform sampler atlasSampler;
        void main() {
            entryPointParam_main_color_0 = texture(sampler2D(atlas, atlasSampler), fragment_tint_0.xy);
        }
        """;
    string vert = WebGL2Glsl.Prepare(vs, WebGL2GlslStage.Vertex, WebGL2GlslHost.Browser);
    string frag = WebGL2Glsl.Prepare(ps, WebGL2GlslStage.Fragment, WebGL2GlslHost.Browser);
    Check(vert.Contains("flat out vec3 xvarying_3") && frag.Contains("flat in vec3 xvarying_3") &&
        !frag.Contains("location = 3") && !vert.Contains("location = 3"), $"Broken varying link.\n{vert}\n{frag}");
    Check(frag.Contains("uniform sampler2D atlas;") && !frag.Contains("atlasSampler") &&
        frag.Contains("texture(atlas,"), $"Separate sampler lowering.\n{frag}");
    foreach (var backend in new[] { GraphicsBackend.WebGPU, GraphicsBackend.WebGL2 })
    {
        Check(StandardRenderPipeline.NeedsCanvasSrgbEncoding(backend, false, false) &&
            !StandardRenderPipeline.NeedsCanvasSrgbEncoding(backend, false, true) &&
            !StandardRenderPipeline.NeedsCanvasSrgbEncoding(backend, true, false), "Canvas transfer function.");
    }
    Check(!StandardRenderPipeline.NeedsCanvasSrgbEncoding(GraphicsBackend.Vulkan, false, false),
        "Native presentation acquired an extra conversion.");
}
