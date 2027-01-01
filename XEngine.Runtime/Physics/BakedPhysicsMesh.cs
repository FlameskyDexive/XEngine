// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using Jitter2.Collision.Shapes;
using Jitter2.LinearMath;

using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>
/// The CPU-baked physics representation of a <see cref="Mesh"/>: the triangle soup (mesh-local space)
/// plus a Jitter <see cref="Jitter2.Collision.Shapes.TriangleMesh"/> (the concave acceleration
/// structure). Built once per mesh via <see cref="PhysicsWorld.BakeMesh"/> and shared by every collider
/// that uses the mesh, so the (potentially expensive) bake happens a single time instead of per
/// MeshCollider instance.
/// </summary>
public sealed class BakedPhysicsMesh
{
    /// <summary>The triangle soup in mesh-local space. Used to build convex hulls.</summary>
    public IReadOnlyList<JTriangle> Triangles { get; }

    /// <summary>The concave triangle mesh, shareable across many <see cref="TriangleShape"/>s.</summary>
    public TriangleMesh TriangleMesh { get; }

    /// <summary>The <see cref="Mesh.Version"/> this was baked from, used to detect staleness.</summary>
    public uint Version { get; }

    /// <summary>True when the Jitter triangle adjacency and normals came from persisted importer data.</summary>
    public bool UsesPreBakedTriangleMesh { get; }

    private BakedPhysicsMesh(List<JTriangle> triangles, TriangleMesh triangleMesh, uint version, bool usesPreBakedTriangleMesh)
    {
        Triangles = triangles;
        TriangleMesh = triangleMesh;
        Version = version;
        UsesPreBakedTriangleMesh = usesPreBakedTriangleMesh;
    }

    /// <summary>
    /// Bake a mesh into its physics representation. This is pure CPU work (it touches no GPU or
    /// main-thread-only state), so it is safe to call from any thread. Prefer
    /// <see cref="PhysicsWorld.BakeMesh"/>, which caches and shares the result per mesh.
    /// </summary>
    public static BakedPhysicsMesh Build(Mesh mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);

        uint version = mesh.Version;
        if (mesh.PreBakeTriangleCollisionMesh)
        {
            Float3[] vertices = mesh.PreBakedCollisionTriangleVertices
                ?? throw new InvalidOperationException("The Mesh declares pre-baked triangle collision but has no cooked vertices.");
            CookedCollisionTriangle[] cookedRecords = mesh.PreBakedCollisionTriangles
                ?? throw new InvalidOperationException("The Mesh declares pre-baked triangle collision but has no cooked triangle records.");
            TriangleMesh.Triangle[] indices = ToJitterTriangles(cookedRecords);
            JVector[] points = ToJVectors(vertices);
            TriangleMesh triangleMesh = TriangleMesh.FromCooked(points, indices);
            List<JTriangle> triangles = ToTriangleSoup(points, indices);
            return new BakedPhysicsMesh(triangles, triangleMesh, version, usesPreBakedTriangleMesh: true);
        }

        List<JTriangle> sourceTriangles = ExtractTriangles(mesh);
        var cooked = new TriangleMesh(sourceTriangles, true);
        return new BakedPhysicsMesh(sourceTriangles, cooked, version, usesPreBakedTriangleMesh: false);
    }

    /// <summary>Runs model-import collision cooking and stores the cooked representation on the Mesh.</summary>
    public static void PreBakeForModelImport(Mesh mesh, bool preBakeConvex, bool preBakeTriangle)
    {
        ArgumentNullException.ThrowIfNull(mesh);

        Float3[]? convexVertices = null;
        if (preBakeConvex)
        {
            Float3[] source = mesh.VerticesForEngine;
            var unique = new HashSet<Float3>();
            var points = new List<Float3>(source.Length);
            for (int i = 0; i < source.Length; i++)
            {
                Float3 vertex = source[i];
                if (!float.IsFinite(vertex.X) || !float.IsFinite(vertex.Y) || !float.IsFinite(vertex.Z))
                    throw new InvalidOperationException($"Mesh '{mesh.Name}' contains non-finite collision vertices.");
                if (unique.Add(vertex)) points.Add(vertex);
            }
            if (points.Count < 4)
                throw new InvalidOperationException($"Mesh '{mesh.Name}' needs four unique vertices to pre-bake a convex collision shape.");

            convexVertices = points.ToArray();
            // Fail at import, where the source file and selected setting are actionable, instead of
            // allowing an invalid convex mesh to fail later while a scene is constructing colliders.
            _ = new PointCloudShape(ToJVectors(convexVertices));
        }

        Float3[]? triangleVertices = null;
        CookedCollisionTriangle[]? triangleRecords = null;
        if (preBakeTriangle)
        {
            List<JTriangle> sourceTriangles = ExtractTriangles(mesh);
            TriangleMesh cooked = new(sourceTriangles, true);
            triangleVertices = ToFloat3(cooked.Vertices);
            triangleRecords = FromJitterTriangles(cooked.Indices);
        }

        mesh.SetModelCollisionBake(preBakeConvex, preBakeTriangle, triangleVertices, triangleRecords, convexVertices);
    }

    internal static void ValidateCookedTriangleMesh(Float3[] vertices, CookedCollisionTriangle[] triangles)
    {
        _ = TriangleMesh.FromCooked(ToJVectors(vertices), ToJitterTriangles(triangles));
    }

    private static TriangleMesh.Triangle[] ToJitterTriangles(CookedCollisionTriangle[] records)
    {
        var result = new TriangleMesh.Triangle[records.Length];
        for (int i = 0; i < records.Length; i++)
        {
            CookedCollisionTriangle r = records[i];
            result[i] = new TriangleMesh.Triangle(r.IndexA, r.IndexB, r.IndexC)
            {
                NeighborA = r.NeighborA,
                NeighborB = r.NeighborB,
                NeighborC = r.NeighborC,
                Normal = new JVector(r.Normal.X, r.Normal.Y, r.Normal.Z),
            };
        }
        return result;
    }

    private static CookedCollisionTriangle[] FromJitterTriangles(ReadOnlySpan<TriangleMesh.Triangle> triangles)
    {
        var result = new CookedCollisionTriangle[triangles.Length];
        for (int i = 0; i < triangles.Length; i++)
        {
            TriangleMesh.Triangle t = triangles[i];
            result[i] = new CookedCollisionTriangle(
                t.IndexA,
                t.IndexB,
                t.IndexC,
                t.NeighborA,
                t.NeighborB,
                t.NeighborC,
                new Float3((float)t.Normal.X, (float)t.Normal.Y, (float)t.Normal.Z));
        }
        return result;
    }

    private static List<JTriangle> ToTriangleSoup(JVector[] vertices, TriangleMesh.Triangle[] indices)
    {
        var triangles = new List<JTriangle>(indices.Length);
        for (int i = 0; i < indices.Length; i++)
        {
            TriangleMesh.Triangle t = indices[i];
            triangles.Add(new JTriangle(vertices[t.IndexA], vertices[t.IndexB], vertices[t.IndexC]));
        }
        return triangles;
    }

    private static JVector[] ToJVectors(Float3[] vertices)
    {
        var result = new JVector[vertices.Length];
        for (int i = 0; i < vertices.Length; i++)
            result[i] = new JVector(vertices[i].X, vertices[i].Y, vertices[i].Z);
        return result;
    }

    private static Float3[] ToFloat3(ReadOnlySpan<JVector> vertices)
    {
        var result = new Float3[vertices.Length];
        for (int i = 0; i < vertices.Length; i++)
            result[i] = new Float3((float)vertices[i].X, (float)vertices[i].Y, (float)vertices[i].Z);
        return result;
    }

    private static List<JTriangle> ExtractTriangles(Mesh mesh)
    {
        Float3[] vertices = mesh.VerticesForEngine;
        uint[] indices = mesh.IndicesForEngine;
        var triangles = new List<JTriangle>(indices.Length / 3);

        int subMeshCount = mesh.SubMeshCount;
        for (int subMeshIndex = 0; subMeshIndex < subMeshCount; subMeshIndex++)
        {
            SubMeshDescriptor subMesh = mesh.GetSubMesh(subMeshIndex);
            if (subMesh.IndexStart < 0 || subMesh.IndexCount <= 0 || subMesh.IndexStart >= indices.Length)
                continue;

            int start = subMesh.IndexStart;
            int end = (int)Math.Min(indices.Length, (long)start + subMesh.IndexCount);

            switch (subMesh.Topology)
            {
                case Topology.Triangles:
                    for (int i = start; i + 2 < end; i += 3)
                        AddTriangle(triangles, vertices, indices[i], indices[i + 1], indices[i + 2]);
                    break;

                case Topology.TriangleStrip:
                    for (int i = start; i + 2 < end; i++)
                    {
                        // Alternate winding so adjacent strip triangles keep the same front face.
                        if (((i - start) & 1) == 0)
                            AddTriangle(triangles, vertices, indices[i], indices[i + 1], indices[i + 2]);
                        else
                            AddTriangle(triangles, vertices, indices[i + 1], indices[i], indices[i + 2]);
                    }
                    break;

                case Topology.TriangleFan:
                    for (int i = start + 1; i + 1 < end; i++)
                        AddTriangle(triangles, vertices, indices[start], indices[i], indices[i + 1]);
                    break;

                case Topology.Quads:
                    for (int i = start; i + 3 < end; i += 4)
                    {
                        AddTriangle(triangles, vertices, indices[i], indices[i + 1], indices[i + 2]);
                        AddTriangle(triangles, vertices, indices[i], indices[i + 2], indices[i + 3]);
                    }
                    break;

                // Lines, line strips, loops, and points have no triangle collision surface.
                default:
                    break;
            }
        }

        return triangles;
    }

    private static void AddTriangle(List<JTriangle> triangles, Float3[] vertices, uint i0, uint i1, uint i2)
    {
        // Bad imported ranges and malformed indices are ignored, as they cannot form a usable
        // physics primitive.
        if (i0 >= vertices.Length || i1 >= vertices.Length || i2 >= vertices.Length)
            return;

        Float3 v0 = vertices[i0];
        Float3 v1 = vertices[i1];
        Float3 v2 = vertices[i2];
        var j0 = new JVector(v0.X, v0.Y, v0.Z);
        var j1 = new JVector(v1.X, v1.Y, v1.Z);
        var j2 = new JVector(v2.X, v2.Y, v2.Z);
        JVector normal = (j1 - j0) % (j2 - j0);

        // TriangleMesh filters by the same threshold below. Filter here as well so the triangle
        // soup used by MeshCollider stays index-aligned with its cooked mesh.
        if (MathHelper.CloseToZero(normal, 1e-12f))
            return;

        triangles.Add(new JTriangle(j0, j1, j2));
    }
}
