#!/usr/bin/env dotnet
#:project ../XEngine.Runtime/XEngine.Runtime.csproj
#:property AssemblyName=XEngine.Runtime.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_world_render.cs
// No GPU required. Exercise real baking, view selection, CPU BVH and GI cache behavior.
// Add -- Vulkan or -- WebGPU to compare GPU outputs. Optional .bytes arguments exercise
// a simple float32 position/normal/UV stream and 32-bit triangle list.
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Rendering.VirtualGeometry;
using XEngine.Runtime.Rendering.RayTracing;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Vector;
using System.Runtime.InteropServices;
using XEngine.Runtime.Backends.Vulkan;
using XEngine.Runtime.Backends.WebGPU;
using XEngine.Runtime.VirtualGeometry;
using XEngine.Runtime.VirtualGeometry.Generation;

static void Check(bool condition, string scenario)
{
    if (!condition) throw new InvalidOperationException(scenario);
}

// Replacing a runtime mesh must bypass stale bounds even if the renderer
// was culled and never rebuilt its dynamic proxies in the previous frame.
using (var streaming = new Scene())
using (var before = Mesh.CreateSphere(1, 6, 8))
using (var after = Mesh.CreateSphere(3, 6, 8))
using (var paint = new Material())
{
    var chunk = new GameObject("Streamed geometry");
    streaming.Add(chunk);
    var mr = chunk.AddComponent<MeshRenderer>();
    mr.Mesh = before;
    mr.Materials.Add(paint);
    var collected = new List<IRenderable>();
    mr.OnRenderCollect(null!, collected, []);
    Check(mr.TryGetRenderBounds(out _), "Missing cached bounds.");
    mr.Mesh = after;
    Check(!mr.TryGetRenderBounds(out _), "Reused bounds across runtime mesh replacement.");
    before.Dispose();
    Check(!mr.TryGetRenderBounds(out _), "Consulted disposed bounds.");
    collected.Clear();
    mr.OnRenderCollect(null!, collected, []);
    SurfaceCacheGeometrySynchronizer.SetRigidProxy(after, []);
    Check(SurfaceCacheGeometrySynchronizer.Sync(streaming, collected) == 0, "Empty proxy leaked.");
    SurfaceCacheGeometrySynchronizer.SetRigidProxy(after, after.Indices.AsSpan(0, 3));
    Check(SurfaceCacheGeometrySynchronizer.Sync(streaming, collected) == 1, "Rigid proxy missing.");
    Console.WriteLine("Streamed bounds and rigid GI proxy checks passed.");
}

// Automatic scene synchronization must coalesce streamed geometry changes while preserving
// the first usable ray scene. A mesh-only swap may not change scene structure or transforms.
using (var district = new Scene())
using (var wall = Mesh.CreateSphere(1, 6, 8))
using (var trim = Mesh.CreateSphere(2, 6, 8))
using (var finish = new Material())
{
    var view = new GameObject("GI camera");
    district.Add(view);
    var camera = view.AddComponent<Camera>();
    camera.ProjectionMatrix = Float4x4.Identity;
    district.Enable();
    int CollectGi() => SurfaceCacheGeometrySynchronizer.SyncSceneIfNeeded(district, camera, [], []);
    SurfaceCacheGeometrySynchronizer.DeferUpdates(null!, true);
    SurfaceCacheGeometrySynchronizer.DeferUpdates(district, true);
    Check(CollectGi() == 0, "An empty scene acquired geometry.");
    var facade = new GameObject("Facade");
    district.Add(facade);
    var rigid = facade.AddComponent<MeshRenderer>();
    rigid.Materials.Add(finish);
    rigid.Mesh = wall;
    Check(CollectGi() == 1, "Deferral blocked the initial ray scene.");
    rigid.Enabled = false;
    Check(CollectGi() == 1, "A partial batch replaced cached ray geometry.");
    rigid.Enabled = true;
    SurfaceCacheGeometrySynchronizer.SetRigidProxy(trim, []);
    rigid.Mesh = trim;
    SurfaceCacheGeometrySynchronizer.DeferUpdates(district, false);
    Check(CollectGi() == 0, "Resuming did not force a mesh-only refresh.");
    rigid.Mesh = wall;
    Check(CollectGi() == 1, "Automatic collection did not resume.");
    facade.Dispose();
    district.Flush(); // The per-frame flush removes disposed roots from the scene registry.
    Check(CollectGi() == 0, "Resuming left stale ray geometry.");
    Console.WriteLine("Deferred GI scene synchronization passed.");
}

using var scene = new Scene();
using var mesh = Mesh.CreateSphere(1f, 28, 36);
using var material = new Material();
var go = new GameObject("Virtual rock");
var renderer = go.AddComponent<VirtualGeometryRenderer>();
scene.Add(go);
renderer.SetRuntimeMesh(mesh);
using var data = renderer.Data!;
Check(data.HasRenderableHierarchy && data.Levels.Length > 1, "Expected a simplified hierarchy.");
// During reimport the inspector can outlive the previous mesh feature.
// An empty or retired hierarchy must not be probed for its first cluster.
using (var temp = new GameObject("Reimported model"))
{
    var test = temp.AddComponent<VirtualGeometryRenderer>();
    using var empty = new VirtualGeometryData();
    Check(!empty.HasRenderableHierarchy, "An empty feature reported renderable clusters.");
    bool rejected = false;
    try { test.SetRuntimeData(empty); }
    catch (ArgumentException) { rejected = true; }
    Check(rejected, "Accepted an empty hierarchy.");
    var retired = VirtualGeometryBaker.Generate(mesh, VirtualGeometryBakeOptions.Default);
    test.SetRuntimeData(retired);
    Check(test.ResolveData(), "Could not bind the initial hierarchy.");
    retired.Dispose();
    Check(!retired.HasRenderableHierarchy && !test.ResolveData() && test.Data == null &&
        !test.HasCpuSelection, "Reimport kept a retired hierarchy or selection.");
    test.SetRuntimeData(data);
    Check(test.ResolveData() && ReferenceEquals(test.Data, data), "Replacement feature failed to bind.");
}
var proxy = data.RayProxy(0)!;
Check(proxy.Indices.Length > 0 && proxy.Indices.Length < mesh.Indices.Length, "Expected a reduced proxy.");
Check(ReferenceEquals(proxy, data.RayProxy(0)), "A stable BLAS key requires reusing the same proxy.");
foreach (uint index in proxy.Indices) Check(index < proxy.Vertices.Length, "Proxy has invalid local indices.");
var renderable = new VirtualGeometryRenderable(renderer, 0);
renderable.Update(material, Float4x4.Identity, 0, false, 0, uint.MaxValue);
Check(SurfaceCacheGeometrySynchronizer.Sync(scene, [renderable]) == 1, "Missing VG in Surface Cache.");
var rays = scene.GetOrCreateSurfaceCacheRayScene();
Check(rays.TryTrace(new SurfaceCacheRay(new Float3(0.11f,0.12f,-3), Float3.UnitZ), out var hit)
    && hit.Distance is > 1.8f and < 2.4f, "Visibility-independent ray proxy failed.");
Check(SurfaceCacheGeometrySynchronizer.Sync(scene, []) == 0 && rays.InstanceCount == 0,
    "Unloaded VG left a stale occluder.");
Check(!VirtualGeometryGpuCulling.SupportsIndirectSelection(GraphicsBackend.Metal)
    && !VirtualGeometryGpuCulling.SupportsIndirectSelection(GraphicsBackend.WebGL2)
    && VirtualGeometryGpuCulling.SupportsIndirectSelection(GraphicsBackend.Vulkan)
    && VirtualGeometryGpuCulling.SupportsIndirectSelection(GraphicsBackend.WebGPU), "Incorrect VG capability gate.");

var staging = new uint[data.Indices.Length];
var visible = new List<int>();
var ranges = new VgSubMeshRange[2];
int Select(float distance, float scale, bool ortho = false, bool flip = false, float error = 1f)
{
    var viewer = new ViewerData(-Float3.UnitZ * distance, Float3.UnitZ, Float3.UnitX, Float3.UnitY) { PixelHeight = 1080 };
    viewer.ProjectionMatrix = Float4x4.Identity;
    viewer.ProjectionMatrix[3, 3] = ortho ? 1f : 0f;
    viewer.ProjectionMatrix[1, 1] = flip ? -1f : 1f;
    return VirtualGeometrySelector.Select(data, Float4x4.Identity, scale, viewer, error,
        staging, visible, ranges, 1);
}
int close = Select(3f, 1f), distant = Select(500f, 1f);
Check(close > distant && distant > 0, "LOD failed to simplify with distance.");
Check(Select(3f, 1f, flip:true) == close, "Projection Y flip changed selection.");
Check(Select(3f, 1f, ortho:true) == Select(500f, 1f, ortho:true), "Orthographic detail drifted.");
Check(Select(20f, 10f) >= Select(20f, 1f), "Larger instances received fewer triangles.");
Check(Select(-100f, 1f) == 0, "Clusters behind the camera were drawn.");
var layout = VirtualGeometrySystem.DescribeResources(data);
var paged = new VirtualGeometryPageCache(data, 4, layout.Layout.Size);
var indexPages = new uint[paged.IndexCapacity];
var nearViewer = new ViewerData(-Float3.UnitZ * 3f, Float3.UnitZ, Float3.UnitX, Float3.UnitY) { PixelHeight = 1080 };
nearViewer.ProjectionMatrix = Float4x4.Identity;
nearViewer.ProjectionMatrix[3,3] = 0f;
int limited = paged.Select(data, Float4x4.Identity, 1f, nearViewer, 1f, indexPages, visible, ranges);
Check(visible.Count is > 0 and <= 4 && limited > 0 && limited < close, "Page budget did not adapt the hierarchy cut.");
Check(paged.PendingUploads == visible.Count, "Cold page faults missing.");
for (int i=0; i<limited; i++) Check(indexPages[i] < paged.VertexCapacity, "Physical page remap overflow.");
int packed = 0;
foreach (int clusterIndex in visible)
{
    var c = data.Clusters[clusterIndex];
    int offset = (int)indexPages[packed] - (int)data.Indices[c.IndexStart];
    for (int i = 0; i < c.IndexCount; i++)
        Check(indexPages[packed++] == (int)data.Indices[c.IndexStart + i] + offset, "Bad cluster-local remap.");
}
Check(paged.Select(data, Float4x4.Identity, 1f, nearViewer, 1f, indexPages, visible, ranges) == limited
    && paged.PendingUploads == 0, "Stationary camera re-uploaded pages.");
Console.WriteLine($"Streaming {paged.Capacity} slots, {paged.VertexCapacity}/{layout.VertexCount} vertices, {limited / 3} triangles.");
// Two equal roots have two children each. There is only one spare
// slot. Global threshold doubling can only keep both roots or overflow.
// The local selector must refine one side, keep it through small reversals
// and move the spare slot to the other side when the error changes enough.
static void CheckLocalBudget(ViewerData view)
{
    using var pair = new VirtualGeometryData
    {
        SubMeshCount = 1, Indices = [0, 1, 2], Clusters = new VirtualGeometryCluster[6],
        Groups = [
            new() { ClusterStart = 0, ClusterCount = 2, ParentCluster = 4, ParentClusterCount = 1 },
            new() { ClusterStart = 2, ClusterCount = 2, ParentCluster = 5, ParentClusterCount = 1 }
        ]
    };
    for (int i = 0; i < 6; i++)
    {
        var center = new Float3(i is 0 or 1 or 4 ? -1 : 1, 0, 4);
        var radius = new Float3(.01f, .01f, .01f);
        pair.Clusters[i] = new VirtualGeometryCluster
        {
            Bounds = new AABB(center - radius, center + radius),
            VertexCount = 3, IndexCount = 3, Error = i >= 4 ? .012f : 0,
            ChildGroupsCount = i >= 4 ? 1 : 0, ChildGroupsStart = i >= 4 ? i - 4 : 0
        };
    }
    var pages = new VirtualGeometryPageCache(pair, 3, 12);
    var staging = new uint[pages.IndexCapacity];
    var visible = new List<int>();
    var ranges = new VgSubMeshRange[1];
    void Expect(float x, bool left)
    {
        view.Position = new Float3(x, 0, 0);
        int used = pages.Select(pair, Float4x4.Identity, 1, view, 1, staging, visible, ranges);
        visible.Sort();
        Check(used == 9 && (left ? visible.SequenceEqual([0, 1, 5]) : visible.SequenceEqual([2, 3, 4])),
            $"Budgeted selection lost coverage at {x} ({string.Join(',', visible)})");
    }
    Expect(0, true);
    for (int i = 0; i < 60; i++)
    {
        Expect(i % 2 == 0 ? -.1f : .1f, true);
        Check(pages.PendingUploads == 0, "A small change in projected error caused slot churn");
    }
    Expect(-2.8f, false);
    Expect(0, false);
    Expect(2.8f, true);
    // At x=2.8 the left root exceeds two pixels only after accounting for
    // perspective stretch. A depth-only estimate accepts both coarse roots.
    VirtualGeometrySelector.SelectVisible(pair, Float4x4.Identity, 1, view, 2, visible);
    visible.Sort();
    Check(visible.SequenceEqual([0, 1, 5]), "Oblique view understated projected error");
}
CheckLocalBudget(nearViewer);

static void CheckHierarchy(VirtualGeometryData data, int limit)
{
    Check(data.Levels[0].TriangleCount == data.SourceTriangleCount, "Source triangles missing.");
    var children = new bool[data.Clusters.Length];
    for (int l = 0; l < data.Levels.Length; l++)
    {
        var level = data.Levels[l];
        if (l > 0)
            Check(level.ClusterCount <= data.Levels[l - 1].ClusterCount, "Too many parents.");
        int triangles = 0;
        for (int i = level.ClusterStart; i < level.ClusterStart + level.ClusterCount; i++)
        {
            var c = data.Clusters[i];
            Check(c.IndexCount > 0 && c.IndexCount % 3 == 0 && c.IndexCount <= 3 * limit, "Cluster capacity.");
            triangles += c.IndexCount / 3;
            for (int j = c.IndexStart; j < c.IndexStart + c.IndexCount; j++)
                Check(data.Indices[j] >= c.VertexStart && data.Indices[j] < c.VertexStart + c.VertexCount,
                    "Triangle references a foreign cluster.");
            if (l == 0) continue;
            Check(c.ChildGroupsCount == 1, "Coarse cluster missing its group.");
            var group = data.Groups[c.ChildGroupsStart];
            var finer = data.Levels[l - 1];
            Check(group.ParentCluster == i && group.ClusterCount > 0 && group.ClusterStart >= finer.ClusterStart
                && group.ClusterStart + group.ClusterCount <= finer.ClusterStart + finer.ClusterCount, "Invalid child range.");
            for (int j = group.ClusterStart; j < group.ClusterStart + group.ClusterCount; j++)
            {
                Check(!children[j] && data.Clusters[j].SubMesh == c.SubMesh, "Duplicate or cross-material child.");
                children[j] = true;
            }
        }
        Check(triangles == level.TriangleCount, "Incomplete level.");
    }
    int roots = 0;
    for (int i = 0; i < children.Length; i++) if (!children[i]) roots++;
    Check(roots == data.Hierarchy.Roots.Length, "Lost a root during hierarchy construction.");
}

// Two material slots with disjoint triangle islands. Connected clustering is
// still available outside the whole-submesh hierarchy path.
static void CheckIslands()
{
    const int count = 257;
    var positions = new Float3[count * 3];
    var indices = new uint[positions.Length];
    for (int i = 0; i < count; i++)
    {
        positions[i * 3] = new Float3(i, 0, 0);
        positions[i * 3 + 1] = new Float3(i, 1, 0);
        positions[i * 3 + 2] = new Float3(i, 0, 1);
    }
    for (int i = 0; i < indices.Length; i++) indices[i] = (uint)i;
    Check(MeshClusterizer.Clusterize(positions, indices).Count == count, "Standalone connectivity changed.");
    using var mesh = new Mesh { IndexFormat = IndexFormat.UInt32, Vertices = positions, Indices = indices };
    mesh.SetSubMesh(0, new SubMeshDescriptor(0, 129 * 3));
    mesh.SetSubMesh(1, new SubMeshDescriptor(129 * 3, 128 * 3));
    mesh.RecalculateBounds();
    using var baked = VirtualGeometryBaker.Generate(mesh, VirtualGeometryBakeOptions.Default);
    CheckHierarchy(baked, 128);
    Check(baked.Levels[0].ClusterCount == 3, "Islands were not packed within their material.");
    var seen = new bool[count];
    foreach (var cluster in baked.Clusters)
    {
        for (int j = cluster.IndexStart; j < cluster.IndexStart + cluster.IndexCount; j += 3)
        {
            int id = (int)baked.Positions[baked.Indices[j]].X;
            Check(!seen[id] && cluster.SubMesh == (id < 129 ? 0 : 1), "Duplicated or misplaced island.");
            seen[id] = true;
        }
    }
    Check(Array.TrueForAll(seen, x => x), "Lost an island.");
}

CheckIslands();

static float PyramidError(float size)
{
    Float3[] points = [new(-1,0,-1), new(1,0,-1), new(1,0,1), new(-1,0,1), new(0,.2f,0)];
    for (int i = 0; i < points.Length; ++i) points[i] *= size;
    var simplified = MeshSimplifier.Simplify(points, [0,1,4, 1,2,4, 2,3,4, 3,0,4], 2);
    Check(simplified.Triangles.Length == 6, "Pyramid collapse failed.");
    float maximum = 0;
    foreach (float error in simplified.VertexErrors) maximum = Math.Max(maximum, error);
    return maximum;
}
float unitError = PyramidError(1);
Check(unitError > 0 && Math.Abs(PyramidError(8) / unitError - 8) < .001f, "Error must scale linearly with the model.");

// Every parent must have the directed perimeter of its own children. This
// catches cracks and overlap at a mixed cut even if every level in isolation
// emits the right number of triangles.
static int CheckBorders(VirtualGeometryData data)
{
    var positions = new Dictionary<Float3, int>();
    var edges = new Dictionary<(int, int), int>();
    int Index(uint vertex)
    {
        var p = data.Positions[vertex];
        if (!positions.TryGetValue(p, out int index)) positions.Add(p, index = positions.Count);
        return index;
    }
    void Edge(int a, int b, int delta)
    {
        var key = a < b ? (a,b) : (b,a);
        int count = (edges.TryGetValue(key, out int previous) ? previous : 0) + (a < b ? delta : -delta);
        if (count == 0) edges.Remove(key);
        else edges[key] = count;
    }
    void Boundary(int index, int sign)
    {
        var cluster = data.Clusters[index];
        for (int i = cluster.IndexStart; i < cluster.IndexStart + cluster.IndexCount; i += 3)
        {
            int a = Index(data.Indices[i]), b = Index(data.Indices[i+1]), c = Index(data.Indices[i+2]);
            Edge(a,b,sign); Edge(b,c,sign); Edge(c,a,sign);
        }
    }
    int mismatches = 0;
    foreach (var group in data.Groups)
    {
        edges.Clear();
        Boundary(group.ParentCluster, 1);
        for (int i = 0; i < group.ClusterCount; i++)
            Boundary(group.ClusterStart + i, -1);
        if (edges.Count != 0) mismatches++;
    }
    return mismatches;
}

static Mesh ContourGrid(int n, bool ripple)
{
    var verts = new Float3[(n+1)*(n+1)];
    var chart = new Float2[verts.Length];
    var tris = new uint[6*n*n];
    int t = 0;
    for (int x = 0; x <= n; x++)
    for (int y = 0; y <= n; y++)
    {
        int i=x*(n+1)+y;
        float h = ripple ? MathF.Sin(.23f*x+.12f*y) * MathF.Cos(.16f*y) : 0f;
        verts[i]=new(x,h,y);
        chart[i]=new((float)x/n,(float)y/n);
        if (x == n || y == n) continue;
        uint a = (uint)i, b = (uint)(i+n+1);
        tris[t++]=a; tris[t++]=a+1; tris[t++]=b;
        tris[t++]=a+1; tris[t++]=b+1; tris[t++]=b;
    }
    var mesh=new Mesh { IndexFormat=IndexFormat.UInt32, Vertices=verts, Indices=tris, UV=chart };
    mesh.SetSubMesh(0, new SubMeshDescriptor(0, t/2));
    mesh.SetSubMesh(1, new SubMeshDescriptor(t/2, t/2));
    mesh.RecalculateBounds();
    return mesh;
}

static void CheckSourceSamples()
{
    const int n = 52;
    using var scan = ContourGrid(n, true);
    var config = VirtualGeometryBakeOptions.Default;
    using var baked = VirtualGeometryBaker.Generate(scan, config);
    var source = scan.Vertices;
    for (int i = 0; i < baked.Positions.Length; ++i)
    {
        var pos = baked.Positions[i];
        var uv = baked.UV![i];
        int origin = (int)MathF.Round(uv.X * n) * (n + 1) + (int)MathF.Round(uv.Y * n);
        Check(Float3.LengthSquared(source[origin] - pos) == 0, "A reduced vertex moved away from its chart sample.");
    }
    Check(baked.Levels[^1].TriangleCount * 2 < baked.SourceTriangleCount, "Retaining attributes disabled reduction.");
    float basisError = 0;
    foreach (string mode in new[] { "plain", "uv", "uv2", "normal", "tangent", "color", "tiled", "singular" })
    {
        using var mesh = ContourGrid(n, false);
        int len = mesh.Vertices.Length;
        var uv = (Float2[])mesh.UV.Clone();
        var normals = new Float3[len];
        var tangents = new Float4[len];
        var colors = new Color[len];
        for (int i = 0; i < len; ++i)
        {
            float wave = (i & 1) == 0 ? 0f : .32f;
            if (mode == "singular") uv[i].X = 0;
            uv[i].Y += wave / n;
            if (mode == "tiled") uv[i] *= 8;
            normals[i] = Float3.Normalize(new Float3(wave, 1, 0));
            tangents[i] = new Float4(1, 0, wave, 1);
            colors[i] = new Color(wave, 1, 1, 1);
        }
        if (mode is "uv" or "tiled" or "singular") mesh.UV = uv;
        if (mode == "uv2") mesh.UV2 = uv;
        if (mode == "normal") mesh.Normals = normals;
        if (mode == "tangent") mesh.Tangents = tangents;
        if (mode == "color") mesh.Colors = colors;
        using var data = VirtualGeometryBaker.Generate(mesh, config);
        float max = 0;
        foreach (var cluster in data.Clusters) max = Math.Max(max, cluster.Error);
        Check(data.Levels.Length > 1 && CheckBorders(data) == 0, $"Unexpected contour damage on {mode}.");
        Check(float.IsFinite(max), $"Invalid {mode} error.");
        if (mode == "plain") Check(max < .001f, "Affine charts should simplify freely.");
        else Check(max > .01f, $"Ignored a non-affine {mode} signal on a flat patch.");
        if (mode == "uv") basisError = max;
        if (mode == "tiled") Check(Math.Abs(max - basisError) < .0001f, "Changing UV units changed chart drift.");
    }
}
CheckSourceSamples();
Console.WriteLine("PASS retained positions, affine charts, UV/UV2 drift, normals, tangents, colors, singular and tiled charts.");

foreach (string shape in new[] { "sheet", "ripple", "sphere", "fine", "dense" })
{
    var config = VirtualGeometryBakeOptions.Default;
    config.ClusterTriangles = shape == "fine" ? 48 : 128;
    using var surface = shape == "sphere" ? Mesh.CreateSphere(1f, 28, 36)
        : ContourGrid(shape == "dense" ? 124 : 52, shape != "sheet");
    using var hierarchy = VirtualGeometryBaker.Generate(surface, config);
    CheckHierarchy(hierarchy, config.ClusterTriangles);
    Check(hierarchy.Levels.Length > 1 && CheckBorders(hierarchy) == 0, $"Changed a refinement contour on {shape}.");
    Check(hierarchy.Levels[^1].TriangleCount * 2 < hierarchy.SourceTriangleCount, $"Insufficient reduction on {shape}.");
}
// One material ends on the finest level while its sibling continues to simplify.
using var split = Mesh.CreateSphere(1f, 28, 36);
split.SetSubMesh(0, new SubMeshDescriptor(0, 30));
split.SetSubMesh(1, new SubMeshDescriptor(30, split.Indices.Length - 30));
using var splitData = XEngine.Runtime.VirtualGeometry.Generation.VirtualGeometryBaker.Generate(split,
    XEngine.Runtime.VirtualGeometry.Generation.VirtualGeometryBakeOptions.Default);
CheckHierarchy(splitData, VirtualGeometryBakeOptions.Default.ClusterTriangles);
Check(splitData.Levels.Length > 1 && splitData.RayProxy(0)?.Indices.Length == 30,
    "Small submesh was lost while baking a multi-level proxy.");
VirtualGeometrySelector.Select(splitData, Float4x4.Identity, 1f, nearViewer, float.PositiveInfinity,
    new uint[splitData.Indices.Length], visible, ranges, 2);
Check(ranges[0].Count == 30 && ranges[1].Count > 0, "Shallow roots disappeared from a multi-level cut.");
var first = new SurfaceCachePatchKey(1,0,0,0,Float3.UnitY);
var second = new SurfaceCachePatchKey(2,0,0,0,Float3.UnitY);
var settings = SurfaceCacheSettings.FromScene(new Scene.GiParams
    { Enable = true, Method = GiMethod.SurfaceCache, CacheSize = 32, CacheUpdatesPerFrame = 17 });
using var gi = new SurfaceCacheGiContext(in settings, rays);
gi.BeginFrame(Float3.Zero, Float3.UnitZ);
uint revision = gi.NeighborhoodRevision;
gi.Patches.BeginWorkingSet();
gi.RequestPatch(first, Float3.Zero, Float3.UnitY, out _).Confidence = 0.75f;
gi.RequestPatch(second, Float3.UnitY, Float3.UnitY, out _);
gi.Patches.EndWorkingSet();
for (int i=1; i<=5; i++) gi.BeginFrame(Float3.UnitZ * i, Float3.UnitZ);
Check(gi.NeighborhoodRevision != revision && gi.Patches.Count == 2, "Smooth travel did not retain history and refresh the working set.");
gi.Patches.BeginWorkingSet();
gi.RequestPatch(first, Float3.Zero, Float3.UnitY, out _);
gi.Patches.EndWorkingSet();
Check(gi.Patches.Count == 1 && gi.Patches.TryGet(first, out var kept) && kept.Confidence == 0.75f,
    "Overlapping history lost or stale patch retained.");
gi.BeginFrame(Float3.UnitZ * 100f, Float3.UnitZ);
Check(gi.Patches.Count == 0 && gi.GpuUpdatesPerFrame == 17, "Teleport or GPU budget incorrect.");
Console.WriteLine($"LOD {close / 3} near vs {distant / 3} far. Camera travel, history and teleport passed.");
Console.WriteLine($"World rendering passed. {data.SourceTriangleCount} triangle source, {data.Levels.Length} levels, {data.Clusters.Length} clusters, {proxy.Indices.Length / 3} GI triangles, ray depth {hit.Distance:F3}.");

foreach (string path in args)
{
    if (!path.EndsWith(".bytes", StringComparison.OrdinalIgnoreCase)) continue;
    using var reader = new BinaryReader(File.OpenRead(path));
    int nv = reader.ReadInt32(), ni = reader.ReadInt32();
    Check(nv >= 3 && ni >= 3 && ni % 3 == 0 && 8L + 32L * nv + 4L * ni == reader.BaseStream.Length, path);
    var vertices = new Float3[nv];
    var faces = new uint[ni];
    for (int i = 0; i < nv; i++)
    {
        vertices[i] = new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
        reader.BaseStream.Seek(20, SeekOrigin.Current); // Normal and UV do not affect QEM.
    }
    for (int i = 0; i < ni; i++)
    {
        faces[i] = reader.ReadUInt32();
        Check(faces[i] < nv, "Invalid index in " + path);
    }
    using var scan = new Mesh { Name = Path.GetFileName(path), IndexFormat = IndexFormat.UInt32, Vertices = vertices, Indices = faces };
    scan.RecalculateBounds();
    var options = VirtualGeometryBakeOptions.Default;
    options.MaxLodLevels = 6;
    // Regression: a tiny negative cost used to requeue the same edge forever.
    var timer = System.Diagnostics.Stopwatch.StartNew();
    using var baked = Task.Run(() => VirtualGeometryBaker.Generate(scan, options))
        .WaitAsync(TimeSpan.FromSeconds(45)).GetAwaiter().GetResult();
    CheckHierarchy(baked, options.ClusterTriangles);
    Check(baked.SourceTriangleCount == ni / 3 && baked.Hierarchy.Roots.Length > 0 && baked.RayProxy(0) is not null, path);
    Console.WriteLine($"{scan.Name} baked {ni / 3} tris into {baked.Clusters.Length} clusters in {timer.ElapsedMilliseconds} ms.");
}
if (args.Length == 0 || args[0].EndsWith(".bytes", StringComparison.OrdinalIgnoreCase)) return;
GraphicsBackendSelection.Preferred = Enum.Parse<GraphicsBackend>(args[0], true);
Graphics.Initialize(debug: true);
try
{
    byte[] Read(GraphicsBuffer buffer, int bytes) => Graphics.BackendDevice switch
    {
        VulkanGraphicsDevice vk => vk.ReadBuffer(vk.Buffers[buffer.Handle], 0, bytes),
        WebGPUGraphicsDevice web => web.ReadBuffer(web.Buffers[buffer.Handle], 0, bytes),
        _ => throw new InvalidOperationException("Use Vulkan or WebGPU")
    };
    long residentBefore = VirtualGeometrySystem.ResidentBytes();
    using (var shared = VirtualGeometryBaker.Generate(mesh, VirtualGeometryBakeOptions.Default))
    {
        var asyncA = VirtualGeometrySystem.AcquireAsync(shared);
        var asyncB = VirtualGeometrySystem.AcquireAsync(shared);
        VirtualGeometrySystem.Release(shared); // Simulate one renderer disabling during upload.
        Check(SpinWait.SpinUntil(() => asyncA.IsCompleted && asyncB.IsCompleted, 5000), "Timed out waiting for shared upload.");
        var a = asyncA.GetAwaiter().GetResult();
        var b = asyncB.GetAwaiter().GetResult();
        Check(ReferenceEquals(a, b) && VirtualGeometrySystem.ResidentBytes() == residentBefore + a.SizeBytes,
            "The two renderers did not share the same vertex upload.");
        shared.Dispose();
        Check(VirtualGeometrySystem.ResidentBytes() > residentBefore, "Live renderer prematurely evicted.");
        VirtualGeometrySystem.Release(shared);
    }
    Check(VirtualGeometrySystem.ResidentBytes() == residentBefore, "Disposed data retained idle GPU storage.");
    Console.WriteLine("Shared asynchronous geometry upload, early release and data disposal passed.");

    using (var computeScene = new SurfaceCacheRayScene())
    {
        computeScene.AddOrUpdateInstance(1, proxy.Vertices, proxy.Indices, Float4x4.Identity, Float3.UnitZ);
        var gpuHierarchy = computeScene.GetOrCreateGpuBvh();
        Check(gpuHierarchy.SyncIfNeeded(computeScene), "No initial compute BLAS.");
        var triangles = gpuHierarchy.TrianglesBuffer!;
        var pose = Float4x4.Identity;
        pose.c3.Y = 7f;
        computeScene.UpdateInstanceTransform(1, in pose);
        using var update = Graphics.GetCommandBuffer();
        Check(gpuHierarchy.SyncIfNeeded(computeScene, update) && ReferenceEquals(gpuHierarchy.TrianglesBuffer, triangles),
            "Moving an instance rebuilt a static mesh.");
        Graphics.SubmitAndWait(update);
        int bytes = Marshal.SizeOf<SurfaceCacheGpuInstance>();
        var result = MemoryMarshal.Read<SurfaceCacheGpuInstance>(Read(gpuHierarchy.InstancesBuffer!, bytes));
        Check(result.LocalToWorld.c3.Y == 7f, "GPU hierarchy did not receive the transform.");
        Console.WriteLine("Compute BVH moved a receiver without replacing the shared mesh.");
    }

    // A model with two material slots and a shared mesh must dispatch
    // once per instance. Reversing the order or starting a fresh view
    // should not drop a material or leak the previous view's visibility.
    using (var localA = new GameObject("Two material slots"))
    using (var localB = new GameObject("Second instance"))
    {
        var a = localA.AddComponent<VirtualGeometryRenderer>();
        var b = localB.AddComponent<VirtualGeometryRenderer>();
        a.SetRuntimeData(splitData);
        b.SetRuntimeData(splitData);
        Check(a.EnsureGpuResources() && b.EnsureGpuResources() && a.GpuCullingActive && b.GpuCullingActive,
            "No GPU selector for the multi-material test.");
        var slot0 = new VirtualGeometryRenderable(a, 0);
        var slot1 = new VirtualGeometryRenderable(a, 1);
        var other = new VirtualGeometryRenderable(b, 1);
        foreach (var item in new[] { slot0, slot1, other })
            item.Update(material, Float4x4.Identity, 0, false, 0, uint.MaxValue);
        var pass = new VirtualGeometryGpuCulling.ViewDispatch();
        using (var cmd = Graphics.GetCommandBuffer())
        {
            Check(pass.Prepare(cmd, slot1, nearViewer, "Opaque") &&
                pass.Prepare(cmd, other, nearViewer, "Opaque") &&
                !pass.Prepare(cmd, slot0, nearViewer, "Opaque") &&
                !pass.Prepare(cmd, slot1, nearViewer, "Opaque"), "Culling was repeated per material or shared by instances.");
            pass.Clear();
            Graphics.SubmitAndWait(cmd);
        }
        foreach (var instance in new[] { a, b })
        {
            var indirect = MemoryMarshal.Cast<byte, uint>(Read(instance.GpuArgs!, 10 * sizeof(uint)));
            Check(indirect[0] == 30 && indirect[5] > 0 && indirect[7] == 30,
                "One GPU cull must fill the arguments for both materials.");
        }
        var reversed = nearViewer;
        reversed.Position = Float3.UnitZ * 100;
        using (var cmd = Graphics.GetCommandBuffer())
        {
            Check(pass.Prepare(cmd, slot0, reversed, "ShadowCaster") &&
                !pass.Prepare(cmd, slot1, reversed, "ShadowCaster"), "A shadow camera reused the primary view.");
            pass.Clear();
            Graphics.SubmitAndWait(cmd);
        }
        var hiddenArgs = MemoryMarshal.Cast<byte, uint>(Read(a.GpuArgs!, 10 * sizeof(uint)));
        Check(hiddenArgs[0] == 0 && hiddenArgs[5] == 0, "The next camera retained an earlier visible range.");
        Console.WriteLine("GPU selection verified both material draws, separate instances and a new view.");
    }

    Check(renderer.EnsureGpuResources() && renderer.GpuCullingActive, "GPU selector was not enabled.");
    Check(renderer.Staging.Length == 0 && renderer.ScratchIndex == null, "Redundant CPU scratch on GPU path.");
    renderer.UseGpuCulling = false;
    Check(renderer.EnsureGpuResources() && !renderer.GpuCullingActive && renderer.ScratchIndex != null,
        "Disabling GPU selection did not switch to CPU.");
    renderer.UseGpuCulling = true;
    Check(renderer.EnsureGpuResources() && renderer.GpuCullingActive && renderer.Staging.Length == 0,
        "Re-enabling GPU selection left CPU allocations behind.");
    var history = new VirtualGeometrySelector.History(data.Clusters.Length);
    var boundaryView = new VirtualGeometrySelector.SelectionView(Float4x4.Identity, 1, nearViewer, 1);
    int root = data.Hierarchy.Roots.MaxBy(id => boundaryView.Project(data.Hierarchy, id));
    float boundary = boundaryView.Project(data.Hierarchy, root);
    Check(boundary > 0, "Missing visible root for the hysteresis test.");
    foreach (var (distance, offset, threshold, state) in new (float, float, float, int)[] {
        (3,0,1,-1), (500,0,1,-1), (3,0,1,-1), (-100,0,1,-1), (14,11,3,-1), (14,-12,7,-1), (22,18,4,-1),
        (3,0,boundary*2,0), (3,0,boundary*.99f,1), (3,0,boundary*3,2), // interleaved orthographic view
        (3,0,boundary*1.06f,1), (3,0,boundary*.99f,1), (3,0,boundary*1.08f,1), (3,0,boundary*1.2f,0)
    })
    {
        var viewer = nearViewer;
        viewer.Position = Float3.UnitX * offset - Float3.UnitZ * distance;
        if (state == 2) viewer.ProjectionMatrix[3, 3] = 1;
        VirtualGeometrySelector.SelectVisible(data, Float4x4.Identity, 1, viewer, threshold,
            visible, history: history);
        if (state is 0 or 1)
            Check(visible.Contains(root) == (state == 0), "CPU lost the stable camera frontier.");
        int expected = VirtualGeometrySelector.Pack(data, staging, visible, ranges, 1);
        using var cmd = Graphics.GetCommandBuffer();
        VirtualGeometryGpuCulling.EncodeCull(cmd, renderer.Resources!, renderer.GpuOutIndices!,
            renderer.GpuCounters!, renderer.GpuArgs!, renderer.GpuParams!, Float4x4.Identity, 1f, viewer, threshold);
        Graphics.SubmitAndWait(cmd);
        int actual = BitConverter.ToInt32(Read(renderer.GpuArgs!, 20));
        if (state >= 0)
        {
            int word = 3 * renderer.Resources!.SubMeshCount + root;
            uint flags = BitConverter.ToUInt32(Read(renderer.GpuCounters!, (word + 1) * 4), word * 4);
            Check((flags & 1u) == (state == 0 ? 0u : 1u), "GPU lost refinement history across a small reversal or shadow pass.");
        }
        Check(actual == expected, $"Selector mismatch at distance {distance}, offset {offset} and threshold {threshold} CPU={expected} GPU={actual}");
        if (actual > 0)
        {
            var emitted = MemoryMarshal.Cast<byte,uint>(Read(renderer.GpuOutIndices!, actual * sizeof(uint)));
            emitted.Sort();
            staging.AsSpan(0, expected).Sort();
            Check(emitted.SequenceEqual(staging.AsSpan(0, expected)), "GPU emitted incorrect vertex references.");
        }
    }
    renderer.ResidentClusterLimit = 4;
    Check(renderer.EnsureGpuResources() && !renderer.GpuCullingActive, "Page table failed to replace GPU selector.");
    renderer.EnsureSelection(nearViewer, 1f);
    using (var cmd = Graphics.GetCommandBuffer())
    {
        renderer.UploadVisiblePages(cmd);
        Graphics.SubmitAndWait(cmd);
    }
    int stride = layout.Layout.Size;
    var loaded = Read(renderer.Resources!.VertexBuffer, renderer.Resources.VertexCount * stride);
    Check(renderer.Ranges[0].Count == limited, "Paged view count differs.");
    paged.Select(data, Float4x4.Identity, 1f, nearViewer, 1f, indexPages, visible, ranges);
    int cursor = 0;
    foreach (int cluster in visible)
    {
        var c = data.Clusters[cluster];
        for (int i = 0; i < c.IndexCount; i++)
        {
            int offset = (int)renderer.Staging[cursor++] * stride;
            var vertex = MemoryMarshal.Read<Float3>(loaded.AsSpan(offset));
            Check(vertex == data.Positions[data.Indices[c.IndexStart + i]], "Wrong vertex in streamed page.");
        }
    }
    Console.WriteLine($"{Graphics.BackendDevice!.Backend} cull, prefix, indirect arguments, cluster indices and page readback passed.");

    // A red wall faces a neutral receiver. Its color should bleed at their seam only.
    const int side = 64;
    using var albedo = new Texture2D(side, side);
    using var depth = new Texture2D(side, side);
    using var normals = new Texture2D(side, side);
    using var target = new RenderTexture(side, side, false, [TextureImageFormat.Color4b]);
    using var detail = new Material(Shader.LoadDefault(DefaultShader.SSGI));
    var pixels = new byte[side * side * 4];
    if (Graphics.BackendDevice is WebGPUGraphicsDevice)
    {
        var shadow = Shader.LoadDefault(DefaultShader.Standard).GetPass("StandardShadow");
        var keywords = new Dictionary<string, bool> { ["GPU_INSTANCING"] = true, ["HAS_UV"] = true, ["HAS_NORMALS"] = true };
        Check(shadow.TryGetVariant(keywords, out var instanced), "Could not compile instanced shadow.");
        var bytecode = instanced.Bytecode!;
        var layoutInputs = WebGPUGraphicsDevice.ResolveVertexInputs(
            System.Text.Encoding.UTF8.GetString(bytecode.VertexBytecode), bytecode.VertexInputLayout)!;
        foreach (uint semantic in new uint[] { 0, 1, 8, 9, 10, 11, 12, 13 })
            Check(layoutInputs.TryGetLocation(semantic, out uint slot) && slot == semantic, $"Incorrect WGSL input for {semantic}.");
        // No depth, normal or color bindings. Resolving white for the first time must
        // not release the partially built bind group's constants via a nested upload.
        using var fallback = Graphics.GetCommandBuffer();
        detail.SetVector("_DetailParams", new Float4(1f, 2f, side, side));
        fallback.Blit(target, detail, 7);
        Graphics.SubmitAndWait(fallback);
        Array.Fill(pixels, (byte)127);
        target.MainTexture.GetData<byte>(pixels);
        Check(pixels[0] == 0 && pixels[3] == 0, "Missing bindings did not resolve as sky.");
        Console.WriteLine("WebGPU nested default-texture upload passed.");
    }
    var depths = new byte[pixels.Length];
    var normalData = new byte[pixels.Length];
    for (int p = 0; p < side * side; p++)
    {
        bool left = p % side < side / 2;
        int i = p * 4;
        pixels[i] = left ? (byte)56 : (byte)255;
        pixels[i + 1] = pixels[i + 2] = left ? (byte)56 : (byte)0;
        pixels[i + 3] = 255;
        depths[i] = left ? (byte)76 : (byte)114;
        normalData[i] = normalData[i + 1] = 128;
        normalData[i + 2] = left ? (byte)255 : (byte)0;
        normalData[i + 3] = 255;
    }
    albedo.SetData<byte>(pixels);
    depth.SetData<byte>(depths);
    normals.SetData<byte>(normalData);
    using (var cmd = Graphics.GetCommandBuffer())
    {
        cmd.Blit(albedo, target);
        SurfaceCacheGlobalIlluminationEffect.EncodeScreenDetail(cmd, detail, target, depth, normals, Float4x4.Identity, 1f, 2f);
        Graphics.SubmitAndWait(cmd);
    }
    target.MainTexture.GetData<byte>(pixels);
    int far = (32 * side + 12) * 4, seam = (32 * side + 29) * 4;
    Console.WriteLine($"Near field GI, interior {pixels[far]}/{pixels[far + 1]}, seam {pixels[seam]}/{pixels[seam + 1]}, alpha {pixels[seam + 3]}.");
    Check(pixels[seam] > pixels[seam + 1] + 2 && pixels[far] == pixels[far + 1]
        && pixels[far] > 0 && pixels[seam + 3] == 255, "Invalid near-field GI.");

    if (RayTracingContext.IsBackendSupported(RayTracingBackend.Hardware))
    {
        using var rt = new RayTracingContext(RayTracingBackend.Hardware);
        using var accel = rt.CreateAccelerationStructure();
        var desc = RayTracingMeshInstanceDesc.Create(proxy.Vertices, proxy.Indices, Float4x4.Identity, default, meshKey: proxy);
        int moving = accel.AddInstance(in desc);
        accel.AddInstance(in desc);
        using var initial = Graphics.GetCommandBuffer();
        using var next = Graphics.GetCommandBuffer();
        accel.Build(initial);
        var move = Float4x4.Identity;
        move.c3.X = 10f;
        accel.UpdateInstanceTransform(moving, in move);
        accel.Build(next); // Deliberately keep both pending, like a slow render thread.
        static T[] Payload<T>(CommandBuffer cmd)
        {
            foreach (object? item in cmd._objects)
                if (item is T[] values) return values;
            throw new InvalidOperationException("Missing TLAS command payload.");
        }
        var a = Payload<RayTracingInstanceDesc>(initial);
        var b = Payload<RayTracingInstanceDesc>(next);
        var oldMeshes = Payload<GraphicsAccelerationStructure>(initial);
        var newMeshes = Payload<GraphicsAccelerationStructure>(next);
        Check(a[0].TransformRow0.W == 0 && b[0].TransformRow0.W == 10 && oldMeshes != newMeshes
            && ReferenceEquals(oldMeshes[0], newMeshes[0]) && ReferenceEquals(oldMeshes[0], oldMeshes[1]),
            "Recording a second TLAS mutated the first or rebuilt a shared BLAS.");
        Graphics.Submit(initial);
        Graphics.SubmitAndWait(next);
        Check(accel.UniqueMeshCount == 1 && accel.EstimatedGpuMemoryBytes > 0, "Hardware BLAS not built.");
        Console.WriteLine("Hardware TLAS submissions retained independent transforms and shared a BLAS.");
    }
}
finally
{
    renderer.ReleaseGpuResources();
    Graphics.FlushDeferredDisposes();
    RenderTexture.DisposeTemporaryPool();
    Graphics.Dispose();
}
