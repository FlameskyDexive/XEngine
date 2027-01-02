#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_cluster_hierarchy.cs -- source.bytes hierarchy.bytes
// dotnet run --file Tools/validate_cluster_hierarchy.cs -- --synthetic path/to/xengine-clusters [WebGPU|Vulkan]
using System.IO.Compression;
using System.Runtime.InteropServices;
using XEngine.Editor.Build.Profiles;
using XEngine.Runtime;
using XEngine.Runtime.AssetStreaming;
using XEngine.Runtime.Backends.Vulkan;
using XEngine.Runtime.Backends.WebGPU;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Runtime.Rendering.VirtualGeometry;
using XEngine.Vector;
using Batch = XEngine.Runtime.Rendering.VirtualGeometry.VirtualGeometryBatchData;

if (args.Length != 2 && (args.Length != 3 || args[0] != "--synthetic")) throw new ArgumentException("Supply source and hierarchy paths, or --synthetic and a compiler.");
static void Require(bool valid, string detail)
{
    if (!valid) throw new InvalidDataException(detail);
}

static ulong Key(uint a, uint b, uint c)
{
    // Triangle reordering may rotate corners, but must never reverse winding.
    ulong abc = ((ulong)a << 32) | ((ulong)b << 16) | c;
    ulong bca = ((ulong)b << 32) | ((ulong)c << 16) | a;
    ulong cab = ((ulong)c << 32) | ((ulong)a << 16) | b;
    return Math.Min(abc, Math.Min(bca, cab));
}

// Same depth-independent angular size, but the screen-space magnification
// near the edge is greater by the square of the secant of the view angle.
{
    var projection = new VirtualGeometryProjection(Float3.Zero, Float3.Zero, Quaternion.Identity,
        new Float3(1,1,1), .001f, 1, .1f, new Float3(0,0,1), 1.5f, .8f);
    var center = new Batch.Level { Center = new(0,0,10), Error = .005f };
    var edge = new Batch.Level { Center = new(8,0,6), Error = .005f };
    var threshold = new Batch.Level { Center = new(0,0,10), Error = .009f };
    var outside = new Batch.Level { Center = new(40,0,.1f), Error = .005f };
    Require(!projection.Wants(center, false) && projection.Wants(edge, false), "Off-axis projection");
    Require(!projection.Wants(threshold, false) && projection.Wants(threshold, true), "No error hysteresis");
    Require(!projection.Wants(outside, false), "Unbounded off-camera refinement");
}

// Probe the perspective differential at the extremal azimuth of each
// sphere slice. The closer point and the widest ray need not coincide.
// For a fixed depth, this azimuth maximizes length(p) / depth^2.
{
    const float pixel = 1f / 2048f, near = .1f;
    var view = new VirtualGeometryProjection(Float3.Zero, Float3.Zero, Quaternion.Identity,
        new Float3(1,1,1), pixel, 1, near, Float3.UnitZ, 1.5f, .8f);
    int checkedRays = 0, tighter = 0;
    foreach (float z in new[] { .08f, .2f, 1f, 10f, 300f, 4800f })
    foreach (float slope in new[] { 0f, .01f, .2f, .45f, .8f, 1.2f, 1.5f })
    foreach (float ratio in new[] { 0f, .003f, .05f, .15f, .3f, .6f, .92f, 1.1f })
    {
        float r = z * ratio, x = slope * z;
        Batch.Level At(float error) => new() { Center = new(x, 0, z), Radius = r, Error = error };
        double peak = 0;
        for (int slice = 0; slice <= 512; ++slice)
        {
            double offset = (slice - 256) / 256.0;
            double d = z + r * offset;
            if (d < near) continue;
            double side = x + r * Math.Sqrt(1 - offset * offset);
            // If the point lies beyond the camera edge, measure the edge
            // only when this slice actually crosses it.
            if (2*x-side > d*1.5) continue;
            side = Math.Min(side, d*1.5);
            peak = Math.Max(peak, Math.Sqrt(side*side + d*d)/(d*d));
            ++checkedRays;
        }
        if (peak == 0) continue;
        foreach (bool active in new[] { false, true })
        {
            var requested = At((float)(1.0001 * pixel / (peak * (active ? 1.16 : 1))));
            Require(view.Wants(requested, active), "Projection support rejected a visible over-budget ray");
        }
        float nearest = MathF.Max(near, z - r), distance = MathF.Sqrt(x*x+z*z);
        // Isolate cases where only a joint test of depth and ray length
        // can rule out refinement.
        var group = At(1.001f * pixel * nearest * nearest / (distance + r));
        if (group.Error / pixel * (1f + 1.5f*1.5f + .8f*.8f) + r > distance &&
            !view.Wants(group, false)) ++tighter;
    }
    Require(tighter > 24, "Conservative perspective bound never rejected loose estimates");
    Console.WriteLine($"PASS {checkedRays} sphere slices, {tighter} tighter projection decisions.");
}

// A 6 mm sphere is smaller than one pixel on axis at 10 m. Moving it
// toward the edge while keeping the same range can more than double its width.
{
    Require(!VirtualGeometryProjection.MayCoverPixels(.003f, 10, 100, .1f, .001f), "Unresolved sphere on axis");
    Require(VirtualGeometryProjection.MayCoverPixels(.003f, 6, 100, .1f, .001f), "Lost a sphere at the corner");
    Require(VirtualGeometryProjection.MayCoverPixels(.003f, 10, 100, .1f, .0005f), "Ignored resolution");
    Require(VirtualGeometryProjection.MayCoverPixels(.25f, -.05f, .0025f, .1f, .001f), "Near-plane clipping");
    // The longest diameter of the projected ellipse follows the radial
    // direction. Compare the fast bound against exact tangent geometry.
    int checkedSpheres = 0, rejected = 0;
    foreach (float z in new[] { .2f, .35f, 1f, 8f, 64f, 650f })
    foreach (float slope in new[] { 0f, .1f, .5f, 1f, 1.5f, 2f })
    foreach (float unit in new[] { .0001f, .0005f, .001f, .003f })
    for (int step = 1; step < 81; ++step)
    {
        float r = z * unit * step / 80;
        float distanceSq = z * z * (1 + slope * slope);
        double width = 2 * r * Math.Sqrt(distanceSq - (double)r * r) / ((double)z * z - (double)r * r);
        bool keep = VirtualGeometryProjection.MayCoverPixels(r, z, distanceSq, .1f, unit);
        Require(keep || width < unit, "Rejected a sphere whose projection reaches the threshold");
        checkedSpheres++;
        if (!keep) rejected++;
    }
    Require(rejected > checkedSpheres / 4, "Projection never rejects small objects");
    Console.WriteLine($"PASS {checkedSpheres} projected sphere diameters, skipped {rejected} below threshold.");
}

bool fixture = args[0] == "--synthetic";
byte[] input = fixture ? Fixture() : File.ReadAllBytes(args[0]);
var source = new Batch(input);
Batch dag;
byte[] encoded;
if (fixture)
{
    using var output = new MemoryStream();
    BatchGeometryHierarchyBuilder.Build(input, Path.GetFullPath(args[1]), output);
    encoded = output.ToArray();
}
else encoded = File.ReadAllBytes(args[1]);
dag = new Batch(encoded);
Require(dag.HasHierarchy && !source.HasHierarchy, "Wrong input order");
Require(source.Meshes.Length == dag.Meshes.Length && dag.Payload.Span.SequenceEqual(source.Payload.Span), "Payload");
Require(MemoryMarshal.AsBytes(source.Vertices.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(dag.Vertices.AsSpan())), "Vertex attributes");
Require(dag.SourceTriangleCount == source.SourceTriangleCount, "Missing triangles");
CheckBoundaries(dag);
CheckLargePivots();
int sweeps = 0, mixed = 0, parents = 0, failures = 0, parts = 0;
long pruned = 0;
long original = 0;
var addresses = new Dictionary<ulong,int>();
var missing = new Batch.PageGroup { Count = 1, Progress = 0 };
for (int m = 0; m < dag.Meshes.Length; m++)
{
    var a = source.Meshes[m];
    var b = dag.Meshes[m];
    Require(a.Name == b.Name && a.Parts.Length == b.Parts.Length &&
        a.Low.Equals(b.Low) && a.Extent.Equals(b.Extent), "Mesh identity");
    for (int j = 0; j < b.Parts.Length; j++)
    {
        parts++;
        var part = b.Parts[j];
        var src = a.Parts[j].Levels[0];
        Require(a.Parts[j].Slot == part.Slot && a.Parts[j].VertexCount == part.VertexCount, "Part identity");
        Require(part.SourceIndexCount == src.Count, "Lost part source indices");
        addresses.Clear();
        for (int i = src.First; i < src.First + src.Count; i += 3)
        {
            ulong key = Key(source.Indices[i], source.Indices[i+1], source.Indices[i+2]);
            addresses[key] = addresses.GetValueOrDefault(key) + 1;
        }
        foreach (var g in part.Levels)
        {
            foreach (var cluster in g.Clusters)
            {
                Float3 p = cluster.Center - (b.Low + b.Extent * .5f);
                Require(MathF.Sqrt(Float3.Dot(p, p)) <= b.BoundsRadius, "Cluster center beyond occlusion bound");
            }
            int firstChild = g.Refines[0];
            Require(g.CommonChild == (g.Refines.All(v => v == firstChild) ? firstChild : Batch.Level.Mixed),
                "Wrong uniform replacement classification");
            if (g.Parents.Length > 1) parents++;
            int first = g.First;
            Require(g.Vertex == src.Vertex, "Wrong base vertex");
            for (int k = 0; k < g.Clusters.Length; k++)
            {
                int end = first + (int)g.Clusters[k].Count;
                Require((part.ClusterDepth(g, k) == 0) == (g.Refines[k] < 0), "Incorrect terminal depth");
                if (g.Refines[k] < 0)
                {
                    for (int i = first; i < end; i += 3)
                    {
                        ulong key = Key(dag.Indices[i], dag.Indices[i+1], dag.Indices[i+2]);
                        Require(addresses.TryGetValue(key, out int n) && n > 0, "Duplicate or changed triangle");
                        if (n == 1) addresses.Remove(key);
                        else addresses[key] = n - 1;
                        original++;
                    }
                }
                first = end;
            }
        }
        Require(addresses.Count == 0, "Missing source triangle");
        var levels = part.Levels;
        int root = levels.Length - 1;
        var history = new byte[levels.Length];
        var exhaustive = new byte[levels.Length];
        // At astronomical distance even a tiny positive threshold may
        // simplify flat regions. Zero must still expose every terminal.
        var referenceView = new VirtualGeometryProjection(new Float3(1e12f,0,1e12f),
            Float3.Zero, Quaternion.Identity, new Float3(-1,1.5f,1), .001f, 0, .01f);
        var originalCut = new VirtualGeometryClusterCut(part, referenceView, history);
        int sourceIndices = 0;
        foreach (var range in originalCut.Ranges(true))
        {
            Require(range.Level.Refines[range.FirstCluster] < 0, "Source mode included a simplified cluster");
            sourceIndices += range.IndexCount;
        }
        Require(sourceIndices == src.Count && history.AsSpan().IndexOfAnyExcept((byte)1) < 0,
            "Source mode omitted triangles");
        if (root == 0) continue;
        levels[0].Page = missing;
        var incomplete = new VirtualGeometryClusterCut(part, referenceView, history);
        Require(!incomplete.Active(0) && incomplete.Active(root), "Reference draw ignored missing page");
        levels[0].Page = null;
        for (int pass = 0; pass < 4; pass++)
        {
            Array.Clear(history);
            Array.Clear(exhaustive);
            for (int step = 0; step < 32; step++)
            {
                float distance = .025f * MathF.Pow(1.5f, step);
                var eye = b.Low + b.Extent * .23f + new Float3(distance, .1f, -distance);
                var scale = new Float3(-1, 1.25f, 1);
                var view = pass < 2
                    ? new VirtualGeometryProjection(eye, Float3.Zero, Quaternion.Identity, scale, .0006f, 1f, .01f)
                    : new VirtualGeometryProjection(eye, Float3.Zero, Quaternion.Identity, scale, .0006f, 1f, .01f,
                        new Float3(0,0,1), 1.36f, .8f);
                for (int n = 0; n < root; n++)
                    levels[n].Page = (pass & 1) != 0 && ((n * 7 + step) % 5 == 0) ? missing : null;
                // Compare the accelerated cut to independent group tests, including
                // requests for unavailable pages and hysteresis on the way out.
                int first = view.InactivePrefix(part);
                pruned += first;
                exhaustive[root] = 1;
                for (int i = root - 1; i >= 0; --i)
                {
                    var group = levels[i];
                    bool wanted = view.Wants(group, exhaustive[i] != 0);
                    if (i < first && view.Wants(group, true)) throw new InvalidDataException("Lost request in empty prefix");
                    bool active = wanted && group.Ready;
                    foreach (int parent in group.Parents) active &= exhaustive[parent] == 1;
                    exhaustive[i] = active ? (byte)1 : (byte)0;
                }
                var cut = new VirtualGeometryClusterCut(part, view, history);
                Require(history.AsSpan().SequenceEqual(exhaustive), "Selection differs from exhaustive traversal");
                Require(cut.Active(root), "Missing resident group");
                int expected = 0, emitted = 0;
                bool partial = false;
                for (int i = root; i >= 0; i--)
                {
                    var g = levels[i];
                    if (!cut.Active(i))
                    {
                        // With every page present a required child must be
                        // reachable through every incoming edge at this pose.
                        if ((pass & 1) == 0 && i != root && view.Wants(g, false))
                            throw new InvalidDataException($"Unreachable requested group {i} in {b.Name}");
                        continue;
                    }
                    Require(g.Ready, "Unmapped group visible");
                    foreach (int parent in g.Parents)
                        Require(cut.Active(parent), "Crack: only part of a shared boundary was replaced");
                    int draw = 0;
                    for (int k = 0; k < g.Refines.Length; k++)
                    {
                        int child = g.Refines[k];
                        if (child >= 0 && cut.Active(child)) continue;
                        if (child >= 0 && !levels[child].Ready) failures++;
                        draw += (int)g.Clusters[k].Count;
                    }
                    partial |= draw > 0 && draw < g.Count;
                    expected += draw;
                }
                var referenceRanges = cut.Ranges(true);
                foreach (var range in cut.Ranges())
                {
                    int cursor = range.FirstIndex;
                    for (int i = 0; i < range.ClusterCount; i++)
                    {
                        Require(referenceRanges.MoveNext(), "Merged cut emitted a spurious cluster");
                        var one = referenceRanges.Current;
                        Require(one.Level == range.Level && one.FirstCluster == range.FirstCluster + i &&
                            one.FirstIndex == cursor && one.ClusterCount == 1, "Reordered merged cut");
                        cursor += one.IndexCount;
                    }
                    Require(cursor == range.FirstIndex + range.IndexCount, "Merged cut crossed an invisible cluster");
                    Require(range.IndexCount > 0 && range.FirstIndex >= range.Level.First &&
                        range.FirstIndex + range.IndexCount <= range.Level.First + range.Level.Count, "Invalid merged range");
                    emitted += range.IndexCount;
                }
                Require(!referenceRanges.MoveNext() && expected > 0 && emitted == expected, "Wrong range coverage");
                int split = 0;
                foreach (var range in cut.Ranges(true))
                {
                    Require(range.ClusterCount == 1, "Inspection did not separate clusters");
                    split += range.IndexCount;
                }
                Require(split == expected, "Inspection disagrees with the lit cut");
                var singles = cut.Ranges(true);
                foreach (var range in cut.RangesByDepth())
                {
                    int depth = part.ClusterDepth(range.Level, range.FirstCluster);
                    int next = range.FirstIndex;
                    for (int i = 0; i < range.ClusterCount; i++)
                    {
                        Require(singles.MoveNext(), "Extra depth range");
                        var one = singles.Current;
                        Require(one.Level == range.Level && one.FirstIndex == next && one.FirstCluster == range.FirstCluster + i &&
                            part.ClusterDepth(one.Level, one.FirstCluster) == depth, "Depth inspection changed cluster attributes");
                        next += one.IndexCount;
                    }
                    Require(next == range.FirstIndex + range.IndexCount, "Invalid depth span");
                }
                Require(!singles.MoveNext(), "Depth inspection lost a range");
                if (partial) mixed++;
                sweeps++;
            }
        }
        foreach (var level in levels) level.Page = null;
    }
}
Require(original == source.SourceTriangleCount, "Source coverage");
Console.WriteLine($"PASS {pruned} skipped group tests, same cut as exhaustive selection");
if (fixture)
{
    Require(pruned > 0, "Synthetic hierarchy did not exercise prefix rejection");
    Require(mixed > 0 && failures > 0 && parents > 0, "No mixed refinement, shared dependency or missing page");
    // Fault injection changes the mapped addresses on its test copy.
    CheckSheet(new Batch(encoded));
    CheckFilter(dag);
    int reducedSlots = CheckPackedAddresses(new Batch(encoded), encoded);
    if (args.Length == 3)
    {
        GraphicsBackendSelection.Preferred = Enum.Parse<GraphicsBackend>(args[2], true);
        Graphics.Initialize(debug: true);
        try
        {
            CheckGpu(dag, encoded, false);
            CheckGpu(dag, encoded, true);
            CheckGpu(dag, encoded, true, reducedSlots);
        }
        finally { Graphics.Dispose(); }
    }
}
Console.WriteLine($"PASS {parts} parts, {original} source triangles with winding, {sweeps} projections, " +
    $"{mixed} regional cuts, {parents} shared children, {failures} fallback edges.");

static void CheckLargePivots()
{
    // Include partial blocks, uneven sibling errors, large pivots, a mirrored
    // anisotropic transform and a sudden change in the optical axis. Use
    // the wider hysteresis bound at all distances on both sweeps.
    var random = new Random(71021);
    int rejected = 0;
    foreach (float shift in new[] { 0f, 1e4f, 1e7f })
    {
        var pivot = new Float3(shift, shift * .5f, -shift);
        var levels = new Batch.Level[5 * Batch.Part.BlockSize + 4];
        for (int i = 0; i < levels.Length - 1; i++)
        {
            levels[i] = new Batch.Level
            {
                Center = pivot + new Float3(random.Next(-16,17), random.Next(-8,9), random.Next(-12,13)),
                Radius = random.NextSingle() * 8, Error = (1 + random.NextSingle()) * (i + 1) * .004f
            };
        }
        levels[^1] = new Batch.Level { Center = pivot, Error = float.MaxValue };
        var part = new Batch.Part { Levels = levels };
        part.BuildPrefixes();
        var scale = new Float3(-.2f, 2, 1.25f);
        for (int i = 0; i < 2000; ++i)
        {
            float distance = MathF.Pow(1.008f, i < 1000 ? i : 1999 - i);
            var eye = pivot * scale + new Float3(.1f * distance, .4f, distance);
            var axis = (i & 2) != 0 ? new Float3(0,0,-1) : new Float3(1,0,0);
            var view = new VirtualGeometryProjection(eye, Float3.Zero, Quaternion.Identity, scale,
                .0006f, 1f, .01f, axis, 1.3f, .8f);
            int first = view.InactivePrefix(part);
            rejected += first;
            for (int k = 0; k < first; ++k)
                Require(!view.Wants(levels[k], true), "Pruned a visible detail at a large pivot");
        }
    }
    Require(rejected > 0, "Large pivot test missed all thresholds");
}

// Independent of the compiler, reconstruct exact position connectivity
// across all material partitions. If each legal substitution preserves its
// oriented interior edges, partial residency cannot open a new shared seam.
static void CheckBoundaries(Batch batch)
{
    var positions = new Dictionary<ulong, int>();
    var outline = new Dictionary<ulong, int>();
    var delta = new Dictionary<ulong, int>();
    long comparisons = 0, replacements = 0;
    foreach (var mesh in batch.Meshes)
    {
        positions.Clear();
        outline.Clear();
        var points = new int[mesh.Parts.Length][];
        for (int p = 0; p < mesh.Parts.Length; p++)
        {
            var part = mesh.Parts[p];
            var remap = points[p] = new int[part.VertexCount];
            for (int i = 0; i < remap.Length; i++)
            {
                var v = batch.Vertices[part.Levels[0].Vertex + i];
                ulong key = v.XY | ((ulong)(v.Z & 65535) << 32);
                ref int compact = ref CollectionsMarshal.GetValueRefOrAddDefault(positions, key, out bool found);
                if (!found) compact = positions.Count - 1;
                remap[i] = compact;
            }
            foreach (var level in part.Levels)
                AddPatches(outline, remap, level, -1, 1);
        }

        // Pre-existing open contours may be shortened. Separate holes may
        // never be joined and interior points cannot acquire an open edge.
        int[] parent = new int[positions.Count];
        Array.Fill(parent, -1);
        int Root(int a)
        {
            if (parent[a] < 0) return -1;
            while (parent[a] != a) { parent[a] = parent[parent[a]]; a = parent[a]; }
            return a;
        }
        foreach (var (key, balance) in outline)
        {
            if (balance == 0) continue;
            int a = (int)(key >> 32), b = (int)(key & uint.MaxValue);
            if (parent[a] < 0) parent[a] = a;
            if (parent[b] < 0) parent[b] = b;
            parent[Root(a)] = Root(b);
        }
        for (int p = 0; p < mesh.Parts.Length; p++)
        {
            var levels = mesh.Parts[p].Levels;
            for (int j = 0; j < levels.Length - 1; j++)
            {
                replacements++;
                delta.Clear();
                AddPatches(delta, points[p], levels[j], null, 1);
                foreach (int up in levels[j].Parents)
                    AddPatches(delta, points[p], levels[up], j, -1);
                comparisons += delta.Count;
                foreach (var (key, balance) in delta)
                {
                    if (balance == 0) continue;
                    int a = Root((int)(key >> 32)), b = Root((int)(key & uint.MaxValue));
                    if (a < 0 || a != b)
                        throw new InvalidDataException($"New boundary in {mesh.Name}, part {p}, group {j}, edge {key:X16}");
                }
            }
        }
    }
    Console.WriteLine($"PASS {replacements} regional replacements, {comparisons} directed edge comparisons");

    void AddPatches(Dictionary<ulong, int> dst, int[] map, Batch.Level level, int? child, int sign)
    {
        int offset = level.First;
        for (int c = 0; c < level.Clusters.Length; c++)
        {
            int end = offset + (int)level.Clusters[c].Count;
            if (!child.HasValue || level.Refines[c] == child.Value)
                for (int i = offset; i < end; i += 3)
                {
                    int a = map[batch.Indices[i]], b = map[batch.Indices[i + 1]], d = map[batch.Indices[i + 2]];
                    Link(a, b); Link(b, d); Link(d, a);
                }
            offset = end;
        }

        void Link(int a, int b)
        {
            if (a == b) return;
            ulong edge = ((ulong)Math.Min(a, b) << 32) | (uint)Math.Max(a, b);
            CollectionsMarshal.GetValueRefOrAddDefault(dst, edge, out _) += a < b ? sign : -sign;
        }
    }
}

static byte[] Read(GraphicsBuffer buffer, int bytes) => Graphics.BackendDevice switch
{
    VulkanGraphicsDevice vk => vk.ReadBuffer(vk.Buffers[buffer.Handle], 0, bytes),
    WebGPUGraphicsDevice web => web.ReadBuffer(web.Buffers[buffer.Handle], 0, bytes),
    _ => throw new NotSupportedException()
};

// Exercise both even and odd source addresses, including multi-page groups.
// Compare the GPU expansion output with all original authoring attributes.
static void CheckFilter(Batch source)
{
    var buffer = new VirtualGeometryOcclusion();
    buffer.Build(Float3.Zero, new[]{ new VerticalOccluder(new(-5, 6), new(5, 6), -4, 4) }, margin:.2f);
    var filter = new VirtualGeometryClusterFilter();
    filter.SetFrustum(Float3.Zero, new(0,0,1), new(1,0,0), new(0,1,0), 1, .75f, .1f);
    filter.SetInstance(Float3.Zero, Quaternion.Identity, new(-1,1,2), true, buffer);
    Require(!filter.Visible(new Batch.Cluster{ Center=new(0,0,7), Radius=.1f }), "Hidden cluster");
    Require(filter.Visible(new Batch.Cluster{ Center=new(0,0,2), Radius=.5f }), "Foreground rejected");
    Require(!filter.Visible(new Batch.Cluster{ Center=new(9,0,2), Radius=.3f }), "Offscreen cluster");
    Require(filter.Visible(new Batch.Cluster{ Center=new(4.6f,0,2), Radius=.3f }), "Clipped silhouette");
    int visible = 0, hidden = 0;
    foreach (var part in source.Meshes[0].Parts)
    {
        var history = new byte[part.Levels.Length];
        var view = new VirtualGeometryProjection(Float3.Zero, Float3.Zero, Quaternion.Identity,
            new Float3(1,1,1), 1e-6f, 1f, .01f);
        var cut = new VirtualGeometryClusterCut(part, view, history);
        var expected = new List<int>();
        var filtered = new List<int>();
        for (int i=-10; i<=10; i++)
        {
            filter.SetInstance(new(i,0,1), Quaternion.Identity, new(-1,1,1), true, buffer);
            expected.Clear();
            foreach (var range in cut.Ranges(true))
            {
                if (!filter.Visible(range.Level.Clusters[range.FirstCluster])) { hidden++; continue; }
                visible++;
                expected.Add(range.FirstIndex);
            }
            for (int split = 0; split < 3; split++)
            {
                filtered.Clear();
                var ranges = split == 2 ? cut.RangesByDepth(filter) : cut.Ranges(split != 0, filter);
                foreach (var range in ranges)
                {
                    Require(split != 1 || range.ClusterCount == 1, "Merged inspection span");
                    int first = range.FirstIndex;
                    for (int n=0; n<range.ClusterCount; n++)
                    {
                        filtered.Add(first);
                        first += (int)range.Level.Clusters[range.FirstCluster + n].Count;
                    }
                    Require(first == range.FirstIndex + range.IndexCount, "Filtered span included hidden indices");
                }
                Require(CollectionsMarshal.AsSpan(expected).SequenceEqual(CollectionsMarshal.AsSpan(filtered)), "Filter changed cluster coverage or order");
            }
        }
    }
    Require(visible > 0 && hidden > 0, "No visibility changes");
}

static void CheckAnticipation(byte[] bytes, bool handheld, bool limited)
{
    var data = new Batch(BatchGeometryPageBuilder.Cook(bytes, handheld));
    var limits = WorldRenderBudget.Resolve(WorldDeviceProfile.Detect(handheld));
    // Leave space for a coarse dependency page but not the whole sheet.
    // The desktop page alone can exceed the mobile fixture's working set.
    long required = 0;
    foreach (var group in data.Groups)
        required += group.Vertices * 16L + (group.Indices + 1) / 2 * 4L;
    var pool = limited ? limits with { GeometryBytes = required - 16 } : limits;
    using var stream = new VirtualGeometryBatchStream(data, in pool);
    Require((stream.CapacityBytes < required) == limited, "Fixture has the wrong admission mode");
    using var cache = new WorldPageCache(limits);
    var part = data.Meshes[0].Parts[0];
    var history = new byte[part.Levels.Length];
    var eye = part.Levels[^1].Center + new Float3(0, 0, 60);
    float threshold = 0;
    foreach (var level in part.Levels)
    {
        if (level.Group < 0) continue;
        Float3 delta = eye - level.Center;
        float distance = MathF.Sqrt(Float3.Dot(delta, delta)) - level.Radius;
        threshold = MathF.Max(threshold, level.Error / MathF.Max(.01f, distance));
    }
    Require(threshold > 0, "No projected transition in the fixture");

    int Select(float units)
    {
        stream.BeginSelection();
        var projection = new VirtualGeometryProjection(eye, Float3.Zero, Quaternion.Identity,
            new Float3(1, 1, 1), units * threshold, 1f, .01f);
        var cut = new VirtualGeometryClusterCut(part, projection, history, stream);
        int active = 0;
        for (int i = 0; i + 1 < cut.Count; i++)
            if (cut.Active(i)) active++;
        stream.PublishSelection();
        return active;
    }

    Require(Select(1.3f) == 0 && stream.PendingGroups == 0, "Requested pages outside the approach band");
    Require(Select(1.08f) == 0 && stream.MissingGroups == 0 && stream.PendingGroups > 0,
        "Approach hints changed the visible cut or failed to schedule IO");
    Require(Select(1.3f) == 0 && stream.PendingGroups == 0,
        "A cancelled approach leaked into visible requests");
    Select(1.08f);
    for (int i = 0; i < 2000 && stream.PendingGroups > 0; i++)
    {
        cache.BeginFrame(limits);
        Require(!stream.Advance(cache), "A speculative upload caused a visible recut");
        Thread.Sleep(1);
    }
    Require(stream.ReadyGroups > 0 && stream.PendingGroups == 0 && stream.Evictions == 0 &&
        stream.MappedBytes <= stream.CapacityBytes, "Speculative residency violated the pool");
    Require(Select(1.08f) == 0, "Early residency moved the visible threshold");
    int refined = Select(.995f);
    Require(refined > 0 && stream.MissingGroups == 0, "Missed the first frame crossing the boundary");
    Require(Select(1.08f) == refined, "Retreat inside the hysteresis band flickered");
    Require(Select(1.3f) == 0, "Retained detail beyond hysteresis");
    Console.WriteLine($"PASS handheld={handheld} limited={limited} staged approach and retreat, {refined} refinements on crossing.");
}

static int CheckPackedAddresses(Batch source, byte[] bytes)
{
    const int page = 128 << 10, small = page / 3;
    const int words = VirtualGeometryBatchStream.IndexWordsLimit;
    static (int Vertices, int Words) Size(Batch b)
    {
        int v = b.Vertices.Length, w = (b.Indices.Length + 1) / 2;
        foreach (var g in b.Groups)
        {
            v += g.Vertices;
            w += (g.Indices + 1) / 2;
        }
        return (v, w);
    }
    var normal = new Batch(BatchGeometryPageBuilder.Cook(bytes, true));
    var size = Size(normal);
    Require(BatchGeometryPageBuilder.Fits(source, page, small, size.Vertices, size.Words) &&
        !BatchGeometryPageBuilder.Fits(source, page, small, size.Vertices - 1, size.Words) &&
        !BatchGeometryPageBuilder.Fits(source, page, small, size.Vertices, size.Words - 1),
        "Address estimate must include resident data and per-group index padding");
    Require(BatchGeometryPageBuilder.SelectTarget(source, true, page, size.Vertices, words) == small &&
        BatchGeometryPageBuilder.SelectTarget(source, true, page, 1, words) == small &&
        BatchGeometryPageBuilder.SelectTarget(source, true, page, size.Vertices, 1) == small,
        "Keep short transfers when they fit or no regrouping can help");
    int slots = size.Vertices - 1;
    int selected = BatchGeometryPageBuilder.SelectTarget(source, true, page, slots, words);
    var compact = new Batch(BatchGeometryPageBuilder.Cook(bytes, true, slots, words));
    var after = Size(compact);
    Require(selected > small && after.Vertices <= slots && after.Words <= words &&
        compact.Groups.Length < normal.Groups.Length && compact.ClusterCount == normal.ClusterCount &&
        compact.SourceTriangleCount == normal.SourceTriangleCount, "Regrouping changed geometry or did not fit");
    Require(BatchGeometryPageBuilder.Fits(source, page, selected, after.Vertices, after.Words) &&
        !BatchGeometryPageBuilder.Fits(source, page, selected, after.Vertices - 1, after.Words),
        "Repeated vertex estimate does not match actual encoding");
    int wideSlots = after.Vertices - 1;
    var wide = new Batch(BatchGeometryPageBuilder.Cook(bytes, true, wideSlots, words));
    var wideSize = Size(wide);
    Require(wide.PageCount > wide.Groups.Length && wideSize.Vertices <= wideSlots &&
        BatchGeometryPageBuilder.SelectTarget(source, true, page, wideSlots, words) == page * 7 / 4 &&
        BatchGeometryPageBuilder.Fits(source, page, page * 7 / 4, wideSize.Vertices, wideSize.Words),
        "A multi-page handheld group must still use bounded page reads and fit the vertex address space");
    Console.WriteLine($"PASS handheld groups {normal.Groups.Length} -> {compact.Groups.Length} -> {wide.Groups.Length}, vertices {size.Vertices} -> {after.Vertices} -> {wideSize.Vertices}.");
    return wideSlots;
}

static void CheckGpu(Batch source, byte[] bytes, bool handheld, int slots = VirtualGeometryBatchStream.VertexSlots)
{
    if (slots == VirtualGeometryBatchStream.VertexSlots)
    {
        CheckAnticipation(bytes, handheld, limited: false);
        CheckAnticipation(bytes, handheld, limited: true);
    }
    var paged = new Batch(BatchGeometryPageBuilder.Cook(bytes, handheld, slots, VirtualGeometryBatchStream.IndexWordsLimit));
    var limits = WorldRenderBudget.Resolve(WorldDeviceProfile.Detect(handheld));
    using var stream = new VirtualGeometryBatchStream(paged, in limits);
    using var cache = new WorldPageCache(limits);
    using var extra = Graphics.CreateBuffer(BufferType.StructuredBuffer, new Float4[1]);
    var view = stream.Bind(extra, extra);
    Require(view.PackedIndices && view.Indices.SizeInBytes * 2 == view.IndexCount * 4, "Index storage");
    var plans = new VirtualGeometryBatchStream.ViewPlan[2];
    for (int pass = 0; pass < 2; pass++)
    {
        stream.BeginSelection();
        foreach (var part in paged.Meshes[0].Parts)
            foreach (var level in part.Levels)
                if (level.Group >= 0 && (level.Group & 1) == pass) stream.RequestGroup(level, 1);
        plans[pass] = stream.RecordView();
    }
    Require(!stream.TryPrefetchSequence([]), "Accepted an empty sequence");
    Require(stream.TryPrefetchSequence(plans) && stream.PendingGroups == paged.Groups.Length &&
        stream.MissingGroups == 0, "Prefetch union changed live demands");
    stream.ClearPrefetch();
    Require(stream.PendingGroups == 0, "Clearing prefetch left stale requests");
    stream.PublishSelection();
    Require(stream.TryPrefetchSequence(plans) && stream.PendingGroups == paged.Groups.Length &&
        stream.MissingGroups == paged.Groups.Length / 2, "Sequence displaced a live cut");
    for (int i = 0; i < 2000 && stream.PendingGroups > 0; i++)
    {
        cache.BeginFrame(limits);
        stream.Advance(cache);
        Thread.Sleep(1);
    }
    Require(stream.ReadyGroups == paged.Groups.Length && stream.MappedBytes <= stream.CapacityBytes &&
        cache.Stats.Failures == 0 && stream.BudgetLimitedGroups == 0, $"Page transfer failed {cache.LastError}");

    using var scene = new Scene();
    var owner = new GameObject("Sheet");
    scene.Add(owner);
    using var material = new Material(Shader.LoadDefault(DefaultShader.Standard));
    using var batch = new VirtualGeometryBatch(owner, default, view, [material], []);
    var order = new List<(Batch.Level gpu, Batch.Level cpu)>();
    batch.Begin();
    foreach (var part in paged.Meshes[0].Parts)
        for (int i = 0; i < part.Levels.Length; i++)
        {
            var level = part.Levels[i];
            var original = source.Meshes[0].Parts[part.Slot].Levels[i];
            Require(level.Ready && level.Count == original.Count, "Invalid mapped level");
            order.Add((level, original));
            batch.Select(0, level.First, level.Count, level.Vertex, order.Count, part.Slot);
        }
    batch.Publish();
    Require(batch.PublishedWorkgroups > 0 && batch.PublishedWorkgroups < batch.VisibleClusters,
        "Expected merged dispatches without changing the logical coverage");
    using (var cmd = Graphics.GetCommandBuffer())
    {
        batch.Expand(cmd);
        Graphics.SubmitAndWait(cmd);
    }
    var draws = new List<IRenderable>();
    batch.Collect(draws);
    Require(draws.Count == 1, "Missing expanded index buffer");
    var draw = (VirtualGeometryBatch.BatchDraw)draws[0];
    var vertices = MemoryMarshal.Cast<byte, Batch.Vertex>(Read(view.Vertices, (int)view.Vertices.SizeInBytes).AsSpan());
    var expanded = MemoryMarshal.Cast<byte, uint>(Read(draw.VertexArray.Indices!, draw.Count * 4).AsSpan());
    int address = 0, odd = 0;
    for (int section = 0; section < order.Count; section++)
    {
        var (level, cpu) = order[section];
        odd += level.First & 1;
        for (int i = 0; i < level.Count; i++)
        {
            uint id = expanded[address++];
            Require(id >> 16 == section, "Wrong expanded section");
            var a = vertices[level.Vertex + (int)(id & 65535u)];
            var b = source.Vertices[cpu.Vertex + source.Indices[cpu.First + i]];
            if (a.XY != b.XY || a.Z != b.Z || a.Normal != b.Normal || a.UV != b.UV)
                throw new InvalidDataException($"Packed corner mismatch in section {section} index {i}, offset {level.First}.");
        }
    }
    Require(address == expanded.Length && odd > 0, "Missing coverage of odd offsets");
    Console.WriteLine($"PASS handheld={handheld} packed GPU expansion of {address} corners including {odd} odd starts.");
}

// Two adjacent patches in separate materials share an irregular border.
// Their shared vertices deliberately have different UVs. A distant view,
// a mixed cut, and any streaming fallback must cover the same open sheet.
static byte[] Fixture()
{
    const int side = 96, pitch = side + 1, vertices = pitch * pitch, indices = side * side * 6;
    const int perCluster = 128 * 3;
    using var result = new MemoryStream();
    using var writer = new BinaryWriter(result);
    writer.Write(Batch.Signature);
    writer.Write(2 * vertices);
    writer.Write(2 * indices);
    writer.Write(1);
    writer.Write(5);
    writer.Write("Sheet"u8);
    writer.Write(-12f); writer.Write(-1f); writer.Write(0f);
    writer.Write(24f); writer.Write(2f); writer.Write(12f);
    writer.Write(2);
    using var raw = new MemoryStream();
    using var w = new BinaryWriter(raw);
    for (int part = 0; part < 2; part++)
    {
        w.Write(part); w.Write(vertices); w.Write(1);
        for (int z = 0; z <= side; z++)
            for (int x = 0; x <= side; x++)
            {
                int u = part * side + x;
                float height = .5f + .31f * MathF.Cos(u * .17f) * MathF.Sin(z * .14f)
                    + .12f * MathF.Sin((u + z) * .57f);
                w.Write((ushort)(u * 65535 / (side * 2)));
                w.Write((ushort)(height * 65535));
                w.Write((uint)(z * 65535 / side));
                w.Write((Half)((float)x / side));
                w.Write((Half)((float)z / side));
                w.Write(512u | 1023u << 10 | 512u << 20);
            }
        w.Write(indices); w.Write(indices / perCluster); w.Write(0f);
        for (int i = 0; i < indices; i += perCluster)
        {
            w.Write(0f); w.Write(0f); w.Write(6f);
            w.Write(15f); w.Write((float)perCluster);
        }
        for (int z = 0; z < side; z++)
            for (int x = 0; x < side; x++)
            {
                int a = z * pitch + x;
                w.Write((ushort)a); w.Write((ushort)(a + pitch)); w.Write((ushort)(a + 1));
                w.Write((ushort)(a + 1)); w.Write((ushort)(a + pitch)); w.Write((ushort)(a + pitch + 1));
            }
    }
    using var compressed = new MemoryStream();
    using (var zip = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        zip.Write(raw.GetBuffer().AsSpan(0, (int)raw.Length));
    writer.Write((int)raw.Length); writer.Write((int)compressed.Length);
    writer.Write(compressed.GetBuffer().AsSpan(0, (int)compressed.Length));
    writer.Write("custom payload"u8);
    return result.ToArray();
}

// Check actual triangle adjacency, independently of the graph metadata.
// A one-sided interior edge is a crack, an extra incident face is overlap.
static void CheckSheet(Batch data)
{
    var parts = data.Meshes[0].Parts;
    var state = new byte[parts.Length][];
    foreach (var part in parts) state[part.Slot] = new byte[part.Levels.Length];
    var edges = new Dictionary<(ulong, ulong), int>();
    var missing = new Batch.PageGroup { Count = 1 };
    int changed = 0, transitions = 0, last = 0;
    static ulong Point(Batch.Vertex v) => v.XY | ((ulong)(v.Z & 65535u) << 32);
    static bool Outside(ulong a, ulong b) =>
        ((a & 65535) == (b & 65535) && (a & 65535) is 0 or 65535) ||
        ((a >> 32) == (b >> 32) && (a >> 32) is 0 or 65535);
    void Add(ulong a, ulong b)
    {
        Require(a != b, "Degenerate sheet edge");
        if (Outside(a, b)) return;
        var key = a < b ? (a, b) : (b, a);
        int bits = a < b ? 1 : 2;
        int prev = edges.GetValueOrDefault(key);
        Require((prev & bits) == 0, "Overlapping sheet faces");
        edges[key] = prev | bits;
    }

    for (int step = 0; step < 108; step++)
    {
        edges.Clear();
        float distance = .03f * MathF.Pow(1.34f, Math.Abs(step % 54 - 27));
        var view = new VirtualGeometryProjection(new Float3(1, .1f + distance, 5),
            Float3.Zero, Quaternion.Identity, new Float3(1, 1, 1), .0015f, 1f, .01f);
        int total = 0;
        foreach (var part in parts)
        {
            for (int i = 0; i < part.Levels.Length - 1; i++)
                part.Levels[i].Page = step >= 54 && (i * 7 + part.Slot * 3 + step) % 11 == 0 ? missing : null;
            var cut = new VirtualGeometryClusterCut(part, view, state[part.Slot]);
            foreach (var span in cut.Ranges())
            {
                total += span.IndexCount;
                for (int i = span.FirstIndex; i < span.FirstIndex + span.IndexCount; i += 3)
                {
                    int start = span.Level.Vertex;
                    ulong a = Point(data.Vertices[start + data.Indices[i]]);
                    ulong b = Point(data.Vertices[start + data.Indices[i + 1]]);
                    ulong c = Point(data.Vertices[start + data.Indices[i + 2]]);
                    Add(a, b); Add(b, c); Add(c, a);
                }
            }
        }
        Require(edges.Count > 0, "Empty sheet");
        int broken = 0;
        foreach (var pair in edges)
            if (pair.Value != 3 && broken++ < 6)
            {
                var (a, b) = pair.Key;
                Console.WriteLine($"At {step} unpaired {a & 65535} {a >> 32} -> {b & 65535} {b >> 32} side {pair.Value}");
            }
        if (broken != 0) throw new Exception($"Unpaired {broken} at {step}");
        if (total != last) transitions++;
        if (total < data.SourceTriangleCount * 3) changed++;
        last = total;
    }
    Require(changed > 0 && transitions >= 6, "Sheet failed to refine");
    Console.WriteLine($"PASS 108 sheet cuts with {transitions} size changes, no unmatched or overlapping interior edges.");
}
