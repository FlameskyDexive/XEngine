#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/bake_batch_hierarchy.cs -- input.bytes output.bytes /path/to/xengine-clusters [max-resident-error-metres]
using XEngine.Editor.Build.Profiles;
using XEngine.Runtime.Rendering.VirtualGeometry;
using System.Globalization;

if (args.Length is < 3 or > 4)
    throw new ArgumentException("Expected source, output, compiler, and optionally the maximum resident error.");
string target = Path.GetFullPath(args[1]);
if (Path.GetFullPath(args[0]).Equals(target, StringComparison.OrdinalIgnoreCase))
    throw new ArgumentException("Use a separate file for the hierarchy.");
float limit = args.Length == 4 ? float.Parse(args[3], CultureInfo.InvariantCulture) : BatchGeometryHierarchyBuilder.DefaultResidentError;
string temp = target + "." + Guid.NewGuid().ToString("N") + ".partial";
try
{
    using (var file = File.Open(temp, FileMode.CreateNew, FileAccess.Write))
        BatchGeometryHierarchyBuilder.Build(File.ReadAllBytes(args[0]), Path.GetFullPath(args[2]), file, limit);
    var batch = new VirtualGeometryBatchData(File.ReadAllBytes(temp));
    if (!batch.HasHierarchy) throw new InvalidDataException("Missing cluster hierarchy.");
    long roots = 0;
    int depth = 0, branches = 0;
    foreach (var mesh in batch.Meshes)
        foreach (var part in mesh.Parts)
        {
            roots += part.Levels[^1].Count / 3;
            foreach (var group in part.Levels)
            {
                depth = Math.Max(depth, group.Depth);
                int first = -1;
                foreach (int child in group.Refines)
                {
                    if (child < 0) continue;
                    if (first >= 0 && child != first) { branches++; break; }
                    first = child;
                }
            }
        }
    Console.WriteLine($"Meshes={batch.Meshes.Length} Source={batch.SourceTriangleCount} Resident={roots} " +
        $"Clusters={batch.ClusterCount} Groups={batch.RefinementCount} Branching={branches} Depth={depth} " +
        $"Vertices={batch.Vertices.Length} Indices={batch.Indices.Length} Bytes={new FileInfo(temp).Length}");
    File.Move(temp, target, true);
}
finally { if (File.Exists(temp)) File.Delete(temp); }
