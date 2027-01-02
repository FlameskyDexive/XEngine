#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

using XEngine.Editor.Build.Profiles;
using XEngine.Runtime.Rendering.VirtualGeometry;
using XEngine.Vector;
using System.Globalization;

// Supply opaque, sealed instance transforms only. Integrate the resulting
// upright panels into both the rendered mesh and the visibility table.
// Input XVGOCIN1: int count, then (int mesh, float3 position, quaternion xyzw, float3 scale).
// Output XVGOCPL1: int count, then (float2 startXZ, float2 endXZ, float bottom, float top).
if (args.Length is < 3 or > 4)
    throw new ArgumentException("Expected flat batch, opaque instance table, output and optional minimum span.");
float minSpan = args.Length == 4 ? float.Parse(args[3], CultureInfo.InvariantCulture) : 7f;
if (!(minSpan > 0) || !float.IsFinite(minSpan)) throw new ArgumentOutOfRangeException(nameof(minSpan));
var data = new VirtualGeometryBatchData(File.ReadAllBytes(args[0]));
if (data.HasHierarchy || data.PageCount > 0) throw new InvalidDataException("Run before building the hierarchy.");
using var input = new BinaryReader(File.OpenRead(args[1]));
if (!input.ReadBytes(8).AsSpan().SequenceEqual("XVGOCIN1"u8)) throw new InvalidDataException("Invalid placement table.");
int n = input.ReadInt32();
if (n < 0 || input.BaseStream.Length - input.BaseStream.Position != n * 44L)
    throw new InvalidDataException("Invalid placement count.");
var cache = new Dictionary<int,WorldOccluderBuilder.Core[]>();
var panels = new List<VerticalOccluder>();
float Scalar()
{
    float value = input.ReadSingle();
    return float.IsFinite(value) ? value : throw new InvalidDataException("Invalid transform.");
}
Float3 Read3() => new(Scalar(), Scalar(), Scalar());
int fitted = 0;
for (int i = 0; i < n; ++i)
{
    int index = input.ReadInt32();
    if ((uint)index >= data.Meshes.Length) throw new InvalidDataException("Missing source mesh.");
    Float3 position = Read3();
    var q = new Quaternion(Scalar(), Scalar(), Scalar(), Scalar());
    if (MathF.Abs(q.X*q.X + q.Y*q.Y + q.Z*q.Z + q.W*q.W - 1f) > .001f)
        throw new InvalidDataException("Expected unit rotation.");
    Float3 scale = Read3();
    if (!cache.TryGetValue(index, out var cores))
    {
        var mesh = data.Meshes[index];
        var size = mesh.Extent;
        if (MathF.Min(size.X, MathF.Min(size.Y, size.Z)) < minSpan)
            cores = [];
        else
        {
            foreach (var part in mesh.Parts)
                if (part.Levels.Length != 1)
                    throw new InvalidDataException("Expected the unsimplified source.");
            data.BuildRayMesh(mesh, out var positions, out var indices);
            cores = WorldOccluderBuilder.Fit(positions, indices, minSpan);
            fitted += cores.Length;
        }
        cache.Add(index, cores);
    }
    foreach (var core in cores) core.AppendPanels(position, q, scale, panels);
}
using var output = new BinaryWriter(File.Open(args[2], FileMode.CreateNew, FileAccess.Write));
output.Write("XVGOCPL1"u8);
output.Write(panels.Count);
foreach (var p in panels)
{
    output.Write(p.StartXZ.X); output.Write(p.StartXZ.Y);
    output.Write(p.EndXZ.X); output.Write(p.EndXZ.Y);
    output.Write(p.Bottom); output.Write(p.Top);
}
Console.WriteLine($"Processed {n} opaque instances, fitted {fitted} local cores, emitted {panels.Count} upright panels.");
