// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime.VirtualGeometry.Generation;

/// <summary>Bake options surfaced through importer settings.</summary>
public struct VirtualGeometryBakeOptions
{
    /// <summary>Maximum triangles per cluster. 128 matches conventional meshlet sizing.</summary>
    public int ClusterTriangles;
    /// <summary>Fraction of triangles kept per LOD level (0.5 = halve).</summary>
    public float SimplifyRatio;
    /// <summary>Hard cap on LOD levels.</summary>
    public int MaxLodLevels;
    /// <summary>Fraction of the mesh bounds extent a single level-0 collapse may deviate;
    /// the budget doubles each level as legitimate LOD deviation grows. Candidates beyond it
    /// are dropped so the mesh under-simplifies instead of baking a wild error.</summary>
    public float ErrorCutoffFraction;

    public static VirtualGeometryBakeOptions Default => new()
    {
        ClusterTriangles = 128,
        SimplifyRatio = 0.5f,
        MaxLodLevels = 16,
        ErrorCutoffFraction = 0.01f,
    };
}

/// <summary>
/// Builds a hierarchy with single-parent refinement. Each parent simplifies its
/// own region while preserving the border of neighboring regions.
/// </summary>
public static class VirtualGeometryBaker
{
    private sealed class BuildCluster
    {
        public Float3[] Verts = Array.Empty<Float3>();
        public float[] VertErrors = Array.Empty<float>();
        public int[] Origins = Array.Empty<int>(); // source-mesh vertex ids for attribute lookup
        public uint[] Indices = Array.Empty<uint>(); // local, 3 per triangle
        public int SubMesh;
        public float Error;
        public AABB Bounds;
        public int PackedIndex;
    }

    private sealed class BuildGroup
    {
        public int ClusterStart;
        public int ClusterCount;
        // Identity survives reordering on the next bake iteration and later submesh
        // blocks shifting the level's absolute start. Resolve only after packing.
        public BuildCluster ParentCluster = null!;
        public float Error;
        public AABB Bounds;
    }

    public static VirtualGeometryData Generate(Mesh mesh, VirtualGeometryBakeOptions options)
    {
        if (mesh.MeshTopology != Topology.Triangles)
            throw new InvalidOperationException($"Virtual geometry requires triangle-list meshes, {mesh.Name ?? "mesh"} uses {mesh.MeshTopology}.");

        Float3[] srcPositions = mesh.VerticesForEngine;
        uint[] srcIndices = mesh.IndicesForEngine;
        int subMeshCount = mesh.SubMeshCount;

        if (srcPositions.Length == 0 || srcIndices.Length == 0)
            throw new InvalidOperationException($"Virtual geometry requires a non-empty mesh, {mesh.Name ?? "mesh"} has none.");

        var levels = new List<List<BuildCluster>>();
        var groupsPerLevel = new List<List<BuildGroup>>();
        int sourceTriangles = 0;

        float meshExtent = Float3.Length(mesh.bounds.Max - mesh.bounds.Min);
        float baseCutoff = meshExtent * options.ErrorCutoffFraction;

        for (int subMesh = 0; subMesh < subMeshCount; subMesh++)
        {
            SubMeshDescriptor desc = mesh.GetSubMesh(subMesh);
            if (desc.Topology != Topology.Triangles)
                throw new InvalidOperationException($"Virtual geometry requires triangle submeshes, submesh {subMesh} uses {desc.Topology}.");
            sourceTriangles += desc.IndexCount / 3;

            var clusters = ClusterizeLevel(srcPositions, srcIndices.AsSpan(desc.IndexStart, desc.IndexCount),
                subMesh, options.ClusterTriangles);
            int level = 0;
            while (true)
            {
                if (clusters.Count == 0) break;

                if (level + 1 >= options.MaxLodLevels || clusters.Count <= 1)
                {
                    CommitLevel(levels, groupsPerLevel, level, clusters, _emptyGroups);
                    break;
                }

                float levelCutoff = baseCutoff * (1 << Math.Min(level, 10));
                var next = Reduce(clusters, options, levelCutoff * levelCutoff, out var groups);
                if (next == null)
                {
                    CommitLevel(levels, groupsPerLevel, level, clusters, _emptyGroups);
                    break;
                }

                CommitLevel(levels, groupsPerLevel, level, clusters, groups);
                clusters = next;
                level++;
            }
        }

        return Pack(mesh, srcPositions, levels, groupsPerLevel, subMeshCount, sourceTriangles);
    }

    private static List<BuildCluster> ClusterizeLevel(Float3[] positions, ReadOnlySpan<uint> indices,
        int subMesh, int limit)
    {
        if (indices.Length % 3 != 0) throw new ArgumentException("Expected a triangle list.", nameof(indices));
        if (limit < 3) throw new ArgumentOutOfRangeException(nameof(limit));
        int triangles = indices.Length / 3;
        var result = new List<BuildCluster>(triangles / limit + 1);
        if (triangles == 0) return result;

        var order = new int[triangles];
        var centers = new Float3[triangles];
        for (int t = 0; t < triangles; t++)
        {
            int k = t * 3;
            order[t] = t;
            centers[t] = (positions[indices[k]] + positions[indices[k+1]] + positions[indices[k+2]]) * (1f/3f);
        }
        Partition(centers, order, new float[triangles], 0, triangles, limit);
        var local = new Dictionary<uint,uint>(Math.Min(limit,triangles)*3);
        var vertices = new List<int>(Math.Min(limit,triangles)*3);
        for (int first = 0; first < triangles; first += limit)
        {
            int count = Math.Min(limit, triangles-first);
            local.Clear();
            vertices.Clear();
            var mapped = new uint[3 * count];
            Float3 low = new(float.MaxValue), high = new(float.MinValue);
            for (int t = 0; t < count; t++)
            {
                int k = order[first + t]*3;
                for (int j = 0; j < 3; j++)
                {
                    uint v = indices[k+j];
                    if (!local.TryGetValue(v, out uint index))
                    {
                        index = (uint)vertices.Count;
                        vertices.Add((int)v);
                        local.Add(v, index);
                        low = Maths.Min(low, positions[v]);
                        high = Maths.Max(high, positions[v]);
                    }
                    mapped[t*3+j] = index;
                }
            }
            var source = new Float3[vertices.Count];
            for (int j=0; j<vertices.Count; j++) source[j] = positions[vertices[j]];
            result.Add(new BuildCluster
            {
                Verts = source, VertErrors = new float[source.Length], Origins = vertices.ToArray(),
                Indices = mapped, SubMesh = subMesh, Bounds = new AABB(low, high)
            });
        }
        return result;
    }

    // Split at multiples of the triangle budget. A completed group occupies
    // a compact region even if the surface is a wide grid or a curved shell.
    private static void Partition(Float3[] centers, int[] order, float[] keys, int start, int count, int limit)
    {
        if (count <= limit) return;
        Float3 low = centers[order[start]], high = low;
        for (int i = start+1; i < start+count; ++i)
        {
            var point = centers[order[i]];
            low = Maths.Min(low, point);
            high = Maths.Max(high, point);
        }
        Float3 span = high - low;
        int axis = span.X >= MathF.Max(span.Y, span.Z) ? 0 : span.Y >= span.Z ? 1 : 2;
        for (int i = start; i < start + count; ++i)
        {
            var p = centers[order[i]];
            keys[i] = axis == 0 ? p.X : axis == 1 ? p.Y : p.Z;
        }
        Array.Sort(keys, order, start, count);
        int step = ((count + limit - 1) / limit / 2) * limit;
        Partition(centers, order, keys, start, step, limit);
        Partition(centers, order, keys, start + step, count - step, limit);
    }

    // The standard renderer has one parent per cluster. Collapse only triangles
    // that the parent actually replaces. A spatial nearest-parent assignment
    // after a global simplification can both duplicate and omit triangles when
    // the two sides of a boundary make different refinement decisions.
    private static List<BuildCluster>? Reduce(List<BuildCluster> fine, in VirtualGeometryBakeOptions options,
        float cutoff, out List<BuildGroup> groups)
    {
        int n = fine.Count;
        groups = new List<BuildGroup>(n);
        var pairs = new Dictionary<ulong, int>(n * 8);
        var links = new Dictionary<int, int>?[n];
        var consumed = new bool[n];
        var ordered = new List<BuildCluster>(n);
        var parents = new List<BuildCluster>(n);

        // Pair along shared edges, never across a material or split vertex.
        // Interior edges need not remain in the map.
        for (int i = 0; i < n; i++)
        {
            var c = fine[i];
            for (int t = 0; t < c.Indices.Length; t += 3)
            {
                int a = c.Origins[c.Indices[t]];
                int b = c.Origins[c.Indices[t + 1]];
                int d = c.Origins[c.Indices[t + 2]];
                Edge(i, a, b);
                Edge(i, b, d);
                Edge(i, d, a);
            }
        }

        void Edge(int cluster, int a, int b)
        {
            ulong id = (ulong)(uint)Math.Min(a,b) << 32 | (uint)Math.Max(a,b);
            if (!pairs.Remove(id, out int other))
            {
                pairs.Add(id, cluster);
                return;
            }
            if (other == cluster) return;
            var left = links[other] ??= new Dictionary<int,int>();
            var right = links[cluster] ??= new Dictionary<int,int>();
            left.TryGetValue(cluster, out int count);
            left[cluster] = right[other] = count + 1;
        }

        long input = 0, output = 0;
        for (int i = 0; i < n; i++)
        {
            if (consumed[i]) continue;
            int partner = -1, score = 0;
            var neighbors = links[i];
            if (neighbors != null)
            {
                foreach (var pair in neighbors)
                {
                    if (consumed[pair.Key] || pair.Value < score) continue;
                    if (pair.Value == score && pair.Key > partner) continue;
                    partner = pair.Key;
                    score = pair.Value;
                }
            }

            var left = fine[i];
            var right = partner < 0 ? null : fine[partner];
            BuildCluster? parent = right == null ? null : SimplifyRegion(left, right, options, cutoff);
            if (parent == null)
            {
                // A dense boundary can require more than a single parent's
                // capacity. Keep the two ranges independent and try again
                // next level. Never drop excess triangles to fit a cluster.
                right = null;
                parent = SimplifyRegion(left, null, options, cutoff) ?? new BuildCluster {
                    Verts = left.Verts, VertErrors = left.VertErrors, Origins = left.Origins,
                    Indices = left.Indices, SubMesh = left.SubMesh, Error = left.Error, Bounds = left.Bounds
                };
            }
            consumed[i] = true;
            int start = ordered.Count;
            ordered.Add(left);
            if (right != null)
            {
                consumed[partner] = true;
                ordered.Add(right);
            }
            var bounds = right == null ? left.Bounds :
                new AABB(Maths.Min(left.Bounds.Min, right.Bounds.Min), Maths.Max(left.Bounds.Max, right.Bounds.Max));
            float error = Math.Max(left.Error, right?.Error ?? 0f);
            parent.Error = Math.Max(parent.Error, error);
            groups.Add(new BuildGroup {
                ClusterStart = start, ClusterCount = ordered.Count - start,
                ParentCluster = parent, Error = error, Bounds = bounds
            });
            parents.Add(parent);
            input += left.Indices.Length + (right?.Indices.Length ?? 0);
            output += parent.Indices.Length;
        }
        if (output * 10 >= input * 9) return null;
        fine.Clear();
        fine.AddRange(ordered);
        return parents;
    }

    private static BuildCluster? SimplifyRegion(BuildCluster a, BuildCluster? b,
        in VirtualGeometryBakeOptions options, float cutoff)
    {
        int indexCount = a.Indices.Length + (b?.Indices.Length ?? 0);
        int target = Math.Max(1, (int)Math.Round(indexCount / 3 * options.SimplifyRatio));
        if (target > options.ClusterTriangles || target * 3 >= indexCount) return null;
        int capacity = a.Verts.Length + (b?.Verts.Length ?? 0);
        var local = new Dictionary<int, int>(capacity);
        var positions = new Float3[capacity];
        var errors = new float[capacity];
        var origins = new int[capacity];
        var indices = new int[indexCount];
        int write = 0;
        void Append(BuildCluster cluster)
        {
            var remap = new int[cluster.Verts.Length];
            for (int j = 0; j < remap.Length; j++)
            {
                int source = cluster.Origins[j];
                if (!local.TryGetValue(source, out int v))
                {
                    v = local.Count;
                    local.Add(source, v);
                    origins[v] = source;
                    positions[v] = cluster.Verts[j];
                }
                errors[v] = Math.Max(errors[v], cluster.VertErrors[j]);
                remap[j] = v;
            }
            foreach (uint index in cluster.Indices)
                indices[write++] = remap[index];
        }
        Append(a);
        if (b != null) Append(b);
        // Source indices identify welded edges. QEM locks all unmatched
        // boundaries. Cut geometry on either side is therefore identical.
        var mesh = MeshSimplifier.Simplify(positions.AsSpan(0, local.Count), indices, target,
            errors.AsSpan(0, local.Count), cutoff);
        if (mesh.Triangles.Length == 0 || mesh.Triangles.Length > 3 * options.ClusterTriangles ||
            mesh.Triangles.Length >= indexCount) return null;
        int count = mesh.Positions.Length;
        var parent = new BuildCluster
        {
            Verts = mesh.Positions, VertErrors = mesh.VertexErrors, Origins = new int[count],
            Indices = new uint[mesh.Triangles.Length], SubMesh = a.SubMesh
        };
        Float3 min = mesh.Positions[0], max = min;
        for (int j = 0; j < count; j++)
        {
            min = Maths.Min(min, mesh.Positions[j]);
            max = Maths.Max(max, mesh.Positions[j]);
            parent.Origins[j] = origins[mesh.OriginVertices[j]];
            parent.Error = Math.Max(parent.Error, mesh.VertexErrors[j]);
        }
        parent.Bounds = new AABB(min, max);
        // Exact plane fits can still remove edges, UV samples and topology.
        // A zero error would hide the source permanently, even at arbitrary
        // magnification. Allow for four single-precision rounding steps over
        // the region's original extent only on a genuine simplification.
        Float3 extent = b == null ? a.Bounds.Size :
            Maths.Max(a.Bounds.Max, b.Bounds.Max) - Maths.Min(a.Bounds.Min, b.Bounds.Min);
        parent.Error = Math.Max(parent.Error, Float3.Length(extent) * (4f / (1 << 23)));
        for (int j = 0; j < parent.Indices.Length; j++) parent.Indices[j] = (uint)mesh.Triangles[j];
        return parent;
    }

    private static void CommitLevel(List<List<BuildCluster>> levels, List<List<BuildGroup>> groupsPerLevel,
        int level, List<BuildCluster> clusters, List<BuildGroup> groups)
    {
        while (levels.Count <= level) levels.Add(new List<BuildCluster>());
        while (groupsPerLevel.Count <= level) groupsPerLevel.Add(new List<BuildGroup>());

        int blockBase = levels[level].Count;
        levels[level].AddRange(clusters);

        foreach (BuildGroup g in groups)
            g.ClusterStart += blockBase; // level-local → block-local → absolute in Pack

        groupsPerLevel[level].AddRange(groups);
    }

    private static readonly List<BuildGroup> _emptyGroups = new();

    private static VirtualGeometryData Pack(Mesh mesh, Float3[] srcPositions,
        List<List<BuildCluster>> levels, List<List<BuildGroup>> groupsPerLevel,
        int subMeshCount, int sourceTriangles)
    {
        var data = new VirtualGeometryData();

        var allClusters = new List<VirtualGeometryCluster>();
        var allGroups = new List<VirtualGeometryClusterGroup>();
        var lodLevels = new List<VirtualGeometryLodLevel>();

        var positions = new List<Float3>();
        var indices = new List<uint>();

        Float3[]? srcNormals = mesh.HasNormals ? mesh.NormalsForEngine : null;
        Float4[]? srcTangents = mesh.HasTangents ? mesh.TangentsForEngine : null;
        Float2[]? srcUv = mesh.HasUV ? mesh.UVForEngine : null;
        Float2[]? srcUv2 = mesh.HasUV2 ? mesh.UV2ForEngine : null;
        Color[]? srcColors = null;
        if (mesh.HasColors) srcColors = mesh.ColorsForEngine;
        else if (mesh.HasColors32)
        {
            Color32[] c32 = mesh.Colors32ForEngine;
            srcColors = new Color[c32.Length];
            for (int i = 0; i < c32.Length; i++) srcColors[i] = c32[i];
        }

        List<Float3>? normals = srcNormals != null ? new List<Float3>() : null;
        List<Float4>? tangents = srcTangents != null ? new List<Float4>() : null;
        List<Float2>? uv = srcUv != null ? new List<Float2>() : null;
        List<Float2>? uv2 = srcUv2 != null ? new List<Float2>() : null;
        List<Color>? colors = srcColors != null ? new List<Color>() : null;

        for (int level = 0; level < levels.Count; level++)
        {
            int clusterStart = allClusters.Count;
            int groupStart = allGroups.Count;

            for (int c = 0; c < levels[level].Count; c++)
            {
                BuildCluster bc = levels[level][c];
                int vertexStart = positions.Count;
                int indexStart = indices.Count;

                for (int v = 0; v < bc.Verts.Length; v++)
                {
                    int origin = bc.Origins[v];
                    positions.Add(bc.Verts[v]);
                    normals?.Add(srcNormals![origin]);
                    tangents?.Add(srcTangents![origin]);
                    uv?.Add(srcUv![origin]);
                    uv2?.Add(srcUv2![origin]);
                    colors?.Add(srcColors![origin]);
                }
                for (int t = 0; t < bc.Indices.Length; t++)
                    indices.Add((uint)(vertexStart + bc.Indices[t]));

                bc.PackedIndex = allClusters.Count;
                allClusters.Add(new VirtualGeometryCluster
                {
                    Bounds = bc.Bounds,
                    Error = bc.Error,
                    IndexStart = indexStart,
                    IndexCount = bc.Indices.Length,
                    VertexStart = vertexStart,
                    VertexCount = bc.Verts.Length,
                    SubMesh = bc.SubMesh,
                });
            }

            for (int g = 0; g < groupsPerLevel[level].Count; g++)
            {
                BuildGroup bg = groupsPerLevel[level][g];
                allGroups.Add(new VirtualGeometryClusterGroup
                {
                    Bounds = bg.Bounds,
                    Error = bg.Error,
                    ClusterStart = bg.ClusterStart,
                    ClusterCount = bg.ClusterCount,
                    ParentCluster = -1, // resolved after all levels have been packed
                    ParentClusterCount = 1,
                });
            }

            int triangleCount = 0;
            for (int c = 0; c < levels[level].Count; c++)
                triangleCount += levels[level][c].Indices.Length / 3;

            lodLevels.Add(new VirtualGeometryLodLevel
            {
                ClusterStart = clusterStart,
                ClusterCount = levels[level].Count,
                GroupStart = groupStart,
                GroupCount = groupsPerLevel[level].Count,
                TriangleCount = triangleCount,
            });
        }

        // All cluster identities now have final absolute indices. Resolve links after
        // every level and submesh is packed, so no earlier ordering leaks into the data.
        for (int level = 0; level < levels.Count; level++)
        {
            int levelGroupBase = lodLevels[level].GroupStart;
            int levelClusterBase = lodLevels[level].ClusterStart;

            for (int g = 0; g < groupsPerLevel[level].Count; g++)
            {
                BuildGroup bg = groupsPerLevel[level][g];
                int groupAbsolute = levelGroupBase + g;
                bg.ClusterStart += levelClusterBase;
                int parentIndex = bg.ParentCluster.PackedIndex;

                var packed = allGroups[levelGroupBase + g];
                packed.ClusterStart = bg.ClusterStart;
                packed.ParentCluster = parentIndex;
                allGroups[levelGroupBase + g] = packed;

                // Point the parent cluster (level+1) at this group.
                var parent = allClusters[parentIndex];
                parent.ChildGroupsStart = groupAbsolute;
                parent.ChildGroupsCount = 1;
                allClusters[parentIndex] = parent;
            }
        }

        data.Positions = positions.ToArray();
        data.Indices = indices.ToArray();
        data.Clusters = allClusters.ToArray();
        data.Groups = allGroups.ToArray();
        data.Levels = lodLevels.ToArray();
        if (normals != null) data.Normals = normals.ToArray();
        if (tangents != null) data.Tangents = tangents.ToArray();
        if (uv != null) data.UV = uv.ToArray();
        if (uv2 != null) data.UV2 = uv2.ToArray();
        if (colors != null) data.Colors = colors.ToArray();
        data.Bounds = mesh.bounds;
        data.SubMeshCount = subMeshCount;
        data.SourceTriangleCount = sourceTriangles;
        data.SourceVertexCount = srcPositions.Length;
        return data;
    }
}
