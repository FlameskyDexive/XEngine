// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

using XEngine.Vector;

namespace XEngine.Runtime.Rendering;

/// <summary>World-space ray used by the software Surface Cache tracer.</summary>
public readonly struct SurfaceCacheRay
{
    public readonly Float3 Origin;
    public readonly Float3 Direction;
    public readonly float MinDistance;
    public readonly float MaxDistance;

    public SurfaceCacheRay(Float3 origin, Float3 direction, float minDistance = 0.001f, float maxDistance = float.PositiveInfinity)
    {
        Origin = origin;
        Direction = Float3.NormalizeSafe(direction, Float3.UnitZ);
        MinDistance = minDistance;
        MaxDistance = maxDistance;
    }
}

/// <summary>Material-independent result of a Surface Cache ray query.</summary>
public readonly struct SurfaceCacheHit
{
    public readonly int InstanceId;
    public readonly int TriangleIndex;
    public readonly float Distance;
    public readonly float BarycentricU;
    public readonly float BarycentricV;
    public readonly Float3 Position;
    public readonly Float3 Normal;
    public readonly Float3 Albedo;
    public readonly Float3 Emission;
    public readonly bool AlphaClip;

    public SurfaceCacheHit(int instanceId, int triangleIndex, float distance, float u, float v,
        Float3 position, Float3 normal, Float3 albedo, Float3 emission, bool alphaClip)
    {
        InstanceId = instanceId;
        TriangleIndex = triangleIndex;
        Distance = distance;
        BarycentricU = u;
        BarycentricV = v;
        Position = position;
        Normal = normal;
        Albedo = albedo;
        Emission = emission;
        AlphaClip = alphaClip;
    }
}

/// <summary>
/// Backend-neutral scene geometry contract for Surface Cache GI. Maintains shared per-mesh BLAS
/// trees and a world-space TLAS BVH for fast local-space ray traversal on CPU and direct GPU
/// compute BVH upload.
/// </summary>
public sealed class SurfaceCacheRayScene : IDisposable
{
    internal struct BvhNode
    {
        public Float3 Min;
        public Float3 Max;
        public int Left;
        public int Right;
        public int First;
        public int Count;
        public readonly bool IsLeaf => Count != 0;
    }

    internal sealed class MeshBlas
    {
        public readonly Float3[] Vertices;
        public readonly uint[] Indices;
        public readonly BvhNode[] Nodes;
        public readonly int[] Order;
        public readonly Float3 LocalMin;
        public readonly Float3 LocalMax;
        public readonly int TriangleCount;

        public MeshBlas(Float3[] vertices, uint[] indices, BvhNode[] nodes, int[] order,
            Float3 localMin, Float3 localMax, int triangleCount)
        {
            Vertices = vertices;
            Indices = indices;
            Nodes = nodes;
            Order = order;
            LocalMin = localMin;
            LocalMax = localMax;
            TriangleCount = triangleCount;
        }
    }

    internal sealed class Instance
    {
        public int Id;
        public MeshBlas Blas = null!;
        public Float3[] Vertices = Array.Empty<Float3>();
        public uint[] Indices = Array.Empty<uint>();
        public Float3 Albedo;
        public Float3 Emission;
        public bool AlphaClip;
        public float Opacity;
        public float AlphaClipThreshold;
        public Float4x4 LocalToWorld;
        public Float4x4 WorldToLocal;
        public Float3 WorldToLocalOrigin;
        public Float3 WorldMin;
        public Float3 WorldMax;
        public bool IsIdentity;
        public bool HasValidInverse;
        public uint GeometryVersion;
        public uint LastSync;
        public bool Dirty;

        public bool IsOpaqueForRay => !AlphaClip || Opacity >= AlphaClipThreshold;
    }

    // Shared BLAS cache keyed by the mesh's vertex array reference (GC-collected automatically when
    // meshes unload). Supports multiple index buffers sharing one vertex buffer (submeshes).
    private sealed class BlasCacheBucket
    {
        public readonly object SyncRoot = new();
        public readonly List<MeshBlas> Entries = new(2);
    }

    private static readonly ConditionalWeakTable<Float3[], BlasCacheBucket> s_sharedBlasCache = new();

    private readonly Dictionary<int, Instance> _instances = new();
    private Instance[] _tlasInstances = Array.Empty<Instance>();
    private BvhNode[] _tlasNodes = Array.Empty<BvhNode>();
    private SurfaceCacheGpuBvh? _gpuBvh;
    private bool _tlasDirty = true;
    private uint _tlasVersion;
    private bool _disposed;
    private uint _syncGeneration;

    public int InstanceCount => _instances.Count;
    internal uint TlasVersion => _tlasVersion;
    internal Instance[] TlasInstances => _tlasInstances;
    internal BvhNode[] TlasNodes => _tlasNodes;
    internal SurfaceCacheGpuBvh GetOrCreateGpuBvh()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _gpuBvh ??= new SurfaceCacheGpuBvh();
    }

    public bool ContainsInstance(int instanceId) => _instances.ContainsKey(instanceId);

    public void BeginInstanceSync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _syncGeneration = _syncGeneration == uint.MaxValue ? 1 : _syncGeneration + 1;
    }

    public void EndInstanceSync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_syncGeneration == 0) return;
        List<int>? stale = null;
        foreach ((int id, Instance instance) in _instances)
        {
            if (instance.LastSync == _syncGeneration) continue;
            stale ??= new List<int>();
            stale.Add(id);
        }
        if (stale == null) return;
        for (int i = 0; i < stale.Count; i++) _instances.Remove(stale[i]);
        MarkTlasDirty();
    }

    public void AddOrUpdateInstance(int instanceId, ReadOnlySpan<Float3> vertices, ReadOnlySpan<uint> indices,
        Float3 albedo, Float3 emission = default, bool alphaClip = false)
        => AddOrUpdateInstance(instanceId, vertices, indices, Float4x4.Identity, albedo, emission, alphaClip, 0.5f, 1f);

    public void AddOrUpdateInstance(int instanceId, Float3[] vertices, uint[] indices, in Float4x4 localToWorld,
        Float3 albedo, Float3 emission = default, bool alphaClip = false, float alphaClipThreshold = 0.5f,
        float opacity = 1f)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (instanceId < 0) throw new ArgumentOutOfRangeException(nameof(instanceId));
        if (vertices == null || indices == null || vertices.Length == 0 || indices.Length < 3 || indices.Length % 3 != 0)
            throw new ArgumentException("Surface Cache geometry needs vertices and a triangle-aligned index buffer.");
        float clampedOpacity = Math.Clamp(opacity, 0f, 1f);
        float clampedThreshold = Math.Clamp(alphaClipThreshold, 0f, 1f);
        if (_instances.TryGetValue(instanceId, out Instance? existing)
            && ReferenceEquals(existing.Vertices, vertices) && ReferenceEquals(existing.Indices, indices))
        {
            bool transformChanged = !existing.LocalToWorld.Equals(localToWorld);
            bool prevVisible = existing.IsOpaqueForRay;
            bool materialChanged = existing.Albedo != albedo || existing.Emission != emission
                || existing.AlphaClip != alphaClip || existing.Opacity != clampedOpacity
                || existing.AlphaClipThreshold != clampedThreshold;
            if (transformChanged)
                UpdateInstanceTransformCore(existing, in localToWorld);
            existing.Albedo = albedo;
            existing.Emission = emission;
            existing.AlphaClip = alphaClip;
            existing.Opacity = clampedOpacity;
            existing.AlphaClipThreshold = clampedThreshold;
            existing.LastSync = _syncGeneration;
            if (transformChanged || materialChanged)
            {
                existing.GeometryVersion = existing.GeometryVersion == uint.MaxValue ? 1 : existing.GeometryVersion + 1;
                existing.Dirty = true;
                if (transformChanged || prevVisible != existing.IsOpaqueForRay)
                    MarkTlasDirty();
                else
                    MarkRayDataChanged();
            }
            return;
        }
        MeshBlas blas = GetOrBuildSharedBlas(vertices, indices);
        AddOrUpdateInstanceCore(instanceId, blas, vertices, indices, in localToWorld, albedo, emission,
            alphaClip, clampedThreshold, clampedOpacity);
    }

    /// <summary>Updates a deformed vertex stream while retaining the instance-owned arrays and BLAS.
    /// The caller may reuse <paramref name="vertices"/> as a scratch buffer between frames.</summary>
    public void AddOrUpdateDeformedInstance(int instanceId, Float3[] vertices, uint[] indices,
        in Float4x4 localToWorld, Float3 albedo, Float3 emission, bool alphaClip,
        float alphaClipThreshold = 0.5f, float opacity = 1f)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (instanceId < 0) throw new ArgumentOutOfRangeException(nameof(instanceId));
        if (vertices == null || indices == null || vertices.Length == 0 || indices.Length < 3 || indices.Length % 3 != 0)
            throw new ArgumentException("Surface Cache geometry needs vertices and a triangle-aligned index buffer.");
        float clampedOpacity = Math.Clamp(opacity, 0f, 1f);
        float clampedThreshold = Math.Clamp(alphaClipThreshold, 0f, 1f);
        if (!_instances.TryGetValue(instanceId, out Instance? existing)
            || existing.Vertices.Length != vertices.Length || !ReferenceEquals(existing.Indices, indices))
        {
            Float3[] ownedVertices = (Float3[])vertices.Clone();
            MeshBlas privateBlas = BuildBlas(ownedVertices, indices);
            AddOrUpdateInstanceCore(instanceId, privateBlas, ownedVertices, indices, in localToWorld, albedo, emission,
                alphaClip, clampedThreshold, clampedOpacity);
            return;
        }

        bool geometryChanged = false;
        for (int i = 0; i < vertices.Length; i++)
        {
            if (existing.Vertices[i] == vertices[i]) continue;
            geometryChanged = true;
            break;
        }
        bool transformChanged = !existing.LocalToWorld.Equals(localToWorld);
        bool prevVisible = existing.IsOpaqueForRay;
        bool materialChanged = existing.Albedo != albedo || existing.Emission != emission
            || existing.AlphaClip != alphaClip || existing.Opacity != clampedOpacity
            || existing.AlphaClipThreshold != clampedThreshold;
        if (geometryChanged)
        {
            Array.Copy(vertices, existing.Vertices, vertices.Length);
            existing.Blas = BuildBlas(existing.Vertices, indices);
        }
        if (geometryChanged || transformChanged)
            UpdateInstanceTransformCore(existing, in localToWorld);
        existing.Albedo = albedo;
        existing.Emission = emission;
        existing.AlphaClip = alphaClip;
        existing.Opacity = clampedOpacity;
        existing.AlphaClipThreshold = clampedThreshold;
        existing.LastSync = _syncGeneration;
        if (geometryChanged || materialChanged || transformChanged)
        {
            existing.GeometryVersion = existing.GeometryVersion == uint.MaxValue ? 1 : existing.GeometryVersion + 1;
            existing.Dirty = true;
            if (geometryChanged || transformChanged || prevVisible != existing.IsOpaqueForRay)
                MarkTlasDirty();
            else
                MarkRayDataChanged();
        }
    }

    /// <summary>Adds or replaces one mesh instance in local space with its current world transform.</summary>
    public void AddOrUpdateInstance(int instanceId, ReadOnlySpan<Float3> vertices, ReadOnlySpan<uint> indices,
        Float4x4 localToWorld, Float3 albedo, Float3 emission = default, bool alphaClip = false,
        float alphaClipThreshold = 0.5f, float opacity = 1f)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (instanceId < 0) throw new ArgumentOutOfRangeException(nameof(instanceId));
        if (vertices.Length == 0 || indices.Length < 3 || indices.Length % 3 != 0)
            throw new ArgumentException("Surface Cache geometry needs vertices and a triangle-aligned index buffer.");

        Float3[] vertCopy = vertices.ToArray();
        uint[] idxCopy = indices.ToArray();
        MeshBlas blas = BuildBlas(vertCopy, idxCopy);
        AddOrUpdateInstanceCore(instanceId, blas, vertCopy, idxCopy, in localToWorld, albedo, emission,
            alphaClip, Math.Clamp(alphaClipThreshold, 0f, 1f), Math.Clamp(opacity, 0f, 1f));
    }

    private void AddOrUpdateInstanceCore(int instanceId, MeshBlas blas, Float3[] vertices, uint[] indices,
        in Float4x4 localToWorld, Float3 albedo, Float3 emission, bool alphaClip, float alphaClipThreshold, float opacity)
    {
        var instance = new Instance
        {
            Id = instanceId,
            Blas = blas,
            Vertices = vertices,
            Indices = indices,
            Albedo = albedo,
            Emission = emission,
            AlphaClip = alphaClip,
            Opacity = opacity,
            AlphaClipThreshold = alphaClipThreshold,
            GeometryVersion = _instances.TryGetValue(instanceId, out var prior) && prior.GeometryVersion != uint.MaxValue
                ? prior.GeometryVersion + 1 : 1,
            LastSync = _syncGeneration,
            Dirty = true,
        };
        UpdateInstanceTransformCore(instance, in localToWorld);
        _instances[instanceId] = instance;
        MarkTlasDirty();
    }

    private static void UpdateInstanceTransformCore(Instance instance, in Float4x4 localToWorld)
    {
        instance.LocalToWorld = localToWorld;
        instance.IsIdentity = localToWorld.Equals(Float4x4.Identity);
        if (instance.IsIdentity)
        {
            instance.WorldToLocal = Float4x4.Identity;
            instance.WorldToLocalOrigin = Float3.Zero;
            instance.HasValidInverse = true;
            instance.WorldMin = instance.Blas.LocalMin;
            instance.WorldMax = instance.Blas.LocalMax;
            return;
        }

        Float4x4 inv = localToWorld.Invert();
        bool valid = float.IsFinite(inv.c0.X) && float.IsFinite(inv.c1.Y)
            && float.IsFinite(inv.c2.Z) && float.IsFinite(inv.c3.W);
        instance.WorldToLocal = inv;
        instance.HasValidInverse = valid;
        instance.WorldToLocalOrigin = valid ? Float4x4.TransformPoint(Float3.Zero, inv) : Float3.Zero;

        AABB worldAabb = new AABB(instance.Blas.LocalMin, instance.Blas.LocalMax).TransformBy(localToWorld);
        instance.WorldMin = worldAabb.Min;
        instance.WorldMax = worldAabb.Max;
    }

    /// <summary>Updates only an instance transform; topology and its BLAS remain resident.</summary>
    public bool UpdateInstanceTransform(int instanceId, in Float4x4 localToWorld)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_instances.TryGetValue(instanceId, out Instance? instance)) return false;
        UpdateInstanceTransformCore(instance, in localToWorld);
        instance.GeometryVersion = instance.GeometryVersion == uint.MaxValue ? 1 : instance.GeometryVersion + 1;
        instance.Dirty = true;
        MarkTlasDirty();
        return true;
    }

    public bool UpdateInstanceMaterial(int instanceId, Float3 albedo, Float3 emission, bool alphaClip,
        float alphaClipThreshold = 0.5f, float opacity = 1f)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_instances.TryGetValue(instanceId, out Instance? instance)) return false;
        bool prevVisible = instance.IsOpaqueForRay;
        instance.Albedo = albedo;
        instance.Emission = emission;
        instance.AlphaClip = alphaClip;
        instance.AlphaClipThreshold = Math.Clamp(alphaClipThreshold, 0f, 1f);
        instance.Opacity = Math.Clamp(opacity, 0f, 1f);
        instance.GeometryVersion = instance.GeometryVersion == uint.MaxValue ? 1 : instance.GeometryVersion + 1;
        instance.Dirty = true;
        if (prevVisible != instance.IsOpaqueForRay)
            MarkTlasDirty();
        else
            MarkRayDataChanged();
        return true;
    }

    public bool TryGetGeometryVersion(int instanceId, out uint version)
    {
        if (_instances.TryGetValue(instanceId, out Instance? instance)) { version = instance.GeometryVersion; return true; }
        version = 0;
        return false;
    }

    public bool RemoveInstance(int instanceId)
    {
        if (!_instances.Remove(instanceId)) return false;
        MarkTlasDirty();
        return true;
    }

    /// <summary>
    /// Ensures the top-level acceleration structure is up to date. Call once on the main thread
    /// before issuing parallel read-only <see cref="TryTrace"/> / <see cref="IsOccluded"/> queries.
    /// </summary>
    public void EnsureTlasBuilt()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_tlasDirty) return;
        RebuildTlas();
    }

    public bool TryTrace(in SurfaceCacheRay ray, out SurfaceCacheHit hit)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_tlasDirty) RebuildTlas();
        return TraceInternal(in ray, anyHit: false, out hit);
    }

    public bool IsOccluded(in SurfaceCacheRay ray)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_tlasDirty) RebuildTlas();
        return TraceInternal(in ray, anyHit: true, out _);
    }

    public void Dispose()
    {
        _instances.Clear();
        _tlasInstances = Array.Empty<Instance>();
        _tlasNodes = Array.Empty<BvhNode>();
        _gpuBvh?.Dispose();
        _gpuBvh = null;
        _tlasDirty = true;
        _disposed = true;
    }

    private void MarkTlasDirty()
    {
        _tlasDirty = true;
        MarkRayDataChanged();
    }

    // Material-only changes invalidate the GPU instance table and lighting hash but need
    // no spatial rebuild. The CPU TLAS already points to the updated Instance.
    private void MarkRayDataChanged() => _tlasVersion = _tlasVersion == uint.MaxValue ? 1 : _tlasVersion + 1;

    private static MeshBlas GetOrBuildSharedBlas(Float3[] vertices, uint[] indices)
    {
        BlasCacheBucket bucket = s_sharedBlasCache.GetOrCreateValue(vertices);
        lock (bucket.SyncRoot)
        {
            List<MeshBlas> entries = bucket.Entries;
            for (int i = 0; i < entries.Count; i++)
            {
                if (ReferenceEquals(entries[i].Indices, indices))
                    return entries[i];
            }
            MeshBlas built = BuildBlas(vertices, indices);
            entries.Add(built);
            return built;
        }
    }

    private void RebuildTlas()
    {
        int total = _instances.Count;
        if (total == 0)
        {
            _tlasInstances = Array.Empty<Instance>();
            _tlasNodes = Array.Empty<BvhNode>();
            _tlasDirty = false;
            return;
        }

        // Gather only ray-visible instances with non-empty BLAS and valid inverse transforms.
        var active = new Instance[total];
        int count = 0;
        foreach (Instance inst in _instances.Values)
        {
            if (inst.HasValidInverse && inst.IsOpaqueForRay && inst.Blas.Nodes.Length > 0)
                active[count++] = inst;
        }

        if (count == 0)
        {
            _tlasInstances = Array.Empty<Instance>();
            _tlasNodes = Array.Empty<BvhNode>();
            _tlasDirty = false;
            return;
        }

        if (count != active.Length)
            Array.Resize(ref active, count);

        Float3[] centroids = ArrayPool<Float3>.Shared.Rent(count);
        try
        {
            for (int i = 0; i < count; i++)
                centroids[i] = (active[i].WorldMin + active[i].WorldMax) * 0.5f;

            var nodes = new List<BvhNode>(count * 2);
            BuildTlasNode(active, centroids, nodes, 0, count);
            _tlasInstances = active;
            _tlasNodes = nodes.ToArray();
            _tlasDirty = false;
        }
        finally
        {
            ArrayPool<Float3>.Shared.Return(centroids);
        }
    }

    private static int BuildTlasNode(Instance[] instances, Float3[] centroids, List<BvhNode> nodes, int first, int count)
    {
        Float3 min = new(float.PositiveInfinity);
        Float3 max = new(float.NegativeInfinity);
        Float3 cmin = new(float.PositiveInfinity);
        Float3 cmax = new(float.NegativeInfinity);
        int end = first + count;
        for (int i = first; i < end; i++)
        {
            Instance inst = instances[i];
            Expand(ref min, ref max, inst.WorldMin);
            Expand(ref min, ref max, inst.WorldMax);
            Expand(ref cmin, ref cmax, centroids[i]);
        }

        int nodeIndex = nodes.Count;
        nodes.Add(default);
        if (count <= 2)
        {
            nodes[nodeIndex] = new BvhNode { Min = min, Max = max, First = first, Count = count };
            return nodeIndex;
        }

        Float3 extent = cmax - cmin;
        int axis = extent.X >= extent.Y && extent.X >= extent.Z ? 0 : extent.Y >= extent.Z ? 1 : 2;
        float axisExtent = axis == 0 ? extent.X : axis == 1 ? extent.Y : extent.Z;
        int mid;
        if (axisExtent <= 1e-6f)
        {
            mid = first + (count >> 1);
        }
        else
        {
            float split = ((axis == 0 ? cmin.X : axis == 1 ? cmin.Y : cmin.Z)
                + (axis == 0 ? cmax.X : axis == 1 ? cmax.Y : cmax.Z)) * 0.5f;
            int left = first;
            int right = end - 1;
            while (left <= right)
            {
                float val = GetAxis(centroids[left], axis);
                if (val < split)
                {
                    left++;
                }
                else
                {
                    (instances[left], instances[right]) = (instances[right], instances[left]);
                    (centroids[left], centroids[right]) = (centroids[right], centroids[left]);
                    right--;
                }
            }
            mid = left;
            if (mid <= first || mid >= end)
                mid = first + (count >> 1);
        }

        int leftNode = BuildTlasNode(instances, centroids, nodes, first, mid - first);
        int rightNode = BuildTlasNode(instances, centroids, nodes, mid, end - mid);
        nodes[nodeIndex] = new BvhNode { Min = min, Max = max, Left = leftNode, Right = rightNode };
        return nodeIndex;
    }

    private bool TraceInternal(in SurfaceCacheRay ray, bool anyHit, out SurfaceCacheHit hit)
    {
        hit = default;
        BvhNode[] tlasNodes = _tlasNodes;
        if (tlasNodes.Length == 0)
            return false;

        Float3 rayOrigin = ray.Origin;
        Float3 rayDir = ray.Direction;
        Float3 worldInvDir = ComputeSafeInvDir(rayDir);
        float tMin = ray.MinDistance;
        float closest = ray.MaxDistance;

        if (!IntersectsAabb(tlasNodes[0].Min, tlasNodes[0].Max, rayOrigin, worldInvDir, tMin, closest, out _))
            return false;

        Instance? hitInstance = null;
        int hitTriangle = -1;
        float hitU = 0f, hitV = 0f;

        Span<int> tlasStack = stackalloc int[64];
        Span<int> blasStack = stackalloc int[64];
        int tlasSp = 1;
        tlasStack[0] = 0;

        while (tlasSp > 0)
        {
            BvhNode tNode = tlasNodes[tlasStack[--tlasSp]];
            if (tNode.IsLeaf)
            {
                int instEnd = tNode.First + tNode.Count;
                for (int ii = tNode.First; ii < instEnd; ii++)
                {
                    Instance instance = _tlasInstances[ii];
                    if (!IntersectsAabb(instance.WorldMin, instance.WorldMax, rayOrigin, worldInvDir, tMin, closest, out _))
                        continue;

                    if (TraceInstanceBlas(instance, rayOrigin, rayDir, tMin, ref closest, anyHit, blasStack,
                            out int tri, out float u, out float v))
                    {
                        if (anyHit)
                            return true;
                        hitInstance = instance;
                        hitTriangle = tri;
                        hitU = u;
                        hitV = v;
                    }
                }
                continue;
            }

            int leftIdx = tNode.Left;
            int rightIdx = tNode.Right;
            bool hitLeft = IntersectsAabb(tlasNodes[leftIdx].Min, tlasNodes[leftIdx].Max,
                rayOrigin, worldInvDir, tMin, closest, out float tLeft);
            bool hitRight = IntersectsAabb(tlasNodes[rightIdx].Min, tlasNodes[rightIdx].Max,
                rayOrigin, worldInvDir, tMin, closest, out float tRight);

            if (hitLeft && hitRight)
            {
                if (tlasSp + 2 > tlasStack.Length) continue;
                // Push farther child first so the nearer child pops first and tightens `closest` early.
                if (tLeft <= tRight)
                {
                    tlasStack[tlasSp++] = rightIdx;
                    tlasStack[tlasSp++] = leftIdx;
                }
                else
                {
                    tlasStack[tlasSp++] = leftIdx;
                    tlasStack[tlasSp++] = rightIdx;
                }
            }
            else if (hitLeft)
            {
                if (tlasSp < tlasStack.Length) tlasStack[tlasSp++] = leftIdx;
            }
            else if (hitRight)
            {
                if (tlasSp < tlasStack.Length) tlasStack[tlasSp++] = rightIdx;
            }
        }

        if (hitInstance == null)
            return false;

        int baseIndex = hitTriangle * 3;
        Float3 lv0 = hitInstance.Vertices[(int)hitInstance.Indices[baseIndex]];
        Float3 lv1 = hitInstance.Vertices[(int)hitInstance.Indices[baseIndex + 1]];
        Float3 lv2 = hitInstance.Vertices[(int)hitInstance.Indices[baseIndex + 2]];
        Float3 wv0, wv1, wv2;
        if (hitInstance.IsIdentity)
        {
            wv0 = lv0; wv1 = lv1; wv2 = lv2;
        }
        else
        {
            wv0 = Float4x4.TransformPoint(lv0, hitInstance.LocalToWorld);
            wv1 = Float4x4.TransformPoint(lv1, hitInstance.LocalToWorld);
            wv2 = Float4x4.TransformPoint(lv2, hitInstance.LocalToWorld);
        }
        Float3 position = rayOrigin + rayDir * closest;
        Float3 normal = Float3.NormalizeSafe(Float3.Cross(wv1 - wv0, wv2 - wv0), Float3.UnitY);
        hit = new SurfaceCacheHit(hitInstance.Id, hitTriangle, closest, hitU, hitV, position, normal,
            hitInstance.Albedo, hitInstance.Emission, hitInstance.AlphaClip);
        return true;
    }

    private static bool TraceInstanceBlas(Instance instance, Float3 worldOrigin, Float3 worldDir,
        float tMin, ref float closest, bool anyHit, Span<int> stack,
        out int hitTriangle, out float hitU, out float hitV)
    {
        hitTriangle = -1;
        hitU = 0f;
        hitV = 0f;

        Float3 localOrigin;
        Float3 localDir;
        if (instance.IsIdentity)
        {
            localOrigin = worldOrigin;
            localDir = worldDir;
        }
        else
        {
            localOrigin = Float4x4.TransformPoint(worldOrigin, instance.WorldToLocal);
            // Keep localDir unnormalized so the parametric hit distance `t` matches world-space `t`
            // exactly even under non-uniform scaling.
            localDir = Float4x4.TransformPoint(worldDir, instance.WorldToLocal) - instance.WorldToLocalOrigin;
        }

        Float3 localInvDir = ComputeSafeInvDir(localDir);
        MeshBlas blas = instance.Blas;
        BvhNode[] nodes = blas.Nodes;
        if (!IntersectsAabb(nodes[0].Min, nodes[0].Max, localOrigin, localInvDir, tMin, closest, out _))
            return false;

        Float3[] verts = blas.Vertices;
        uint[] inds = blas.Indices;
        int[] order = blas.Order;
        bool found = false;

        int sp = 1;
        stack[0] = 0;

        while (sp > 0)
        {
            BvhNode node = nodes[stack[--sp]];
            if (node.IsLeaf)
            {
                int end = node.First + node.Count;
                for (int oi = node.First; oi < end; oi++)
                {
                    int tri = order[oi];
                    int b = tri * 3;
                    Float3 v0 = verts[(int)inds[b]];
                    Float3 v1 = verts[(int)inds[b + 1]];
                    Float3 v2 = verts[(int)inds[b + 2]];
                    if (!IntersectTriangleLocal(localOrigin, localDir, tMin, closest, v0, v1, v2,
                            out float dist, out float u, out float v))
                        continue;
                    if (anyHit)
                        return true;
                    closest = dist;
                    hitTriangle = tri;
                    hitU = u;
                    hitV = v;
                    found = true;
                }
                continue;
            }

            int leftIdx = node.Left;
            int rightIdx = node.Right;
            bool hitLeft = IntersectsAabb(nodes[leftIdx].Min, nodes[leftIdx].Max,
                localOrigin, localInvDir, tMin, closest, out float tLeft);
            bool hitRight = IntersectsAabb(nodes[rightIdx].Min, nodes[rightIdx].Max,
                localOrigin, localInvDir, tMin, closest, out float tRight);

            if (hitLeft && hitRight)
            {
                if (sp + 2 > stack.Length) continue;
                if (tLeft <= tRight)
                {
                    stack[sp++] = rightIdx;
                    stack[sp++] = leftIdx;
                }
                else
                {
                    stack[sp++] = leftIdx;
                    stack[sp++] = rightIdx;
                }
            }
            else if (hitLeft)
            {
                if (sp < stack.Length) stack[sp++] = leftIdx;
            }
            else if (hitRight)
            {
                if (sp < stack.Length) stack[sp++] = rightIdx;
            }
        }

        return found;
    }

    private static MeshBlas BuildBlas(Float3[] vertices, uint[] indices)
    {
        int triangleCount = indices.Length / 3;
        int[] order = new int[triangleCount];
        Float3[] centroids = ArrayPool<Float3>.Shared.Rent(triangleCount);
        Float3[] triMins = ArrayPool<Float3>.Shared.Rent(triangleCount);
        Float3[] triMaxs = ArrayPool<Float3>.Shared.Rent(triangleCount);
        try
        {
            const float inv3 = 1f / 3f;
            for (int t = 0; t < triangleCount; t++)
            {
                order[t] = t;
                int b = t * 3;
                Float3 v0 = vertices[(int)indices[b]];
                Float3 v1 = vertices[(int)indices[b + 1]];
                Float3 v2 = vertices[(int)indices[b + 2]];
                centroids[t] = (v0 + v1 + v2) * inv3;
                triMins[t] = new Float3(
                    MathF.Min(v0.X, MathF.Min(v1.X, v2.X)),
                    MathF.Min(v0.Y, MathF.Min(v1.Y, v2.Y)),
                    MathF.Min(v0.Z, MathF.Min(v1.Z, v2.Z)));
                triMaxs[t] = new Float3(
                    MathF.Max(v0.X, MathF.Max(v1.X, v2.X)),
                    MathF.Max(v0.Y, MathF.Max(v1.Y, v2.Y)),
                    MathF.Max(v0.Z, MathF.Max(v1.Z, v2.Z)));
            }

            var nodes = new List<BvhNode>(Math.Max(triangleCount * 2, 1));
            BuildBlasNode(order, centroids, triMins, triMaxs, nodes, 0, triangleCount, 0);
            BvhNode[] nodeArray = nodes.ToArray();
            Float3 localMin = nodeArray.Length > 0 ? nodeArray[0].Min : Float3.Zero;
            Float3 localMax = nodeArray.Length > 0 ? nodeArray[0].Max : Float3.Zero;
            return new MeshBlas(vertices, indices, nodeArray, order, localMin, localMax, triangleCount);
        }
        finally
        {
            ArrayPool<Float3>.Shared.Return(centroids);
            ArrayPool<Float3>.Shared.Return(triMins);
            ArrayPool<Float3>.Shared.Return(triMaxs);
        }
    }

    private static int BuildBlasNode(int[] order, Float3[] centroids, Float3[] triMins, Float3[] triMaxs,
        List<BvhNode> nodes, int first, int count, int depth)
    {
        Float3 min = new(float.PositiveInfinity);
        Float3 max = new(float.NegativeInfinity);
        Float3 cmin = new(float.PositiveInfinity);
        Float3 cmax = new(float.NegativeInfinity);
        int end = first + count;
        for (int i = first; i < end; i++)
        {
            int tri = order[i];
            Expand(ref min, ref max, triMins[tri]);
            Expand(ref min, ref max, triMaxs[tri]);
            Expand(ref cmin, ref cmax, centroids[tri]);
        }

        int nodeIndex = nodes.Count;
        nodes.Add(default);
        if (count <= 4 || depth >= 48)
        {
            nodes[nodeIndex] = new BvhNode { Min = min, Max = max, First = first, Count = count };
            return nodeIndex;
        }

        Float3 extent = cmax - cmin;
        int axis = extent.X >= extent.Y && extent.X >= extent.Z ? 0 : extent.Y >= extent.Z ? 1 : 2;
        float axisExtent = axis == 0 ? extent.X : axis == 1 ? extent.Y : extent.Z;
        int mid;
        if (axisExtent <= 1e-6f)
        {
            mid = first + (count >> 1);
        }
        else
        {
            float split = ((axis == 0 ? cmin.X : axis == 1 ? cmin.Y : cmin.Z)
                + (axis == 0 ? cmax.X : axis == 1 ? cmax.Y : cmax.Z)) * 0.5f;
            int left = first;
            int right = end - 1;
            while (left <= right)
            {
                float val = GetAxis(centroids[order[left]], axis);
                if (val < split)
                {
                    left++;
                }
                else
                {
                    (order[left], order[right]) = (order[right], order[left]);
                    right--;
                }
            }
            mid = left;
            if (mid <= first || mid >= end)
                mid = first + (count >> 1);
        }

        int leftNode = BuildBlasNode(order, centroids, triMins, triMaxs, nodes, first, mid - first, depth + 1);
        int rightNode = BuildBlasNode(order, centroids, triMins, triMaxs, nodes, mid, end - mid, depth + 1);
        nodes[nodeIndex] = new BvhNode { Min = min, Max = max, Left = leftNode, Right = rightNode };
        return nodeIndex;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float GetAxis(in Float3 v, int axis) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Expand(ref Float3 min, ref Float3 max, in Float3 p)
    {
        if (p.X < min.X) min.X = p.X;
        if (p.Y < min.Y) min.Y = p.Y;
        if (p.Z < min.Z) min.Z = p.Z;
        if (p.X > max.X) max.X = p.X;
        if (p.Y > max.Y) max.Y = p.Y;
        if (p.Z > max.Z) max.Z = p.Z;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Float3 ComputeSafeInvDir(in Float3 dir)
    {
        const float eps = 1e-12f;
        float ix = MathF.Abs(dir.X) > eps ? 1f / dir.X : (dir.X < 0f ? -1e12f : 1e12f);
        float iy = MathF.Abs(dir.Y) > eps ? 1f / dir.Y : (dir.Y < 0f ? -1e12f : 1e12f);
        float iz = MathF.Abs(dir.Z) > eps ? 1f / dir.Z : (dir.Z < 0f ? -1e12f : 1e12f);
        return new Float3(ix, iy, iz);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IntersectsAabb(in Float3 min, in Float3 max, in Float3 origin, in Float3 invDir,
        float tMin, float tMax, out float tEnter)
    {
        float tx1 = (min.X - origin.X) * invDir.X;
        float tx2 = (max.X - origin.X) * invDir.X;
        float t0 = MathF.Max(tMin, MathF.Min(tx1, tx2));
        float t1 = MathF.Min(tMax, MathF.Max(tx1, tx2));

        float ty1 = (min.Y - origin.Y) * invDir.Y;
        float ty2 = (max.Y - origin.Y) * invDir.Y;
        t0 = MathF.Max(t0, MathF.Min(ty1, ty2));
        t1 = MathF.Min(t1, MathF.Max(ty1, ty2));

        float tz1 = (min.Z - origin.Z) * invDir.Z;
        float tz2 = (max.Z - origin.Z) * invDir.Z;
        t0 = MathF.Max(t0, MathF.Min(tz1, tz2));
        t1 = MathF.Min(t1, MathF.Max(tz1, tz2));

        tEnter = t0;
        return t1 >= t0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IntersectTriangleLocal(in Float3 origin, in Float3 dir, float tMin, float closest,
        in Float3 v0, in Float3 v1, in Float3 v2, out float distance, out float u, out float v)
    {
        Float3 e1 = v1 - v0;
        Float3 e2 = v2 - v0;
        Float3 p = Float3.Cross(dir, e2);
        float det = Float3.Dot(e1, p);
        if (MathF.Abs(det) < 1e-9f) { distance = u = v = 0f; return false; }
        float inv = 1f / det;
        Float3 t = origin - v0;
        u = Float3.Dot(t, p) * inv;
        if (u < 0f || u > 1f) { distance = 0f; v = 0f; return false; }
        Float3 q = Float3.Cross(t, e1);
        v = Float3.Dot(dir, q) * inv;
        if (v < 0f || u + v > 1f) { distance = 0f; return false; }
        distance = Float3.Dot(e2, q) * inv;
        return distance >= tMin && distance < closest;
    }
}
