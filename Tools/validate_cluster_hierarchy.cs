#!/usr/bin/env dotnet
#:project ../XEngine.Runtime/XEngine.Runtime.csproj
#:property AssemblyName=XEngine.Runtime.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_cluster_hierarchy.cs -- source.bytes hierarchy.bytes
using System.Runtime.InteropServices;
using XEngine.Runtime.Rendering.VirtualGeometry;
using XEngine.Vector;
using Batch = XEngine.Runtime.Rendering.VirtualGeometry.VirtualGeometryBatchData;

if (args.Length != 2) throw new ArgumentException("Supply source and hierarchy paths.");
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

var source = new Batch(File.ReadAllBytes(args[0]));
var dag = new Batch(File.ReadAllBytes(args[1]));
Require(dag.HasHierarchy && !source.HasHierarchy, "Wrong input order");
Require(source.Meshes.Length == dag.Meshes.Length && dag.Payload.Span.SequenceEqual(source.Payload.Span), "Payload");
Require(MemoryMarshal.AsBytes(source.Vertices.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(dag.Vertices.AsSpan())), "Vertex attributes");
Require(dag.SourceTriangleCount == source.SourceTriangleCount, "Missing triangles");
int sweeps = 0, mixed = 0, parents = 0, failures = 0, parts = 0;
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
        if (root == 0) continue;
        for (int pass = 0; pass < 2; pass++)
        {
            Array.Clear(history);
            for (int step = 0; step < 32; step++)
            {
                float distance = .025f * MathF.Pow(1.5f, step);
                var eye = b.Low + b.Extent * .23f + new Float3(distance, .1f, -distance);
                var view = new VirtualGeometryProjection(eye, Float3.Zero, Quaternion.Identity,
                    new Float3(-1, 1.25f, 1), .0006f, 1f, .01f);
                for (int n = 0; n < root; n++)
                    levels[n].Page = pass == 1 && ((n * 7 + step) % 5 == 0) ? missing : null;
                var cut = new VirtualGeometryClusterCut(part, view, history);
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
                        if (pass == 0 && i != root && view.Wants(g, false))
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
                foreach (var range in cut.Ranges())
                {
                    Require(range.IndexCount > 0 && range.FirstIndex >= range.Level.First &&
                        range.FirstIndex + range.IndexCount <= range.Level.First + range.Level.Count, "Invalid merged range");
                    emitted += range.IndexCount;
                }
                Require(expected > 0 && emitted == expected, "Wrong range coverage");
                int split = 0;
                foreach (var range in cut.Ranges(true))
                {
                    Require(range.ClusterCount == 1, "Inspection did not separate clusters");
                    split += range.IndexCount;
                }
                Require(split == expected, "Inspection disagrees with the lit cut");
                if (partial) mixed++;
                sweeps++;
            }
        }
        foreach (var level in levels) level.Page = null;
    }
}
Require(original == source.SourceTriangleCount, "Source coverage");
Console.WriteLine($"PASS {parts} parts, {original} source triangles with winding, {sweeps} projections, " +
    $"{mixed} regional cuts, {parents} shared children, {failures} fallback edges.");
