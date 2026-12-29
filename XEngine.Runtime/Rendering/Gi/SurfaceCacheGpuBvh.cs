// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering;

/// <summary>Compact 32-byte GPU BVH node shared by TLAS and BLAS trees.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct SurfaceCacheGpuBvhNode
{
    // xyz = min, w = asfloat(isLeaf ? -(first + 1) : left)
    public Float4 MinLeft;
    // xyz = max, w = asfloat(isLeaf ? count : right)
    public Float4 MaxRight;

    public static SurfaceCacheGpuBvhNode FromCpuNode(in SurfaceCacheRayScene.BvhNode node)
    {
        int leftOrFirst = node.IsLeaf ? -(node.First + 1) : node.Left;
        int rightOrCount = node.IsLeaf ? node.Count : node.Right;
        return new SurfaceCacheGpuBvhNode
        {
            MinLeft = new Float4(node.Min.X, node.Min.Y, node.Min.Z, BitConverter.Int32BitsToSingle(leftOrFirst)),
            MaxRight = new Float4(node.Max.X, node.Max.Y, node.Max.Z, BitConverter.Int32BitsToSingle(rightOrCount)),
        };
    }
}

/// <summary>192-byte GPU instance record referencing a shared BLAS slice.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct SurfaceCacheGpuInstance
{
    public Float4x4 WorldToLocal;
    public Float4x4 LocalToWorld;
    // xyz = worldMin, w = asfloat(blasNodeOffset)
    public Float4 WorldMinBlasOffset;
    // xyz = worldMax, w = asfloat(triOffset)
    public Float4 WorldMaxTriOffset;
    // rgb = albedo, a = alphaClip ? opacity : 1
    public Float4 AlbedoAlpha;
    // rgb = emission, a = alphaClip ? threshold : -1
    public Float4 EmissionCutoff;
}

/// <summary>Pre-flattened 48-byte triangle (v0, e1, e2) in BLAS leaf order for zero-indirection GPU intersection.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct SurfaceCacheGpuTriangle
{
    public Float4 V0;
    public Float4 E1;
    public Float4 E2;
}

/// <summary>64-byte GPU light descriptor matching <see cref="SurfaceCacheLight"/>.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct SurfaceCacheGpuLight
{
    // x = type (0=Dir,1=Point,2=Spot), yzw = position
    public Float4 TypePos;
    // xyz = directionToLight, w = range
    public Float4 DirRange;
    // rgb = color, a = intensity
    public Float4 ColorIntensity;
    // x = cosOuter, y = cosInner, z = castShadows (1/0), w = 0
    public Float4 SpotShadow;

    public static SurfaceCacheGpuLight FromCpuLight(in SurfaceCacheLight light)
    {
        float cosOuter = MathF.Cos(light.OuterSpotAngle * 0.5f * MathF.PI / 180f);
        float cosInner = MathF.Cos(light.InnerSpotAngle * 0.5f * MathF.PI / 180f);
        return new SurfaceCacheGpuLight
        {
            TypePos = new Float4((float)light.Type, light.Position.X, light.Position.Y, light.Position.Z),
            DirRange = new Float4(light.DirectionToLight.X, light.DirectionToLight.Y, light.DirectionToLight.Z, light.Range),
            ColorIntensity = new Float4(light.Color.X, light.Color.Y, light.Color.Z, light.Intensity),
            SpotShadow = new Float4(cosOuter, cosInner, light.CastShadows ? 1f : 0f, 0f),
        };
    }
}

/// <summary>48-byte compute parameter block passed via StructuredBuffer for cross-backend layout parity.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct SurfaceCacheGpuEstimateParams
{
    // rgb = skyColor, a = skyIntensity
    public Float4 SkyAndIntensity;
    // x = patchCount, y = lightCount, z = tlasNodeCount, w = multiBounce (1/0)
    public Float4 CountsAndFlags;
    // x = startPatch, y = batchCount (0 = all), z = 0, w = 0
    public Float4 SliceRange;
}

/// <summary>CPU-packed snapshot of shared BLAS + TLAS arrays ready for GPU upload or unit test inspection.</summary>
internal readonly struct SurfaceCacheGpuBvhSnapshot
{
    public readonly SurfaceCacheGpuBvhNode[] TlasNodes;
    public readonly SurfaceCacheGpuInstance[] Instances;
    public readonly SurfaceCacheGpuBvhNode[] BlasNodes;
    public readonly SurfaceCacheGpuTriangle[] Triangles;
    public readonly int UniqueBlasCount;

    public SurfaceCacheGpuBvhSnapshot(
        SurfaceCacheGpuBvhNode[] tlasNodes,
        SurfaceCacheGpuInstance[] instances,
        SurfaceCacheGpuBvhNode[] blasNodes,
        SurfaceCacheGpuTriangle[] triangles,
        int uniqueBlasCount)
    {
        TlasNodes = tlasNodes;
        Instances = instances;
        BlasNodes = blasNodes;
        Triangles = triangles;
        UniqueBlasCount = uniqueBlasCount;
    }
}

/// <summary>
/// Manages persistent GPU StructuredBuffers for Surface Cache TLAS + shared BLAS geometry.
/// Uploads only when <see cref="SurfaceCacheRayScene.TlasVersion"/> changes (0 bytes/frame steady-state).
/// </summary>
internal sealed class SurfaceCacheGpuBvh : IDisposable
{
    private GraphicsBuffer? _tlasNodesBuffer;
    private GraphicsBuffer? _instancesBuffer;
    private GraphicsBuffer? _blasNodesBuffer;
    private GraphicsBuffer? _trianglesBuffer;
    private readonly Dictionary<SurfaceCacheRayScene.MeshBlas, (int NodeOffset, int TriOffset)> _blasOffsets =
        new(ReferenceEqualityComparer.Instance);
    private SurfaceCacheGpuBvhNode[] _tlasScratch = [];
    private SurfaceCacheGpuInstance[] _instanceScratch = [];
    private uint _uploadedTlasVersion = uint.MaxValue;
    private int _tlasNodeCount;
    private int _instanceCount;
    private bool _disposed;

    public GraphicsBuffer? TlasNodesBuffer => _tlasNodesBuffer;
    public GraphicsBuffer? InstancesBuffer => _instancesBuffer;
    public GraphicsBuffer? BlasNodesBuffer => _blasNodesBuffer;
    public GraphicsBuffer? TrianglesBuffer => _trianglesBuffer;
    public int TlasNodeCount => _tlasNodeCount;
    public int InstanceCount => _instanceCount;
    public bool IsReady => !_disposed && _tlasNodeCount > 0 && _tlasNodesBuffer != null
        && _instancesBuffer != null && _blasNodesBuffer != null && _trianglesBuffer != null;

    /// <summary>
    /// Packs the scene's TLAS and deduplicated shared BLAS trees into flat GPU arrays.
    /// </summary>
    internal static SurfaceCacheGpuBvhSnapshot PackSnapshot(SurfaceCacheRayScene rayScene)
        => PackSnapshot(rayScene, new(ReferenceEqualityComparer.Instance));

    private static SurfaceCacheGpuBvhSnapshot PackSnapshot(SurfaceCacheRayScene rayScene,
        Dictionary<SurfaceCacheRayScene.MeshBlas, (int NodeOffset, int TriOffset)> blasOffsets)
    {
        blasOffsets.Clear();
        rayScene.EnsureTlasBuilt();
        SurfaceCacheRayScene.BvhNode[] cpuTlas = rayScene.TlasNodes;
        SurfaceCacheRayScene.Instance[] cpuInstances = rayScene.TlasInstances;
        if (cpuTlas.Length == 0 || cpuInstances.Length == 0)
        {
            return new SurfaceCacheGpuBvhSnapshot(
                Array.Empty<SurfaceCacheGpuBvhNode>(),
                Array.Empty<SurfaceCacheGpuInstance>(),
                Array.Empty<SurfaceCacheGpuBvhNode>(),
                Array.Empty<SurfaceCacheGpuTriangle>(),
                0);
        }

        // Deduplicate shared MeshBlas objects across all instances so repeated meshes upload once.
        var uniqueBlasList = new List<SurfaceCacheRayScene.MeshBlas>(64);
        int totalBlasNodes = 0;
        int totalTriangles = 0;

        for (int i = 0; i < cpuInstances.Length; i++)
        {
            SurfaceCacheRayScene.MeshBlas blas = cpuInstances[i].Blas;
            if (blasOffsets.ContainsKey(blas)) continue;
            blasOffsets.Add(blas, (totalBlasNodes, totalTriangles));
            uniqueBlasList.Add(blas);
            totalBlasNodes += blas.Nodes.Length;
            totalTriangles += blas.TriangleCount;
        }

        var blasNodes = new SurfaceCacheGpuBvhNode[Math.Max(totalBlasNodes, 1)];
        var triangles = new SurfaceCacheGpuTriangle[Math.Max(totalTriangles, 1)];

        for (int b = 0; b < uniqueBlasList.Count; b++)
        {
            SurfaceCacheRayScene.MeshBlas blas = uniqueBlasList[b];
            (int nodeOffset, int triOffset) = blasOffsets[blas];

            SurfaceCacheRayScene.BvhNode[] srcNodes = blas.Nodes;
            for (int n = 0; n < srcNodes.Length; n++)
                blasNodes[nodeOffset + n] = SurfaceCacheGpuBvhNode.FromCpuNode(in srcNodes[n]);

            Float3[] verts = blas.Vertices;
            uint[] inds = blas.Indices;
            int[] order = blas.Order;
            for (int t = 0; t < blas.TriangleCount; t++)
            {
                int triIdx = order[t];
                int baseIdx = triIdx * 3;
                Float3 v0 = verts[(int)inds[baseIdx]];
                Float3 v1 = verts[(int)inds[baseIdx + 1]];
                Float3 v2 = verts[(int)inds[baseIdx + 2]];
                Float3 e1 = v1 - v0;
                Float3 e2 = v2 - v0;
                triangles[triOffset + t] = new SurfaceCacheGpuTriangle
                {
                    V0 = new Float4(v0.X, v0.Y, v0.Z, 0f),
                    E1 = new Float4(e1.X, e1.Y, e1.Z, 0f),
                    E2 = new Float4(e2.X, e2.Y, e2.Z, 0f),
                };
            }
        }

        var tlasNodes = new SurfaceCacheGpuBvhNode[cpuTlas.Length];
        var instances = new SurfaceCacheGpuInstance[cpuInstances.Length];
        PackTopLevel(cpuTlas, cpuInstances, blasOffsets, tlasNodes, instances);
        return new SurfaceCacheGpuBvhSnapshot(tlasNodes, instances, blasNodes, triangles, uniqueBlasList.Count);
    }

    private static bool PackTopLevel(SurfaceCacheRayScene.BvhNode[] cpuTlas,
        SurfaceCacheRayScene.Instance[] cpuInstances,
        Dictionary<SurfaceCacheRayScene.MeshBlas, (int NodeOffset, int TriOffset)> blasOffsets,
        SurfaceCacheGpuBvhNode[] tlasNodes, SurfaceCacheGpuInstance[] instances)
    {
        for (int i = 0; i < cpuTlas.Length; i++)
            tlasNodes[i] = SurfaceCacheGpuBvhNode.FromCpuNode(in cpuTlas[i]);

        for (int i = 0; i < cpuInstances.Length; i++)
        {
            SurfaceCacheRayScene.Instance inst = cpuInstances[i];
            if (!blasOffsets.TryGetValue(inst.Blas, out var offsets)) return false;
            (int nodeOffset, int triOffset) = offsets;
            instances[i] = new SurfaceCacheGpuInstance
            {
                WorldToLocal = inst.WorldToLocal,
                LocalToWorld = inst.LocalToWorld,
                WorldMinBlasOffset = new Float4(inst.WorldMin.X, inst.WorldMin.Y, inst.WorldMin.Z,
                    BitConverter.Int32BitsToSingle(nodeOffset)),
                WorldMaxTriOffset = new Float4(inst.WorldMax.X, inst.WorldMax.Y, inst.WorldMax.Z,
                    BitConverter.Int32BitsToSingle(triOffset)),
                AlbedoAlpha = new Float4(inst.Albedo.X, inst.Albedo.Y, inst.Albedo.Z,
                    inst.AlphaClip ? inst.Opacity : 1f),
                EmissionCutoff = new Float4(inst.Emission.X, inst.Emission.Y, inst.Emission.Z,
                    inst.AlphaClip ? inst.AlphaClipThreshold : -1f),
            };
        }

        return true;
    }

    public bool SyncIfNeeded(SurfaceCacheRayScene rayScene, CommandBuffer? command = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        rayScene.EnsureTlasBuilt();
        if (_uploadedTlasVersion == rayScene.TlasVersion)
            return IsReady;

        // Traffic and camera motion can reorder the CPU hierarchy every frame. Preserve
        // immutable mesh slices, repacking only top-level nodes and instance records.
        // UpdateBuffer copies both arrays into command-owned storage before returning.
        if (command != null && IsReady && rayScene.TlasNodes.Length == _tlasNodeCount
            && rayScene.TlasInstances.Length == _instanceCount
            && PackTopLevel(rayScene.TlasNodes, rayScene.TlasInstances, _blasOffsets, _tlasScratch, _instanceScratch))
        {
            command.UpdateBuffer(_tlasNodesBuffer!, MemoryMarshal.AsBytes(_tlasScratch.AsSpan()));
            command.UpdateBuffer(_instancesBuffer!, MemoryMarshal.AsBytes(_instanceScratch.AsSpan()));
            _uploadedTlasVersion = rayScene.TlasVersion;
            return true;
        }

        SurfaceCacheGpuBvhSnapshot snap = PackSnapshot(rayScene, _blasOffsets);
        // Oversized WebGPU storage bindings invalidate the whole encoder. Fall back
        // to CPU tracing before recording commands and retry on a geometry change.
        const long webGpuLimit = 128L * 1024 * 1024;
        static bool TooLarge<T>(T[] values) where T : unmanaged =>
            values.LongLength * Marshal.SizeOf<T>() > webGpuLimit;
        if (snap.TlasNodes.Length == 0 || snap.Instances.Length == 0 ||
            (Graphics.BackendDevice?.Backend == RHI.GraphicsBackend.WebGPU &&
             (TooLarge(snap.TlasNodes) || TooLarge(snap.Instances) ||
              TooLarge(snap.BlasNodes) || TooLarge(snap.Triangles))))
        {
            ReleaseBuffers();
            _uploadedTlasVersion = rayScene.TlasVersion;
            return false;
        }

        _tlasScratch = snap.TlasNodes;
        _instanceScratch = snap.Instances;
        ReplaceBuffer(ref _tlasNodesBuffer, snap.TlasNodes, dynamic: true);
        ReplaceBuffer(ref _instancesBuffer, snap.Instances, dynamic: true);
        ReplaceBuffer(ref _blasNodesBuffer, snap.BlasNodes);
        ReplaceBuffer(ref _trianglesBuffer, snap.Triangles);

        _tlasNodeCount = snap.TlasNodes.Length;
        _instanceCount = snap.Instances.Length;
        _uploadedTlasVersion = rayScene.TlasVersion;
        return true;
    }

    private static void ReplaceBuffer<T>(ref GraphicsBuffer? target, T[] data, bool dynamic = false) where T : unmanaged
    {
        target?.Dispose();
        target = Graphics.CreateBuffer(BufferType.StructuredBuffer, data, dynamic);
    }

    public void Dispose()
    {
        if (_disposed) return;
        ReleaseBuffers();
        _disposed = true;
    }

    private void ReleaseBuffers()
    {
        _blasOffsets.Clear();
        _tlasScratch = [];
        _instanceScratch = [];
        _tlasNodesBuffer?.Dispose();
        _instancesBuffer?.Dispose();
        _blasNodesBuffer?.Dispose();
        _trianglesBuffer?.Dispose();
        _tlasNodesBuffer = null;
        _instancesBuffer = null;
        _blasNodesBuffer = null;
        _trianglesBuffer = null;
        _tlasNodeCount = 0;
        _instanceCount = 0;
        _uploadedTlasVersion = uint.MaxValue;
    }
}
