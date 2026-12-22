using XEngine.Clay.Importer;
using XEngine.Clay.Internal.Intermediate;
using XEngine.Vector;

namespace XEngine.Clay.PostProcess;

/// <summary>Explicit FBX/OBJ source/angle smoothing before dedup. Components are edge-connected
/// corner fans within source geometry domains, independent of UV/material seams.</summary>
internal static class SourceNormalGeneration
{
    private readonly record struct Face(IntermediateMesh Mesh, int Index, int Polygon, int Domain, int Offset, bool Valid);
    private readonly record struct Edge(int Face, int A, int B, int ControlA, int ControlB, bool Forward);
    private readonly record struct MorphVertex(IntermediateMesh Mesh, int Index);

    // Used only while collecting edges, before any mesh stream is published or
    // remapped. Hash collisions always compare every position frame. Normals and
    // tangents do not affect the native FBX base-normal welding decision.
    private sealed class MorphVertexComparer : IEqualityComparer<MorphVertex>
    {
        public static readonly MorphVertexComparer Instance = new(false);
        public static readonly MorphVertexComparer DisplacementsOnly = new(true);
        private readonly bool _ignorePosition;
        private MorphVertexComparer(bool ignorePosition) => _ignorePosition = ignorePosition;
        public bool Equals(MorphVertex a, MorphVertex b)
        {
            if (!_ignorePosition && a.Mesh.Positions[a.Index] != b.Mesh.Positions[b.Index]) return false;
            var sa = a.Mesh.BlendShapes; var sb = b.Mesh.BlendShapes;
            if (sa.Count != sb.Count) return false;
            for (int s = 0; s < sa.Count; s++)
            {
                if (sa[s].Name != sb[s].Name || sa[s].Frames.Count != sb[s].Frames.Count) return false;
                for (int f = 0; f < sa[s].Frames.Count; f++)
                {
                    var fa = sa[s].Frames[f]; var fb = sb[s].Frames[f];
                    if (!fa.Weight.Equals(fb.Weight) || fa.DeltaPositions[a.Index] != fb.DeltaPositions[b.Index]) return false;
                }
            }
            return true;
        }
        public int GetHashCode(MorphVertex vertex)
        {
            var hash = new HashCode();
            if (!_ignorePosition) hash.Add(vertex.Mesh.Positions[vertex.Index]);
            var shapes = vertex.Mesh.BlendShapes; hash.Add(shapes.Count);
            for (int s = 0; s < shapes.Count; s++)
            {
                var shape = shapes[s]; hash.Add(shape.Name); hash.Add(shape.Frames.Count);
                for (int f = 0; f < shape.Frames.Count; f++)
                {
                    hash.Add(shape.Frames[f].Weight); hash.Add(shape.Frames[f].DeltaPositions[vertex.Index]);
                }
            }
            return hash.ToHashCode();
        }
    }

    internal static void Run(IntermediateScene scene, ImportContext context, SourceNormalGenerationSettings policy)
        => Process(scene, context, policy, null, null, null);

    // Import-local immutable displacement equivalence, excluding current position.
    // Each evaluation still keys by its actual deformed float position: distinct
    // base positions may round to the same target position after addition.
    internal static Dictionary<IntermediateMesh, int[]> PrepareMorphDisplacementGroups(
        IntermediateScene scene, ImportContext context)
    {
        var ids = new Dictionary<MorphVertex, int>(MorphVertexComparer.DisplacementsOnly);
        var groups = new Dictionary<IntermediateMesh, int[]>();
        for (int m = 0; m < scene.Meshes.Count; m++)
        {
            var mesh = scene.Meshes[m]; Validate(mesh, null);
            var vertices = new int[mesh.Positions.Count];
            for (int v = 0; v < vertices.Length; v++)
            {
                if ((v & 1023) == 0) context.CancellationToken.ThrowIfCancellationRequested();
                var key = new MorphVertex(mesh, v);
                if (!ids.TryGetValue(key, out int id)) ids.Add(key, id = ids.Count);
                vertices[v] = id;
            }
            groups.Add(mesh, vertices);
        }
        return groups;
    }

    // Evaluate expanded source corners without publishing/remapping any stream.
    // Shape calculation supplies deformed positions but retains base angle weights.
    internal static Dictionary<IntermediateMesh, Float3[]> Evaluate(IntermediateScene scene,
        ImportContext context, SourceNormalGenerationSettings policy,
        Dictionary<IntermediateMesh, List<Float3>>? weightingPositions = null,
        Dictionary<IntermediateMesh, int[]>? morphDisplacementGroups = null)
    {
        var result = new Dictionary<IntermediateMesh, Float3[]>();
        Process(scene, context, policy with { Recalculate = true, GenerateMissing = true }, result, weightingPositions, morphDisplacementGroups);
        return result;
    }

    private static void Process(IntermediateScene scene, ImportContext context, SourceNormalGenerationSettings policy,
        Dictionary<IntermediateMesh, Float3[]>? output, Dictionary<IntermediateMesh, List<Float3>>? weightingPositions,
        Dictionary<IntermediateMesh, int[]>? morphDisplacementGroups)
    {
        if (policy.Source is < 0 or > 3 || !float.IsFinite(policy.Angle) || policy.Angle is < 0 or > 180
            || policy.Weighting is < 1 or > 4)
            throw new ImportException("Invalid explicit normal smoothing policy.", context.SourcePath, context.Format);
        context.CancellationToken.ThrowIfCancellationRequested();
        if (context.Format is not ("fbx" or "obj"))
            throw new ImportException("Explicit smoothing calculation supports FBX and OBJ only.", context.SourcePath, context.Format);
        var domains = new Dictionary<SourceNormalTopology, List<IntermediateMesh>>();
        var objSources = new Dictionary<ObjNormalSource, List<IntermediateMesh>>();
        for (int m = 0; m < scene.Meshes.Count; m++)
        {
            var mesh = scene.Meshes[m];
            if ((mesh.PrimitiveKinds & PrimitiveKind.Triangle) == 0) continue;
            if (mesh.NormalTopology is not { } topology)
                throw new ImportException("Explicit smoothing requires source topology.", context.SourcePath, context.Format);
            if (context.Format == "obj")
            {
                if (topology.ObjSource is not { } source)
                    throw new ImportException("Explicit OBJ smoothing requires source polygon domains.", context.SourcePath, context.Format);
                if (!objSources.TryGetValue(source, out var parts)) objSources.Add(source, parts = new());
                parts.Add(mesh);
                continue;
            }
            if (!domains.TryGetValue(topology, out var list)) domains.Add(topology, list = new());
            list.Add(mesh);
        }
        foreach (var domain in domains)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            bool generate = false;
            for (int i = 0; i < domain.Value.Count; i++) generate |= NeedsNormals(domain.Value[i], policy);
            if (generate) Generate(domain.Key, domain.Value, context, policy, output: output,
                weightingPositions: weightingPositions, morphDisplacementGroups: morphDisplacementGroups);
        }
        foreach (var source in objSources)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            bool generate = false;
            for (int i = 0; i < source.Value.Count; i++) generate |= NeedsNormals(source.Value[i], policy);
            if (generate) Generate(source.Value[0].NormalTopology!, source.Value, context, policy, source.Key, output, weightingPositions);
        }
    }

    private static bool NeedsNormals(IntermediateMesh mesh, SourceNormalGenerationSettings policy)
        => policy.Recalculate || (policy.GenerateMissing && mesh.Normals is not { Count: > 0 });

    private static void Generate(SourceNormalTopology topology, List<IntermediateMesh> meshes,
        ImportContext context, SourceNormalGenerationSettings policy, ObjNormalSource? obj = null,
        Dictionary<IntermediateMesh, Float3[]>? output = null, Dictionary<IntermediateMesh, List<Float3>>? weightingPositions = null,
        Dictionary<IntermediateMesh, int[]>? morphDisplacementGroups = null)
    {
        bool groups = policy.Source == 1 || (policy.Source == 0 && topology.HasSmoothingLayer);
        if (obj is null && topology.Error is { } error && (topology.InvalidTopology || groups))
            throw new ImportException(error, context.SourcePath, context.Format);
        if (obj is not null)
        {
            ValidateObjSource(obj, context);
        }
        // Group preparation already validated every immutable displacement once.
        // Keep validating current positions and all stream lengths per evaluation.
        for (int m = 0; m < meshes.Count; m++) Validate(meshes[m], obj, morphDisplacementGroups is null);
        (bool[] Present, Dictionary<(int Domain, Float3 Position), uint> Masks)? objGroups = obj is not null && policy.Source is 0 or 1
            ? PrepareObjGroups(obj, meshes, context) : null;
        var faces = new List<Face>();
        var positions = new Dictionary<Float3, int>();
        Dictionary<(Float3 Position, int DisplacementGroup), int>? groupedPositions = morphDisplacementGroups is null ? null : new();
        Dictionary<MorphVertex, int>? morphPositions = null;
        if (obj is null && morphDisplacementGroups is null)
            for (int m = 0; m < meshes.Count; m++)
                if (meshes[m].BlendShapes.Count > 0)
                {
                    morphPositions = new(MorphVertexComparer.Instance);
                    break;
                }
        var edges = new Dictionary<(int Domain, int A, int B), List<Edge>>();
        var polygonCross = new Dictionary<int, Double3>();
        for (int m = 0; m < meshes.Count; m++)
        {
            var mesh = meshes[m];
            for (int f = 0; f < mesh.Faces.Count; f++)
            {
                if ((f & 1023) == 0) context.CancellationToken.ThrowIfCancellationRequested();
                var ids = mesh.Faces[f].Indices;
                if (ids.Length != 3) continue;
                int polygon = obj is null ? mesh.SourceVertices![ids[0]].Polygon
                    : mesh.NormalTopology!.ObjPolygonIds![mesh.SourcePolygons![f]];
                int domain = obj is null ? 0 : obj.PolygonDomains[polygon];
                if (obj is null && topology.PolygonMasks is { } masks && groups && (uint)polygon >= (uint)masks.Length)
                    throw new ArgumentException("Source polygon exceeds the smoothing mask stream.");
                var a = new Double3(mesh.Positions[ids[0]]);
                var b = new Double3(mesh.Positions[ids[1]]);
                var cpos = new Double3(mesh.Positions[ids[2]]);
                var cross = Double3.Cross(b - a, cpos - a);
                double length = Double3.Length(cross);
                bool valid = length > 0 && double.IsFinite(length);
                int face = faces.Count;
                faces.Add(new(mesh, f, polygon, domain, checked(face * 3), valid));
                if (!valid) continue;
                polygonCross.TryGetValue(polygon,out var total);
                polygonCross[polygon] = total + cross;
                for (int c = 0; c < 3; c++)
                {
                    int next = (c + 1) % 3;
                    int va = Position(mesh, ids[c]), vb = Position(mesh, ids[next]);
                    if (va == vb) continue;
                    var endpoints = SourceNormalTopology.Edge(va, vb);
                    var key = (domain, endpoints.A, endpoints.B);
                    if (!edges.TryGetValue(key, out var list)) edges.Add(key, list = new(2));
                    // A/B identify the corners at the canonical geometric endpoints.
                    list.Add(va <= vb
                        ? new(face, c, next, ControlPoint(ids[c]), ControlPoint(ids[next]), true)
                        : new(face, next, c, ControlPoint(ids[next]), ControlPoint(ids[c]), false));
                }
            }
            int ControlPoint(int vertex) => obj is null ? mesh.SourceVertices![vertex].ControlPoint : mesh.SourceControlPoints![vertex];
        }
        int cornerCount = checked(faces.Count * 3);
        var parent = new int[cornerCount];
        for (int i = 0; i < parent.Length; i++) parent[i] = i;
        double threshold = Math.Cos(policy.Angle * (Math.PI / 180));
        foreach (var bucket in edges.Values)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            if (obj is not null)
            {
                if (bucket.Count < 2) continue;
                if (bucket.Count == 2)
                {
                    var a = bucket[0]; var b = bucket[1];
                    if (a.Face != b.Face && a.Forward != b.Forward && Smooth(a, b))
                    {
                        Union(faces[a.Face].Offset + a.A, faces[b.Face].Offset + b.A);
                        Union(faces[a.Face].Offset + a.B, faces[b.Face].Offset + b.B);
                    }
                    continue;
                }
                // Native topology pairs opposite directed half-edges in SDK polygon
                // order. A nonmanifold edge does not join every incident face.
                bucket.Sort((a, b) => {
                    int rank = obj.PolygonOrder![faces[a.Face].Polygon].CompareTo(obj.PolygonOrder[faces[b.Face].Polygon]);
                    return rank != 0 ? rank : a.Face.CompareTo(b.Face);
                });
                var paired = new bool[bucket.Count];
                for (int i = 0; i < bucket.Count; i++)
                {
                    if (paired[i]) continue;
                    for (int j = i + 1; j < bucket.Count; j++)
                    {
                        if (paired[j] || bucket[i].Forward == bucket[j].Forward || bucket[i].Face == bucket[j].Face) continue;
                        paired[i] = paired[j] = true;
                        var a = bucket[i]; var b = bucket[j];
                        if (Smooth(a, b))
                        {
                            Union(faces[a.Face].Offset + a.A, faces[b.Face].Offset + b.A);
                            Union(faces[a.Face].Offset + a.B, faces[b.Face].Offset + b.B);
                        }
                        break;
                    }
                }
                continue;
            }
            for (int i = 0; i < bucket.Count; i++)
            for (int j = i + 1; j < bucket.Count; j++)
            {
                if ((j & 1023) == 0) context.CancellationToken.ThrowIfCancellationRequested();
                var a = bucket[i]; var b = bucket[j];
                if (a.Face == b.Face || !Smooth(a, b)) continue;
                Union(faces[a.Face].Offset + a.A, faces[b.Face].Offset + b.A);
                Union(faces[a.Face].Offset + a.B, faces[b.Face].Offset + b.B);
            }
        }
        var sums = new Double3[cornerCount];
        bool area = policy.Weighting is 2 or 4, angle = policy.Weighting is 3 or 4;
        var contributions = new Dictionary<(int Group,int Polygon), double>();
        for (int f = 0; f < faces.Count; f++)
        {
            var face = faces[f]; if (!face.Valid) continue;
            var ids = face.Mesh.Faces[face.Index].Indices;
            var anglePositions = weightingPositions is null ? face.Mesh.Positions : weightingPositions[face.Mesh];
            for (int c = 0; c < 3; c++)
            {
                double weight = 1;
                if (angle)
                {
                    var p = new Double3(anglePositions[ids[c]]);
                    var a = new Double3(anglePositions[ids[(c+1)%3]]) - p;
                    var b = new Double3(anglePositions[ids[(c+2)%3]]) - p;
                    weight = Math.Atan2(Double3.Length(Double3.Cross(a,b)), Double3.Dot(a,b));
                }
                var key = (Find(face.Offset+c),face.Polygon);
                contributions.TryGetValue(key,out double previous);
                contributions[key] = angle ? previous + weight : 1;
            }
        }
        foreach (var contribution in contributions)
        {
            var cross = polygonCross[contribution.Key.Polygon];
            double length = Double3.Length(cross);
            if (!(length > 0) || !double.IsFinite(length)) continue;
            sums[contribution.Key.Group] += (area ? cross : cross/length) * contribution.Value;
        }
        // Finish all validation and math before publishing a generated stream.
        for (int m = 0; m < meshes.Count; m++)
        {
            var mesh = meshes[m]; if (!NeedsNormals(mesh, policy)) continue;
            context.CancellationToken.ThrowIfCancellationRequested();
            if (output is not null)
            {
                var evaluated = new Float3[mesh.Positions.Count]; Array.Fill(evaluated, Float3.UnitY);
                var written = new bool[evaluated.Length];
                for (int f = 0; f < faces.Count; f++)
                {
                    var face = faces[f]; if (!ReferenceEquals(face.Mesh, mesh)) continue;
                    for (int c = 0; c < 3; c++)
                    {
                        int vertex = mesh.Faces[face.Index].Indices[c];
                        var sum = sums[Find(face.Offset+c)]; double length = Double3.Length(sum);
                        var value = length > 0 && double.IsFinite(length)
                            ? new Float3((float)(sum.X/length),(float)(sum.Y/length),(float)(sum.Z/length)) : Float3.UnitY;
                        if (written[vertex] && evaluated[vertex] != value)
                            throw new ArgumentException("Normal evaluation requires expanded source polygon corners.");
                        evaluated[vertex] = value; written[vertex] = true;
                    }
                }
                output.Add(mesh, evaluated);
                continue;
            }
            var normals = new List<Float3>(mesh.Positions.Count);
            for (int v = 0; v < mesh.Positions.Count; v++) normals.Add(Float3.UnitY);
            var used = new bool[mesh.Positions.Count];
            var slots = new Dictionary<(int Vertex, int Group), int>();
            var extras = new List<int>();
            var remapped = new List<(int Face, int[] Indices)>();
            for (int f = 0; f < faces.Count; f++)
            {
                var face = faces[f]; if (!ReferenceEquals(face.Mesh, mesh)) continue;
                var ids = (int[])mesh.Faces[face.Index].Indices.Clone();
                for (int c = 0; c < 3; c++)
                {
                    int original = ids[c], group = Find(face.Offset + c);
                    if (!slots.TryGetValue((original, group), out int slot))
                    {
                        slot = used[original] ? normals.Count : original;
                        var sum = sums[group]; double length = Double3.Length(sum);
                        var normal = length > 0 && double.IsFinite(length)
                            ? new Float3((float)(sum.X/length),(float)(sum.Y/length),(float)(sum.Z/length)) : Float3.UnitY;
                        if (used[original]) { extras.Add(original); normals.Add(normal); }
                        else { used[original] = true; normals[slot] = normal; }
                        slots.Add((original,group),slot);
                    }
                    ids[c] = slot;
                }
                remapped.Add((face.Index,ids));
            }
            AppendStreams(mesh, extras);
            mesh.Normals = normals;
            for (int f = 0; f < remapped.Count; f++)
            {
                var row = remapped[f]; mesh.Faces[row.Face] = mesh.Faces[row.Face].WithIndices(row.Indices);
            }
        }

        int Position(IntermediateMesh mesh, int vertex)
        {
            if (groupedPositions is not null)
            {
                var key = (mesh.Positions[vertex], morphDisplacementGroups![mesh][vertex]);
                if (!groupedPositions.TryGetValue(key, out int groupedId)) groupedPositions.Add(key, groupedId = groupedPositions.Count);
                return groupedId;
            }
            if (morphPositions is not null)
            {
                var key = new MorphVertex(mesh, vertex);
                if (!morphPositions.TryGetValue(key, out int morphId)) morphPositions.Add(key, morphId = morphPositions.Count);
                return morphId;
            }
            var value = mesh.Positions[vertex];
            if (!positions.TryGetValue(value, out int id)) positions.Add(value, id = positions.Count);
            return id;
        }
        int Find(int i)
        {
            while (parent[i] != i) { parent[i] = parent[parent[i]]; i = parent[i]; }
            return i;
        }
        void Union(int a, int b)
        {
            a = Find(a); b = Find(b); if (a != b) parent[Math.Max(a,b)] = Math.Min(a,b);
        }
        bool Smooth(Edge a, Edge b)
        {
            var fa = faces[a.Face]; var fb = faces[b.Face];
            if (fa.Domain != fb.Domain) return false;
            if (fa.Polygon == fb.Polygon) return true; // triangulation did not author a new boundary.
            if (policy.Source == 3) return false; // Native None: no cross-polygon smoothing links.
            bool useGroups = obj is null ? groups : objGroups is not null
                && (policy.Source == 1 || objGroups.Value.Present[fa.Domain]);
            if (!useGroups)
            {
                var na = polygonCross[fa.Polygon]; var nb = polygonCross[fb.Polygon];
                double lengthA = Double3.Length(na), lengthB = Double3.Length(nb);
                return lengthA > 0 && lengthB > 0 && Double3.Dot(na/lengthA,nb/lengthB) >= threshold - 1e-12;
            }
            if (objGroups is { } native)
            {
                var indices = fa.Mesh.Faces[fa.Index].Indices;
                uint maskA = native.Masks[(fa.Domain, fa.Mesh.Positions[indices[a.A]])];
                uint maskB = native.Masks[(fa.Domain, fa.Mesh.Positions[indices[a.B]])];
                return (maskA & maskB) != 0;
            }
            if (!topology.HasSmoothingLayer) return false;
            // The installed Unity7 FBX path normalizes ByPolygon values to smooth/hard:
            // even disjoint nonzero values (1,2) join. Verified with both ASCII and
            // typed-int binary carriers. Preserve the original 32 bits in the source
            // payload; do not assume identity equality or bitmask intersection.
            if (topology.PolygonMasks is { } masks) return masks[fa.Polygon] != 0 && masks[fb.Polygon] != 0;
            return topology.EdgeSmoothness is { } flags
                && flags.TryGetValue(SourceNormalTopology.Edge(a.ControlA,a.ControlB),out bool smoothA) && smoothA
                && flags.TryGetValue(SourceNormalTopology.Edge(b.ControlA,b.ControlB),out bool smoothB) && smoothB;
        }
    }

    private static (bool[] Present, Dictionary<(int Domain, Float3 Position), uint> Masks) PrepareObjGroups(
        ObjNormalSource source, List<IntermediateMesh> meshes, ImportContext context)
    {
        if (source.Domains is not { } domains || domains.Length != source.DomainCount)
            throw new ArgumentException("OBJ smoothing requires complete native geometry streams.");
        var points = new Dictionary<int, Float3>();
        for (int m = 0; m < meshes.Count; m++)
            for (int v = 0; v < meshes[m].Positions.Count; v++)
            {
                int point = meshes[m].SourceControlPoints![v];
                var position = meshes[m].Positions[v];
                if (points.TryGetValue(point, out var old) && old != position)
                    throw new ArgumentException("OBJ source control point has inconsistent positions.");
                points[point] = position;
            }
        var present = new bool[domains.Length];
        var masks = new Dictionary<(int, Float3), uint>();
        for (int g = 0; g < domains.Length; g++)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var domain = domains[g] ?? throw new ArgumentException("OBJ native geometry stream is missing.");
            if (domain.Error is { } error) throw new ImportException(error, context.SourcePath, context.Format);
            if (domain.ControlPoints is not { } control || domain.CornerMasks is not { } corners || control.Length > corners.Length)
                throw new ArgumentException("OBJ native control-point/corner streams do not match.");
            for (int c = 0; c < corners.Length; c++) present[g] |= corners[c] != 0;
            var seen = new HashSet<int>();
            for (int p = 0; p < control.Length; p++)
            {
                if (!seen.Add(control[p]) || !points.TryGetValue(control[p], out var position))
                    throw new ArgumentException("OBJ native control point is absent from the geometry.");
                // Native weld keeps the first geometry control point at coincident positions.
                masks.TryAdd((g, position), corners[p]);
            }
        }
        for (int m = 0; m < meshes.Count; m++)
            for (int f = 0; f < meshes[m].Faces.Count; f++)
            {
                var face = meshes[m].Faces[f]; if (face.Indices.Length != 3) continue;
                int polygon = meshes[m].NormalTopology!.ObjPolygonIds![meshes[m].SourcePolygons![f]];
                int domain = source.PolygonDomains[polygon];
                for (int c = 0; c < face.Indices.Length; c++)
                    if (!masks.ContainsKey((domain, meshes[m].Positions[face.Indices[c]])))
                        throw new ArgumentException("OBJ native geometry does not contain every face control point.");
            }
        return (present, masks);
    }

    private static void ValidateObjSource(ObjNormalSource source, ImportContext context)
    {
        if (source.PolygonDomains is not { } domains || source.DomainCount < 1)
            throw new ArgumentException("OBJ normal smoothing requires source polygon domains.");
        if (source.PolygonOrder is not { } order || order.Length != domains.Length)
            throw new ArgumentException("OBJ smoothing requires the native polygon order.");
        var seen = new HashSet<(int Domain, int Order)>();
        for (int p = 0; p < domains.Length; p++)
        {
            if ((p & 1023) == 0) context.CancellationToken.ThrowIfCancellationRequested();
            if ((uint)domains[p] >= (uint)source.DomainCount)
                throw new ArgumentException("OBJ normal smoothing polygon exceeds the geometry domains.");
            if ((uint)order[p] >= (uint)domains.Length || !seen.Add((domains[p], order[p])))
                throw new ArgumentException("OBJ native polygon order exceeds the source stream.");
        }
    }

    private static void Validate(IntermediateMesh mesh, ObjNormalSource? obj, bool validateMorphPositions = true)
    {
        int n = mesh.Positions.Count;
        if (obj is null && (mesh.SourceVertices is not { } source || source.Length != n))
            throw new ArgumentException("Normal smoothing source identity does not match the vertex stream.");
        if (obj is not null)
        {
            if (mesh.NormalTopology is not { } topology || !ReferenceEquals(topology.ObjSource, obj)
                || topology.InvalidTopology || topology.ObjPolygonIds is not { } polygons
                || mesh.SourceControlPoints is not { } points || points.Length != n
                || mesh.SourcePolygons is not { } faces || faces.Length != mesh.Faces.Count)
                throw new ArgumentException("OBJ normal smoothing requires complete source vertex/face identity.");
            for (int p = 0; p < polygons.Length; p++)
                if ((uint)polygons[p] >= (uint)obj.PolygonDomains.Length)
                    throw new ArgumentException("OBJ normal smoothing polygon mapping exceeds the source stream.");
            for (int f = 0; f < faces.Length; f++)
                if (mesh.Faces[f].Indices.Length == 3 && (uint)faces[f] >= (uint)polygons.Length)
                    throw new ArgumentException("OBJ normal smoothing face exceeds the polygon mapping.");
        }
        for (int i = 0; i < n; i++)
        {
            var p = mesh.Positions[i];
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)
                || (obj is null ? mesh.SourceVertices![i].ControlPoint < 0 || mesh.SourceVertices[i].Polygon < 0
                    : mesh.SourceControlPoints![i] < 0))
                throw new ArgumentException("Normal smoothing requires finite positions and valid source identity.");
        }
        for (int f = 0; f < mesh.Faces.Count; f++)
            for (int c = 0; c < mesh.Faces[f].Indices.Length; c++)
                if ((uint)mesh.Faces[f].Indices[c] >= (uint)n) throw new ArgumentException("Normal smoothing index exceeds the vertex stream.");
        Count(mesh.Normals?.Count); Count(mesh.Tangents?.Count); Count(mesh.Colors0?.Count);
        for (int uv = 0; uv < Mesh.MaxUVChannels; uv++) Count(mesh.UVs[uv]?.Count);
        if ((mesh.VertexJoints is null) != (mesh.VertexWeights is null)) throw new ArgumentException("Incomplete skin streams.");
        if (mesh.VertexJoints is { } joints)
        {
            if (mesh.MaxInfluencesPerVertex <= 0 || joints.Length != checked(n * mesh.MaxInfluencesPerVertex)
                || mesh.VertexWeights!.Length != joints.Length) throw new ArgumentException("Invalid skin stride.");
        }
        for (int s = 0; s < mesh.BlendShapes.Count; s++)
            for (int f = 0; f < mesh.BlendShapes[s].Frames.Count; f++)
            {
                var frame = mesh.BlendShapes[s].Frames[f];
                Count(frame.DeltaPositions.Length); Count(frame.DeltaNormals?.Length); Count(frame.DeltaTangents?.Length);
                if (obj is null && validateMorphPositions)
                    for (int v = 0; v < frame.DeltaPositions.Length; v++)
                    {
                        var delta = frame.DeltaPositions[v];
                        if (!float.IsFinite(delta.X) || !float.IsFinite(delta.Y) || !float.IsFinite(delta.Z))
                            throw new ArgumentException("FBX normal smoothing requires finite morph position frames.");
                    }
            }
        void Count(int? count) { if (count.HasValue && count.Value != n) throw new ArgumentException("Normal smoothing vertex stream length mismatch."); }
    }

    private static void AppendStreams(IntermediateMesh mesh, List<int> extras)
    {
        if (extras.Count == 0) return;
        int old = mesh.Positions.Count;
        for (int i = 0; i < extras.Count; i++)
        {
            int v = extras[i]; mesh.Positions.Add(mesh.Positions[v]);
            mesh.Tangents?.Add(mesh.Tangents[v]); mesh.Colors0?.Add(mesh.Colors0[v]);
            for (int uv = 0; uv < Mesh.MaxUVChannels; uv++) if (mesh.UVs[uv] is { } values) values.Add(values[v]);
        }
        int count = checked(old + extras.Count);
        if (mesh.SourceVertices is { } originalSource)
        {
            var source = new SourceVertexIdentity[count];
            Array.Copy(originalSource,source,old);
            for (int i = 0; i < extras.Count; i++) source[old+i] = source[extras[i]];
            mesh.SourceVertices = source;
        }
        if (mesh.SourceControlPoints is { } originalPoints)
        {
            var points = new int[count]; Array.Copy(originalPoints,points,old);
            for (int i = 0; i < extras.Count; i++) points[old+i] = points[extras[i]];
            mesh.SourceControlPoints = points;
        }
        if (mesh.VertexJoints is { } joints)
        {
            int stride = mesh.MaxInfluencesPerVertex;
            var newJoints = new int[checked(count * stride)]; var newWeights = new float[newJoints.Length];
            Array.Copy(joints,newJoints,joints.Length); Array.Copy(mesh.VertexWeights!,newWeights,joints.Length);
            for (int i = 0; i < extras.Count; i++)
            {
                Array.Copy(joints,extras[i]*stride,newJoints,(old+i)*stride,stride);
                Array.Copy(mesh.VertexWeights!,extras[i]*stride,newWeights,(old+i)*stride,stride);
            }
            mesh.VertexJoints = newJoints; mesh.VertexWeights = newWeights;
        }
        for (int s = 0; s < mesh.BlendShapes.Count; s++)
        {
            var original = mesh.BlendShapes[s]; var shape = new IntermediateBlendShape { Name = original.Name, DefaultWeight = original.DefaultWeight };
            for (int f = 0; f < original.Frames.Count; f++)
            {
                var frame = original.Frames[f];
                shape.Frames.Add(new() { Weight=frame.Weight, DeltaPositions=Grow(frame.DeltaPositions)!,
                    DeltaNormals=Grow(frame.DeltaNormals), DeltaTangents=Grow(frame.DeltaTangents),
                    NormalTargets=GrowTargets(frame.NormalTargets) });
            }
            mesh.BlendShapes[s] = shape; // Primitive clones may still own the original container.
        }
        Float3[]? Grow(Float3[]? values)
        {
            if (values is null) return null;
            var result = new Float3[count]; Array.Copy(values,result,old);
            for (int i = 0; i < extras.Count; i++) result[old+i] = values[extras[i]];
            return result;
        }
        bool[]? GrowTargets(bool[]? values)
        {
            if (values is null) return null;
            var result = new bool[count]; Array.Copy(values, result, old);
            for (int i = 0; i < extras.Count; i++) result[old+i] = values[extras[i]];
            return result;
        }
    }
}
