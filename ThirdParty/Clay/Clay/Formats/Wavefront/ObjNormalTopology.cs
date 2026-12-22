// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Globalization;
using XEngine.Clay.Internal.Intermediate;

namespace XEngine.Clay.Formats.Wavefront;

/// <summary>Optional import-local bookkeeping. Keeps OBJ vertex dedup and the
/// existing name-based object partition intact; material parts share a domain.</summary>
internal sealed class ObjNormalTopology
{
    private sealed class Domain
    {
        public readonly List<int> Groups = new();
        public readonly List<int> GlobalPolygons = new();
        public bool HasDirective;
        public string? Error;
        public SourceNormalTopology? Topology;
    }

    private sealed class Part(Domain domain)
    {
        public readonly Domain Domain = domain;
        public readonly List<int> ControlPoints = new();
        public readonly List<int> Polygons = new();
    }

    private readonly Dictionary<string, Domain> _domains = new(StringComparer.Ordinal);
    private readonly Dictionary<int, Part> _parts = new();
    private int _group = IntermediateFace.NoSmoothingGroup;
    private bool _hasDirective;
    private string? _error;
    private readonly Dictionary<string, int> _geometryGroups = new(StringComparer.Ordinal) { ["default"] = 0 };
    private sealed class Geometry
    {
        public readonly SortedDictionary<uint, List<(int Id, int[] Points)>> Polygons = new();
        public string? Error;
    }
    private readonly List<Geometry> _geometry = new() { new() };
    private readonly List<int> _polygonDomains = new();
    private int _geometryDomain;
    private uint _nativeGroup;
    private string? _nativeError;

    public void SetGeometryGroup(string names)
    {
        string key = names.Length == 0 ? "default" : names.Replace(' ', '_').Replace('\t', '_');
        if (!_geometryGroups.TryGetValue(key, out _geometryDomain))
        {
            _geometryGroups.Add(key, _geometryDomain = _geometryGroups.Count);
            _geometry.Add(new());
        }
    }

    public void AddMesh(int mesh, string name)
    {
        if (!_domains.TryGetValue(name, out var domain))
            _domains.Add(name, domain = new Domain());
        _parts.Add(mesh, new Part(domain));
    }

    public void AddVertex(int mesh, int position) => _parts[mesh].ControlPoints.Add(position);

    public void SetSmoothingGroup(string argument)
    {
        _hasDirective = true;
        string value = argument.Trim();
        _nativeError = null;
        if (value.Length == 0 || value.Equals("off", StringComparison.OrdinalIgnoreCase) || value == "on") _nativeGroup = 0;
        else if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int mask)) _nativeGroup = unchecked((uint)mask);
        else
        {
            _nativeGroup = 0;
            _nativeError = $"Unsupported OBJ calculation group '{value}'; expected a measured off/on/empty or signed Int32 value.";
        }
        _error = null;
        if (value.Equals("off", StringComparison.OrdinalIgnoreCase)) _group = 0;
        else if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int group) && group >= 0)
            _group = group;
        else
        {
            _group = 0;
            _error = $"Unsupported OBJ smoothing group '{value}'; expected off or a nonnegative Int32 identity.";
        }
    }

    public void AddFaces(int mesh, int count, PrimitiveKind kind, IReadOnlyList<int> vertices)
    {
        if (count == 0) return;
        var part = _parts[mesh];
        int polygon = -1;
        if (kind == PrimitiveKind.Triangle)
        {
            polygon = part.Domain.Groups.Count;
            part.Domain.Groups.Add(_group);
            part.Domain.GlobalPolygons.Add(_polygonDomains.Count);
            _polygonDomains.Add(_geometryDomain);
            part.Domain.HasDirective |= _hasDirective;
            part.Domain.Error ??= _error;
            var geometry = _geometry[_geometryDomain];
            geometry.Error ??= _nativeError;
            if (!geometry.Polygons.TryGetValue(_nativeGroup, out var polygons)) geometry.Polygons.Add(_nativeGroup, polygons = new());
            var points = new int[vertices.Count];
            for (int c = 0; c < vertices.Count; c++)
                points[c] = part.ControlPoints[vertices[c]];
            polygons.Add((_polygonDomains.Count - 1, points));
        }
        for (int i = 0; i < count; i++) part.Polygons.Add(polygon);
    }

    public void Attach(IntermediateScene scene)
    {
        var geometries = new ObjNormalDomain[_geometry.Count];
        var order = new int[_polygonDomains.Count];
        for (int g = 0; g < geometries.Length; g++)
        {
            var seen = new HashSet<int>(); var points = new List<int>(); var masks = new List<uint>();
            int rank = 0;
            // The installed SDK groups polygons by unsigned smoothing value before
            // creating geometry control points; order within one value is retained.
            foreach (var group in _geometry[g].Polygons)
                for (int f = 0; f < group.Value.Count; f++)
                {
                    order[group.Value[f].Id] = rank++;
                    for (int c = 0; c < group.Value[f].Points.Length; c++)
                    {
                        int point = group.Value[f].Points[c];
                        if (seen.Add(point)) points.Add(point);
                        masks.Add(unchecked((uint)group.Key));
                    }
                }
            geometries[g] = new() { ControlPoints = points.ToArray(), CornerMasks = masks.ToArray(), Error = _geometry[g].Error };
        }
        var source = new ObjNormalSource { PolygonDomains = _polygonDomains.ToArray(),
            DomainCount = _geometryGroups.Count, Domains = geometries, PolygonOrder = order };
        foreach (var domain in _domains.Values)
            domain.Topology = new SourceNormalTopology
            {
                HasSmoothingLayer = domain.HasDirective,
                PolygonGroups = domain.Groups.ToArray(),
                ObjPolygonIds = domain.GlobalPolygons.ToArray(),
                ObjSource = source,
                Error = domain.Error,
            };
        foreach (var pair in _parts)
        {
            var mesh = scene.Meshes[pair.Key];
            mesh.NormalTopology = pair.Value.Domain.Topology;
            mesh.SourceControlPoints = pair.Value.ControlPoints.ToArray();
            mesh.SourcePolygons = pair.Value.Polygons.ToArray();
        }
    }
}
