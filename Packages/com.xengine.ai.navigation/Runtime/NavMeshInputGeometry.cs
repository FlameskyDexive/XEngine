// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using DotRecast.Core.Numerics;
using DotRecast.Recast;
using DotRecast.Recast.Geom;

using XEngine.Vector;

namespace XEngine.Runtime.Navigation;

/// <summary>
/// Combined triangle soup for Recast. Vertices are world-space XEngine positions (no axis flip).
/// Triangle indices preserve input RH CCW winding so outward normals match Recast's slope test.
/// </summary>
public sealed class NavMeshInputGeometry : IRcInputGeomProvider, INavMeshTriangleSink
{
    private readonly List<float> _verts = [];
    private readonly List<int> _faces = [];
    private readonly List<RcConvexVolume> _volumes = [];
    private readonly List<RcOffMeshConnection> _offMesh = [];
    private RcTriMesh? _mesh;
    private RcVec3f _bmin;
    private RcVec3f _bmax;
    private bool _hasBounds;

    public int TriangleCount => _faces.Count / 3;
    public int VertexCount => _verts.Count / 3;

    public void AddTriangle(Float3 a, Float3 b, Float3 c)
    {
        int i = _verts.Count / 3;
        Append(a);
        Append(b);
        Append(c);
        // Preserve RH CCW winding: (b-a)×(c-a) is the outward normal in both XEngine meshes and Recast.
        _faces.Add(i);
        _faces.Add(i + 1);
        _faces.Add(i + 2);
        _mesh = null;
    }

    public void AddMesh(Float3[] vertices, uint[] indices, Float4x4 world)
        => AddMesh(vertices, indices, world, NavMeshAreas.Walkable);

    public void AddMesh(Float3[] vertices, uint[] indices, Float4x4 world, int area)
    {
        if (vertices == null || indices == null) return;
        bool flipWinding = IsMirrored(world);
        int limit = indices.Length - 2;
        for (int i = 0; i < limit; i += 3)
        {
            uint i0 = indices[i], i1 = indices[i + 1], i2 = indices[i + 2];
            if (i0 >= (uint)vertices.Length || i1 >= (uint)vertices.Length || i2 >= (uint)vertices.Length)
                continue;
            Float3 a = Float4x4.TransformPoint(vertices[i0], world);
            Float3 b = Float4x4.TransformPoint(vertices[i1], world);
            Float3 c = Float4x4.TransformPoint(vertices[i2], world);
            if (flipWinding)
                AddTriangle(a, c, b);
            else
                AddTriangle(a, b, c);
        }

        _ = area;
    }

    /// <summary>
    /// Adds a box collider/obstacle in local space transformed by <paramref name="world"/>.
    /// Solid triangles block side-crossing during voxelization and erode walkable margins by
    /// <see cref="NavMeshBuildSettings.AgentRadius"/>; when <paramref name="area"/> is
    /// <see cref="NavMeshAreas.NotWalkable"/>, an oriented <see cref="RcConvexVolume"/> with
    /// <c>RC_NULL_AREA</c> also removes any walkable top surface inside the box footprint.
    /// </summary>
    public void AddBox(Float3 center, Float3 size, Float4x4 world, int area = NavMeshAreas.Walkable)
    {
        Float3 half = new(MathF.Max(0.005f, MathF.Abs(size.X) * 0.5f),
            MathF.Max(0.005f, MathF.Abs(size.Y) * 0.5f),
            MathF.Max(0.005f, MathF.Abs(size.Z) * 0.5f));

        Float3 c0 = Float4x4.TransformPoint(new Float3(center.X - half.X, center.Y - half.Y, center.Z - half.Z), world);
        Float3 c1 = Float4x4.TransformPoint(new Float3(center.X + half.X, center.Y - half.Y, center.Z - half.Z), world);
        Float3 c2 = Float4x4.TransformPoint(new Float3(center.X + half.X, center.Y + half.Y, center.Z - half.Z), world);
        Float3 c3 = Float4x4.TransformPoint(new Float3(center.X - half.X, center.Y + half.Y, center.Z - half.Z), world);
        Float3 c4 = Float4x4.TransformPoint(new Float3(center.X - half.X, center.Y - half.Y, center.Z + half.Z), world);
        Float3 c5 = Float4x4.TransformPoint(new Float3(center.X + half.X, center.Y - half.Y, center.Z + half.Z), world);
        Float3 c6 = Float4x4.TransformPoint(new Float3(center.X + half.X, center.Y + half.Y, center.Z + half.Z), world);
        Float3 c7 = Float4x4.TransformPoint(new Float3(center.X - half.X, center.Y + half.Y, center.Z + half.Z), world);

        // Outward RH CCW winding ((b-a)×(c-a) faces outward); flip if world transform mirrors handedness.
        bool flipWinding = IsMirrored(world);
        AddOrientedTriangle(c3, c7, c6, flipWinding); AddOrientedTriangle(c3, c6, c2, flipWinding); // +Y top
        AddOrientedTriangle(c0, c1, c5, flipWinding); AddOrientedTriangle(c0, c5, c4, flipWinding); // -Y bottom
        AddOrientedTriangle(c0, c3, c2, flipWinding); AddOrientedTriangle(c0, c2, c1, flipWinding); // -Z
        AddOrientedTriangle(c4, c5, c6, flipWinding); AddOrientedTriangle(c4, c6, c7, flipWinding); // +Z
        AddOrientedTriangle(c4, c7, c3, flipWinding); AddOrientedTriangle(c4, c3, c0, flipWinding); // -X
        AddOrientedTriangle(c1, c2, c6, flipWinding); AddOrientedTriangle(c1, c6, c5, flipWinding); // +X

        if (area == NavMeshAreas.NotWalkable || (area > 0 && area != NavMeshAreas.Walkable))
        {
            float minY = MathF.Min(MathF.Min(MathF.Min(c0.Y, c1.Y), MathF.Min(c2.Y, c3.Y)),
                MathF.Min(MathF.Min(c4.Y, c5.Y), MathF.Min(c6.Y, c7.Y))) - 0.35f;
            float maxY = MathF.Max(MathF.Max(MathF.Max(c0.Y, c1.Y), MathF.Max(c2.Y, c3.Y)),
                MathF.Max(MathF.Max(c4.Y, c5.Y), MathF.Max(c6.Y, c7.Y))) + 0.35f;

            Float3 f0 = Float4x4.TransformPoint(new Float3(center.X - half.X, center.Y, center.Z - half.Z), world);
            Float3 f1 = Float4x4.TransformPoint(new Float3(center.X + half.X, center.Y, center.Z - half.Z), world);
            Float3 f2 = Float4x4.TransformPoint(new Float3(center.X + half.X, center.Y, center.Z + half.Z), world);
            Float3 f3 = Float4x4.TransformPoint(new Float3(center.X - half.X, center.Y, center.Z + half.Z), world);

            _volumes.Add(new RcConvexVolume
            {
                verts =
                [
                    f0.X, f0.Y, f0.Z,
                    f1.X, f1.Y, f1.Z,
                    f2.X, f2.Y, f2.Z,
                    f3.X, f3.Y, f3.Z,
                ],
                hmin = minY,
                hmax = maxY,
                areaMod = new RcAreaModification(area),
            });
        }
    }

    public RcTriMesh GetMesh() => EnsureMesh();

    public RcVec3f GetMeshBoundsMin()
    {
        EnsureMesh();
        return _bmin;
    }

    public RcVec3f GetMeshBoundsMax()
    {
        EnsureMesh();
        return _bmax;
    }

    public IEnumerable<RcTriMesh> Meshes()
    {
        yield return EnsureMesh();
    }

    public void AddConvexVolume(RcConvexVolume convexVolume) => _volumes.Add(convexVolume);

    public IList<RcConvexVolume> ConvexVolumes() => _volumes;

    public List<RcOffMeshConnection> GetOffMeshConnections() => _offMesh;

    public void AddOffMeshConnection(RcVec3f start, RcVec3f end, float radius, bool bidir, int area, int flags)
    {
        _offMesh.Add(new RcOffMeshConnection(start, end, radius, bidir, area, flags));
    }

    public void RemoveOffMeshConnections(Predicate<RcOffMeshConnection> filter) => _offMesh.RemoveAll(filter);

    private void AddOrientedTriangle(Float3 a, Float3 b, Float3 c, bool flipWinding)
    {
        if (flipWinding)
            AddTriangle(a, c, b);
        else
            AddTriangle(a, b, c);
    }

    private static bool IsMirrored(Float4x4 world)
    {
        Float3 origin = Float4x4.TransformPoint(Float3.Zero, world);
        Float3 ex = Float4x4.TransformPoint(new Float3(1f, 0f, 0f), world) - origin;
        Float3 ey = Float4x4.TransformPoint(new Float3(0f, 1f, 0f), world) - origin;
        Float3 ez = Float4x4.TransformPoint(new Float3(0f, 0f, 1f), world) - origin;
        return Float3.Dot(Float3.Cross(ex, ey), ez) < 0f;
    }

    private void Append(Float3 v)
    {
        _verts.Add(v.X);
        _verts.Add(v.Y);
        _verts.Add(v.Z);
        var rv = new RcVec3f(v.X, v.Y, v.Z);
        if (!_hasBounds)
        {
            _bmin = rv;
            _bmax = rv;
            _hasBounds = true;
        }
        else
        {
            _bmin = RcVec3f.Min(_bmin, rv);
            _bmax = RcVec3f.Max(_bmax, rv);
        }
    }

    private RcTriMesh EnsureMesh()
    {
        if (_mesh != null) return _mesh;
        if (_verts.Count < 9 || _faces.Count < 3)
            throw new InvalidOperationException("NavMesh bake has no triangles.");
        _mesh = new RcTriMesh(_verts.ToArray(), _faces.ToArray());
        return _mesh;
    }
}
