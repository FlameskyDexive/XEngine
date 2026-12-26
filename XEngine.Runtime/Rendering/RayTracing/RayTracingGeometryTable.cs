// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using XEngine.Runtime.RHI;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering.RayTracing;

/// <summary>
/// Shared CPU-side registry and GPU attribute buffer table for <see cref="HardwareRayTracingAccelStruct"/>
/// and <see cref="ComputeRayTracingAccelStruct"/>. Deduplicates static mesh geometry, packs unified
/// <c>_XEngineRtVertices</c>, <c>_XEngineRtIndices</c>, <c>_XEngineRtInstances</c>, and
/// <c>_XEngineRtMaterials</c> buffers, and tracks fine-grained dirty states so clean frames perform
/// zero GPU uploads and zero managed allocations.
/// </summary>
internal sealed class RayTracingGeometryTable : IDisposable
{
    internal readonly struct StaticMeshKey : IEquatable<StaticMeshKey>
    {
        public readonly object MeshIdentity;
        public readonly uint[] Indices;

        public StaticMeshKey(object meshIdentity, uint[] indices)
        {
            MeshIdentity = meshIdentity;
            Indices = indices;
        }

        public bool Equals(StaticMeshKey other) =>
            ReferenceEquals(MeshIdentity, other.MeshIdentity) && ReferenceEquals(Indices, other.Indices);

        public override bool Equals(object? obj) => obj is StaticMeshKey other && Equals(other);

        public override int GetHashCode() =>
            HashCode.Combine(RuntimeHelpers.GetHashCode(MeshIdentity), RuntimeHelpers.GetHashCode(Indices));
    }

    internal sealed class MeshEntry
    {
        public int MeshId;
        public StaticMeshKey? SharedKey;
        public bool IsDynamicGeometry;
        public Float3[] Positions = Array.Empty<Float3>();
        public Float3[]? Normals;
        public Float2[]? Uvs;
        public uint[] Indices = Array.Empty<uint>();
        public Float3 LocalMin;
        public Float3 LocalMax;
        public int VertexOffset;
        public int IndexOffset;
        public int RefCount;
        public bool GeometryDirty = true;
        public bool NeedsFullRebuild = true;
        public int BlasNodeOffset;
        public int BlasTriOffset;
        public SahBvhBuilder.BuildResult ComputeBlas;
        public GraphicsAccelerationStructure? HardwareBlas;
        public Float3[]? BindPositions;
        public Float3[]? BindNormals;
        public GpuRtVertex[]? BindGpuVertices;
        public RayTracingSkinningPass.SkinnedMeshGpuState? GpuSkinning;
    }

    internal sealed class InstanceEntry
    {
        public int Handle;
        public int DenseIndex;
        public MeshEntry Mesh = null!;
        public Float4x4 LocalToWorld;
        public Float4x4 WorldToLocal;
        public Float3 WorldMin;
        public Float3 WorldMax;
        public uint Mask;
        public uint CustomInstanceId;
        public RayTracingSubMeshFlags SubMeshFlags;
        public bool Opaque;
        public bool EnableTriangleCulling;
        public bool FrontTriangleCounterClockwise;
        public RayTracingMaterialDesc Material;
    }

    private readonly IGraphicsDevice _device;
    private readonly Dictionary<int, InstanceEntry> _instancesByHandle = new();
    private readonly List<InstanceEntry> _denseInstances = new();
    private readonly Dictionary<StaticMeshKey, MeshEntry> _sharedMeshes = new();
    private readonly List<MeshEntry> _allMeshes = new();

    private GraphicsBuffer? _verticesBuffer;
    private GraphicsBuffer? _indicesBuffer;
    private GraphicsBuffer? _instancesBuffer;
    private GraphicsBuffer? _materialsBuffer;

    private GpuRtVertex[] _cpuVertices = Array.Empty<GpuRtVertex>();
    private uint[] _cpuIndices = Array.Empty<uint>();
    private GpuRtInstance[] _cpuInstances = Array.Empty<GpuRtInstance>();
    private GpuRtMaterial[] _cpuMaterials = Array.Empty<GpuRtMaterial>();

    private int _nextHandle = 1;
    private int _nextMeshId = 1;
    private uint _version;
    private bool _topologyDirty = true;
    private bool _dynamicVerticesDirty;
    private bool _instancesDirty = true;
    private bool _materialsDirty = true;
    private bool _disposed;

    public IGraphicsDevice Device => _device;
    public int InstanceCount => _denseInstances.Count;
    public int UniqueMeshCount => _allMeshes.Count;
    public uint Version => _version;
    public bool TopologyDirty => _topologyDirty;
    public bool DynamicVerticesDirty => _dynamicVerticesDirty;
    public bool InstancesDirty => _instancesDirty;
    public bool MaterialsDirty => _materialsDirty;
    public bool AnyDirty => _topologyDirty || _dynamicVerticesDirty || _instancesDirty || _materialsDirty;

    public List<InstanceEntry> DenseInstances => _denseInstances;
    public List<MeshEntry> AllMeshes => _allMeshes;
    public GraphicsBuffer? VerticesBuffer => _verticesBuffer;
    public GraphicsBuffer? IndicesBuffer => _indicesBuffer;
    public GraphicsBuffer? InstancesBuffer => _instancesBuffer;
    public GraphicsBuffer? MaterialsBuffer => _materialsBuffer;

    public ulong TableGpuMemoryBytes =>
        (ulong)(_verticesBuffer?.SizeInBytes ?? 0u)
        + (ulong)(_indicesBuffer?.SizeInBytes ?? 0u)
        + (ulong)(_instancesBuffer?.SizeInBytes ?? 0u)
        + (ulong)(_materialsBuffer?.SizeInBytes ?? 0u);

    public RayTracingGeometryTable(IGraphicsDevice device)
    {
        _device = device ?? throw new ArgumentNullException(nameof(device));
    }

    public int AddInstance(in RayTracingMeshInstanceDesc desc)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (desc.Positions == null || desc.Positions.Length == 0)
            throw new ArgumentException("RayTracingMeshInstanceDesc requires non-empty Positions.", nameof(desc));
        if (desc.Indices == null || desc.Indices.Length < 3 || (desc.Indices.Length % 3) != 0)
            throw new ArgumentException("RayTracingMeshInstanceDesc requires triangle-aligned Indices.", nameof(desc));
        if (desc.Normals != null && desc.Normals.Length != desc.Positions.Length)
            throw new ArgumentException("Normals length must match Positions length.", nameof(desc));
        if (desc.Uvs != null && desc.Uvs.Length != desc.Positions.Length)
            throw new ArgumentException("Uvs length must match Positions length.", nameof(desc));

        MeshEntry mesh = AcquireMesh(in desc);
        int handle = _nextHandle++;
        Float4x4 l2w = desc.LocalToWorld;
        Float4x4 w2l = InvertSafe(in l2w);
        ComputeWorldBounds(mesh.LocalMin, mesh.LocalMax, in l2w, out Float3 wMin, out Float3 wMax);

        var entry = new InstanceEntry
        {
            Handle = handle,
            DenseIndex = _denseInstances.Count,
            Mesh = mesh,
            LocalToWorld = l2w,
            WorldToLocal = w2l,
            WorldMin = wMin,
            WorldMax = wMax,
            Mask = (desc.Mask == 0u ? 0xFFu : desc.Mask) & 0xFFu,
            CustomInstanceId = desc.CustomInstanceId,
            SubMeshFlags = desc.SubMeshFlags == RayTracingSubMeshFlags.None ? RayTracingSubMeshFlags.Default : desc.SubMeshFlags,
            Opaque = desc.Opaque && !desc.Material.AlphaClip,
            EnableTriangleCulling = desc.EnableTriangleCulling,
            FrontTriangleCounterClockwise = desc.FrontTriangleCounterClockwise,
            Material = desc.Material,
        };

        _instancesByHandle[handle] = entry;
        _denseInstances.Add(entry);
        _instancesDirty = true;
        _materialsDirty = true;
        BumpVersion();
        return handle;
    }

    public void UpdateInstanceTransform(int handle, in Float4x4 localToWorld)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_instancesByHandle.TryGetValue(handle, out InstanceEntry? entry))
            return;
        if (entry.LocalToWorld.Equals(localToWorld))
            return;

        entry.LocalToWorld = localToWorld;
        entry.WorldToLocal = InvertSafe(in localToWorld);
        ComputeWorldBounds(entry.Mesh.LocalMin, entry.Mesh.LocalMax, in localToWorld, out entry.WorldMin, out entry.WorldMax);
        _instancesDirty = true;
        BumpVersion();
    }

    public void UpdateInstanceMask(int handle, uint mask)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_instancesByHandle.TryGetValue(handle, out InstanceEntry? entry))
            return;
        uint masked = mask & 0xFFu;
        if (entry.Mask == masked)
            return;
        entry.Mask = masked;
        _instancesDirty = true;
        BumpVersion();
    }

    public void UpdateInstanceMaterial(int handle, in RayTracingMaterialDesc material)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_instancesByHandle.TryGetValue(handle, out InstanceEntry? entry))
            return;
        if (entry.Material.Equals(material))
            return;

        bool wasAlphaClip = entry.Material.AlphaClip;
        entry.Material = material;
        if (wasAlphaClip != material.AlphaClip)
        {
            entry.Opaque = !material.AlphaClip;
            _instancesDirty = true;
        }
        _materialsDirty = true;
        BumpVersion();
    }

    public void UpdateInstanceGeometry(int handle, Float3[] positions, Float3[]? normals)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_instancesByHandle.TryGetValue(handle, out InstanceEntry? entry))
            return;
        if (positions == null || positions.Length != entry.Mesh.Positions.Length)
            throw new ArgumentException("Updated vertex positions must match the instance's original vertex count.", nameof(positions));
        if (normals != null && normals.Length != positions.Length)
            throw new ArgumentException("Updated normals must match Positions length.", nameof(normals));

        MeshEntry mesh = entry.Mesh;
        Array.Copy(positions, mesh.Positions, positions.Length);
        if (normals != null)
        {
            mesh.Normals ??= new Float3[positions.Length];
            Array.Copy(normals, mesh.Normals, normals.Length);
        }
        ComputeLocalBounds(mesh.Positions, out mesh.LocalMin, out mesh.LocalMax);
        mesh.GeometryDirty = true;
        _dynamicVerticesDirty = true;

        // Recompute world AABB for any instances referencing this mesh.
        for (int i = 0; i < _denseInstances.Count; i++)
        {
            InstanceEntry inst = _denseInstances[i];
            if (ReferenceEquals(inst.Mesh, mesh))
            {
                ComputeWorldBounds(mesh.LocalMin, mesh.LocalMax, in inst.LocalToWorld, out inst.WorldMin, out inst.WorldMax);
            }
        }
        _instancesDirty = true;
        BumpVersion();
    }

    public void QueueInstanceGpuSkinning(
        int handle,
        Float4[] boneIndices,
        Float4[] boneWeights,
        ReadOnlySpan<Float4x4> skinMatrices,
        bool cpuFallbackSkinning)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_instancesByHandle.TryGetValue(handle, out InstanceEntry? entry))
            return;
        MeshEntry mesh = entry.Mesh;
        if (boneIndices == null || boneWeights == null
            || boneIndices.Length != mesh.Positions.Length
            || boneWeights.Length != mesh.Positions.Length
            || skinMatrices.Length == 0)
            return;

        if (mesh.BindPositions == null)
        {
            mesh.BindPositions = (Float3[])mesh.Positions.Clone();
            mesh.BindNormals = mesh.Normals != null ? (Float3[])mesh.Normals.Clone() : null;
        }

        if (cpuFallbackSkinning)
        {
            if (mesh.BindNormals != null && mesh.Normals == null)
                mesh.Normals = new Float3[mesh.Positions.Length];

            RayTracingSkinningPass.SkinOnCpu(
                mesh.BindPositions,
                mesh.BindNormals ?? ReadOnlySpan<Float3>.Empty,
                boneIndices,
                boneWeights,
                skinMatrices,
                mesh.Positions,
                mesh.Normals ?? Span<Float3>.Empty);

            ComputeLocalBounds(mesh.Positions, out mesh.LocalMin, out mesh.LocalMax);
            mesh.GeometryDirty = true;
            _dynamicVerticesDirty = true;
            for (int i = 0; i < _denseInstances.Count; i++)
            {
                InstanceEntry inst = _denseInstances[i];
                if (ReferenceEquals(inst.Mesh, mesh))
                    ComputeWorldBounds(mesh.LocalMin, mesh.LocalMax, in inst.LocalToWorld, out inst.WorldMin, out inst.WorldMax);
            }
            _instancesDirty = true;
            BumpVersion();
            return;
        }

        mesh.GpuSkinning ??= new RayTracingSkinningPass.SkinnedMeshGpuState();
        RayTracingSkinningPass.SkinnedMeshGpuState skinState = mesh.GpuSkinning;
        skinState.SourceBoneIndices = boneIndices;
        skinState.SourceBoneWeights = boneWeights;
        if (skinState.PendingMatrices == null || skinState.PendingMatrices.Length != skinMatrices.Length)
            skinState.PendingMatrices = new Float4x4[skinMatrices.Length];
        skinMatrices.CopyTo(skinState.PendingMatrices);
        skinState.PendingDispatch = true;

        if (mesh.BindGpuVertices == null || mesh.BindGpuVertices.Length != mesh.BindPositions.Length)
        {
            mesh.BindGpuVertices = new GpuRtVertex[mesh.BindPositions.Length];
            PackMeshVerticesFromArrays(mesh.BindPositions, mesh.BindNormals, mesh.Uvs, mesh.Indices, mesh.BindGpuVertices);
        }

        mesh.GeometryDirty = true;
        BumpVersion();
    }

    public void RemoveInstance(int handle)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_instancesByHandle.Remove(handle, out InstanceEntry? removed))
            return;

        int idx = removed.DenseIndex;
        int last = _denseInstances.Count - 1;
        if (idx != last)
        {
            InstanceEntry moved = _denseInstances[last];
            _denseInstances[idx] = moved;
            moved.DenseIndex = idx;
        }
        _denseInstances.RemoveAt(last);

        ReleaseMesh(removed.Mesh);
        _instancesDirty = true;
        _materialsDirty = true;
        BumpVersion();
    }

    public void ClearInstances(CommandBuffer? cmd = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_denseInstances.Count == 0 && _allMeshes.Count == 0)
            return;

        for (int i = 0; i < _allMeshes.Count; i++)
        {
            DisposeMeshHardwareBlas(_allMeshes[i], cmd);
        }
        _instancesByHandle.Clear();
        _denseInstances.Clear();
        _sharedMeshes.Clear();
        _allMeshes.Clear();
        _topologyDirty = true;
        _dynamicVerticesDirty = false;
        _instancesDirty = true;
        _materialsDirty = true;
        BumpVersion();
    }

    /// <summary>
    /// Synchronizes unified GPU buffers (<c>_XEngineRtVertices</c>, <c>_XEngineRtIndices</c>,
    /// <c>_XEngineRtInstances</c>, <c>_XEngineRtMaterials</c>) onto <paramref name="cmd"/>.
    /// Returns true if the vertex/index buffer identities or layouts were reallocated.
    /// </summary>
    public bool SyncGeometryBuffers(CommandBuffer cmd)
    {
        bool reallocatedGeometry = false;
        if (_topologyDirty || _verticesBuffer == null || _indicesBuffer == null)
        {
            int totalVerts = 0;
            int totalIndices = 0;
            for (int m = 0; m < _allMeshes.Count; m++)
            {
                MeshEntry mesh = _allMeshes[m];
                mesh.VertexOffset = totalVerts;
                mesh.IndexOffset = totalIndices;
                totalVerts += mesh.Positions.Length;
                totalIndices += mesh.Indices.Length;
            }

            int allocVerts = Math.Max(totalVerts, 1);
            int allocIndices = Math.Max(totalIndices, 3);
            if (_cpuVertices.Length != allocVerts)
                _cpuVertices = new GpuRtVertex[allocVerts];
            if (_cpuIndices.Length != allocIndices)
                _cpuIndices = new uint[allocIndices];

            if (totalVerts == 0)
            {
                _cpuVertices[0] = default;
                _cpuIndices[0] = 0;
                _cpuIndices[1] = 0;
                _cpuIndices[2] = 0;
            }
            else
            {
                for (int m = 0; m < _allMeshes.Count; m++)
                {
                    MeshEntry mesh = _allMeshes[m];
                    PackMeshVertices(mesh, _cpuVertices.AsSpan(mesh.VertexOffset, mesh.Positions.Length));
                    Array.Copy(mesh.Indices, 0, _cpuIndices, mesh.IndexOffset, mesh.Indices.Length);
                }
            }

            UploadStructuredBuffer(cmd, ref _verticesBuffer, _cpuVertices.AsSpan());
            UploadStructuredBuffer(cmd, ref _indicesBuffer, _cpuIndices.AsSpan());
            reallocatedGeometry = true;
            _topologyDirty = false;
            _dynamicVerticesDirty = false;
        }
        else if (_dynamicVerticesDirty)
        {
            for (int m = 0; m < _allMeshes.Count; m++)
            {
                MeshEntry mesh = _allMeshes[m];
                if (!mesh.GeometryDirty)
                    continue;
                Span<GpuRtVertex> slice = _cpuVertices.AsSpan(mesh.VertexOffset, mesh.Positions.Length);
                PackMeshVertices(mesh, slice);
                uint byteOffset = (uint)(mesh.VertexOffset * Unsafe.SizeOf<GpuRtVertex>());
                cmd.UpdateBuffer(_verticesBuffer, MemoryMarshal.AsBytes(slice), byteOffset);
            }
            _dynamicVerticesDirty = false;
        }

        return reallocatedGeometry;
    }

    public void SyncInstanceAndMaterialBuffers(CommandBuffer cmd)
    {
        if (_instancesDirty || _instancesBuffer == null)
        {
            int allocCount = Math.Max(_denseInstances.Count, 1);
            if (_cpuInstances.Length != allocCount)
                _cpuInstances = new GpuRtInstance[allocCount];

            if (_denseInstances.Count == 0)
            {
                _cpuInstances[0] = default;
            }
            else
            {
                for (int i = 0; i < _denseInstances.Count; i++)
                {
                    InstanceEntry inst = _denseInstances[i];
                    uint flagsMask = inst.Mask & 0xFFu;
                    if (inst.Opaque) flagsMask |= GpuRtInstance.InstFlagOpaque;
                    if (inst.Material.AlphaClip) flagsMask |= GpuRtInstance.InstFlagAlphaClip;
                    if (inst.EnableTriangleCulling) flagsMask |= GpuRtInstance.InstFlagCullBack;
                    if (inst.FrontTriangleCounterClockwise) flagsMask |= GpuRtInstance.InstFlagFrontCcw;

                    _cpuInstances[i] = new GpuRtInstance
                    {
                        LocalToWorld = inst.LocalToWorld,
                        WorldToLocal = inst.WorldToLocal,
                        GeometryInfo = new UInt4(
                            (uint)inst.Mesh.VertexOffset,
                            (uint)inst.Mesh.IndexOffset,
                            (uint)i,
                            flagsMask),
                        BvhInfo = new UInt4(
                            (uint)inst.Mesh.BlasNodeOffset,
                            (uint)inst.Mesh.BlasTriOffset,
                            inst.CustomInstanceId,
                            (uint)inst.SubMeshFlags),
                    };
                }
            }

            UploadStructuredBuffer(cmd, ref _instancesBuffer, _cpuInstances.AsSpan());
            _instancesDirty = false;
        }

        if (_materialsDirty || _materialsBuffer == null)
        {
            int allocCount = Math.Max(_denseInstances.Count, 1);
            if (_cpuMaterials.Length != allocCount)
                _cpuMaterials = new GpuRtMaterial[allocCount];

            if (_denseInstances.Count == 0)
            {
                _cpuMaterials[0] = GpuRtMaterial.FromDesc(RayTracingMaterialDesc.Default);
            }
            else
            {
                for (int i = 0; i < _denseInstances.Count; i++)
                    _cpuMaterials[i] = GpuRtMaterial.FromDesc(in _denseInstances[i].Material);
            }

            UploadStructuredBuffer(cmd, ref _materialsBuffer, _cpuMaterials.AsSpan());
            _materialsDirty = false;
        }
    }

    public void MarkInstancesDirty() => _instancesDirty = true;

    public void BindUnifiedTables(CommandBuffer cmd)
    {
        if (_verticesBuffer != null) cmd.SetBuffer("_XEngineRtVertices", _verticesBuffer);
        if (_indicesBuffer != null) cmd.SetBuffer("_XEngineRtIndices", _indicesBuffer);
        if (_instancesBuffer != null) cmd.SetBuffer("_XEngineRtInstances", _instancesBuffer);
        if (_materialsBuffer != null) cmd.SetBuffer("_XEngineRtMaterials", _materialsBuffer);
    }

    internal void UploadStructuredBuffer<T>(CommandBuffer cmd, ref GraphicsBuffer? buffer, ReadOnlySpan<T> data)
        where T : unmanaged
    {
        uint stride = (uint)Unsafe.SizeOf<T>();
        ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(data);
        uint requiredBytes = (uint)bytes.Length;

        if (buffer != null && !buffer.IsDisposed && buffer.SizeInBytes == requiredBytes && buffer.ElementStride == stride)
        {
            cmd.UpdateBuffer(buffer, bytes, 0u);
            return;
        }

        if (buffer != null && !buffer.IsDisposed)
        {
            cmd.EncodeDisposeBuffer(buffer);
            buffer.Handle = 0;
        }

        var created = new GraphicsBuffer(BufferType.StructuredBuffer, requiredBytes, stride, _device);
        cmd.EncodeCreateBuffer(created, dynamic: false, bytes);
        buffer = created;
    }

    private MeshEntry AcquireMesh(in RayTracingMeshInstanceDesc desc)
    {
        if (!desc.IsDynamicGeometry)
        {
            var key = new StaticMeshKey(desc.MeshKey ?? desc.Positions, desc.Indices);
            if (_sharedMeshes.TryGetValue(key, out MeshEntry? existing))
            {
                existing.RefCount++;
                return existing;
            }

            ComputeLocalBounds(desc.Positions, out Float3 localMin, out Float3 localMax);
            var created = new MeshEntry
            {
                MeshId = _nextMeshId++,
                SharedKey = key,
                IsDynamicGeometry = false,
                Positions = desc.Positions,
                Normals = desc.Normals,
                Uvs = desc.Uvs,
                Indices = desc.Indices,
                LocalMin = localMin,
                LocalMax = localMax,
                RefCount = 1,
                GeometryDirty = true,
                NeedsFullRebuild = true,
            };
            _sharedMeshes[key] = created;
            _allMeshes.Add(created);
            _topologyDirty = true;
            return created;
        }
        else
        {
            var ownedPositions = (Float3[])desc.Positions.Clone();
            Float3[]? ownedNormals = desc.Normals != null ? (Float3[])desc.Normals.Clone() : null;
            ComputeLocalBounds(ownedPositions, out Float3 localMin, out Float3 localMax);
            var created = new MeshEntry
            {
                MeshId = _nextMeshId++,
                SharedKey = null,
                IsDynamicGeometry = true,
                Positions = ownedPositions,
                Normals = ownedNormals,
                Uvs = desc.Uvs,
                Indices = desc.Indices,
                LocalMin = localMin,
                LocalMax = localMax,
                RefCount = 1,
                GeometryDirty = true,
                NeedsFullRebuild = true,
            };
            _allMeshes.Add(created);
            _topologyDirty = true;
            return created;
        }
    }

    private void ReleaseMesh(MeshEntry mesh)
    {
        mesh.RefCount--;
        if (mesh.RefCount > 0)
            return;

        if (mesh.SharedKey.HasValue)
            _sharedMeshes.Remove(mesh.SharedKey.Value);
        _allMeshes.Remove(mesh);
        DisposeMeshHardwareBlas(mesh, null);
        _topologyDirty = true;
    }

    private static void DisposeMeshHardwareBlas(MeshEntry mesh, CommandBuffer? cmd)
    {
        mesh.GpuSkinning?.Dispose();
        mesh.GpuSkinning = null;
        if (mesh.HardwareBlas == null)
            return;
        if (cmd != null && mesh.HardwareBlas.Handle != 0)
        {
            cmd.EncodeDisposeAccelerationStructure(mesh.HardwareBlas);
            mesh.HardwareBlas.Handle = 0;
        }
        else
        {
            mesh.HardwareBlas.Dispose();
        }
        mesh.HardwareBlas = null;
    }

    private static void PackMeshVertices(MeshEntry mesh, Span<GpuRtVertex> dst)
        => PackMeshVerticesFromArrays(mesh.Positions, mesh.Normals, mesh.Uvs, mesh.Indices, dst);

    private static void PackMeshVerticesFromArrays(
        Float3[] positions,
        Float3[]? normals,
        Float2[]? uvs,
        uint[] indices,
        Span<GpuRtVertex> dst)
    {
        // If caller omitted vertex normals, derive smooth/face normals from the triangle list.
        Float3[]? computedNormals = null;
        if (normals == null)
        {
            computedNormals = new Float3[positions.Length];
            for (int t = 0; t + 2 < indices.Length; t += 3)
            {
                int i0 = (int)indices[t];
                int i1 = (int)indices[t + 1];
                int i2 = (int)indices[t + 2];
                Float3 faceN = Float3.Cross(positions[i1] - positions[i0], positions[i2] - positions[i0]);
                computedNormals[i0] += faceN;
                computedNormals[i1] += faceN;
                computedNormals[i2] += faceN;
            }
            for (int i = 0; i < computedNormals.Length; i++)
                computedNormals[i] = Float3.NormalizeSafe(computedNormals[i], Float3.UnitY);
        }

        Float3[] srcNormals = normals ?? computedNormals!;
        for (int i = 0; i < positions.Length; i++)
        {
            Float3 p = positions[i];
            Float3 n = srcNormals[i];
            Float2 uv = uvs != null ? uvs[i] : Float2.Zero;
            dst[i] = new GpuRtVertex
            {
                PosU = new Float4(p.X, p.Y, p.Z, uv.X),
                NormalV = new Float4(n.X, n.Y, n.Z, uv.Y),
            };
        }
    }

    private static void ComputeLocalBounds(Float3[] positions, out Float3 min, out Float3 max)
    {
        min = new Float3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
        max = new Float3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
        for (int i = 0; i < positions.Length; i++)
        {
            Float3 p = positions[i];
            min = new Float3(p.X < min.X ? p.X : min.X, p.Y < min.Y ? p.Y : min.Y, p.Z < min.Z ? p.Z : min.Z);
            max = new Float3(p.X > max.X ? p.X : max.X, p.Y > max.Y ? p.Y : max.Y, p.Z > max.Z ? p.Z : max.Z);
        }
    }

    private static void ComputeWorldBounds(Float3 localMin, Float3 localMax, in Float4x4 m, out Float3 worldMin, out Float3 worldMax)
    {
        // Fast Arvo AABB transform: zero heap allocations.
        Float3 t = new(m.c3.X, m.c3.Y, m.c3.Z);
        Float3 lo = t;
        Float3 hi = t;

        AccumulateAxis(m.c0.X, m.c0.Y, m.c0.Z, localMin.X, localMax.X, ref lo, ref hi);
        AccumulateAxis(m.c1.X, m.c1.Y, m.c1.Z, localMin.Y, localMax.Y, ref lo, ref hi);
        AccumulateAxis(m.c2.X, m.c2.Y, m.c2.Z, localMin.Z, localMax.Z, ref lo, ref hi);

        worldMin = lo;
        worldMax = hi;
    }

    private static void AccumulateAxis(float cx, float cy, float cz, float minA, float maxA, ref Float3 lo, ref Float3 hi)
    {
        float ax = cx * minA, bx = cx * maxA;
        if (ax < bx) { lo.X += ax; hi.X += bx; } else { lo.X += bx; hi.X += ax; }
        float ay = cy * minA, by = cy * maxA;
        if (ay < by) { lo.Y += ay; hi.Y += by; } else { lo.Y += by; hi.Y += ay; }
        float az = cz * minA, bz = cz * maxA;
        if (az < bz) { lo.Z += az; hi.Z += bz; } else { lo.Z += bz; hi.Z += az; }
    }

    private static Float4x4 InvertSafe(in Float4x4 m)
    {
        return Float4x4.Invert(m, out Float4x4 inv) ? inv : Float4x4.Identity;
    }

    private void BumpVersion()
    {
        _version = _version == uint.MaxValue ? 1u : _version + 1u;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        for (int i = 0; i < _allMeshes.Count; i++)
            DisposeMeshHardwareBlas(_allMeshes[i], null);
        _allMeshes.Clear();
        _sharedMeshes.Clear();
        _instancesByHandle.Clear();
        _denseInstances.Clear();

        _verticesBuffer?.Dispose();
        _indicesBuffer?.Dispose();
        _instancesBuffer?.Dispose();
        _materialsBuffer?.Dispose();
        _verticesBuffer = null;
        _indicesBuffer = null;
        _instancesBuffer = null;
        _materialsBuffer = null;
    }
}
