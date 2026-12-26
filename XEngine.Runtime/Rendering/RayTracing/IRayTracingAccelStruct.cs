// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Vector;

namespace XEngine.Runtime.Rendering.RayTracing;

/// <summary>
/// Backend-neutral scene acceleration structure for Unified Ray Tracing.
/// Implemented by both hardware RT (<see cref="HardwareRayTracingAccelStruct"/>) and GPU compute
/// SAH BVH (<see cref="ComputeRayTracingAccelStruct"/>), presenting an identical scene contract
/// to single-source <c>UnifiedRayTracing.hlsl</c> shaders.
/// </summary>
public interface IRayTracingAccelStruct : IDisposable
{
    /// <summary>Concrete execution backend backing this acceleration structure (<see cref="RayTracingBackend.Hardware"/> or <see cref="RayTracingBackend.Compute"/>).</summary>
    RayTracingBackend Backend { get; }

    /// <summary>Number of active mesh instances currently registered.</summary>
    int InstanceCount { get; }

    /// <summary>Number of unique deduplicated mesh BLAS entries.</summary>
    int UniqueMeshCount { get; }

    /// <summary>Monotonically increasing version bumped whenever geometry, transforms, or materials change.</summary>
    uint Version { get; }

    /// <summary>Estimated GPU memory footprint (acceleration structures + unified vertex/index/instance/material buffers) in bytes.</summary>
    ulong EstimatedGpuMemoryBytes { get; }

    /// <summary>Adds a mesh/submesh instance and returns its opaque instance handle.</summary>
    int AddInstance(in RayTracingMeshInstanceDesc desc);

    /// <summary>Updates the object-to-world transform of an existing instance (marks TLAS dirty; zero BLAS rebuild).</summary>
    void UpdateInstanceTransform(int handle, in Float4x4 localToWorld);

    /// <summary>Updates the 8-bit ray visibility mask of an existing instance.</summary>
    void UpdateInstanceMask(int handle, uint mask);

    /// <summary>Updates the material attributes of an existing instance (updates material table only if opacity/clip state unchanged).</summary>
    void UpdateInstanceMaterial(int handle, in RayTracingMaterialDesc material);

    /// <summary>Updates deformed vertex positions/normals for a dynamic-geometry instance (enables BLAS refit).</summary>
    void UpdateInstanceGeometry(int handle, Float3[] positions, Float3[]? normals = null);

    /// <summary>
    /// Updates skeletal skinning matrices for a dynamic-geometry skinned instance.
    /// On <see cref="RayTracingBackend.Hardware"/>, dispatches <c>RayTracingSkinning.shader</c> directly
    /// into VRAM and refits the hardware BLAS with zero CPU vertex deformation; on
    /// <see cref="RayTracingBackend.Compute"/>, skins and runs O(N) SAH BVH refit.
    /// </summary>
    void UpdateInstanceSkinning(int handle, Float4[] boneIndices, Float4[] boneWeights, ReadOnlySpan<Float4x4> skinMatrices);

    /// <summary>Removes an instance from the acceleration structure.</summary>
    void RemoveInstance(int handle);

    /// <summary>Removes all registered instances.</summary>
    void ClearInstances();

    /// <summary>
    /// Lazily builds or updates GPU acceleration structures and unified attribute tables on <paramref name="cmd"/>.
    /// Does zero GPU work and allocates zero bytes when nothing has changed since the last build.
    /// </summary>
    void Build(CommandBuffer cmd);

    /// <summary>
    /// Binds this acceleration structure and its unified geometry/material tables to <paramref name="cmd"/>
    /// for consumption by a <see cref="IRayTracingShader"/>.
    /// </summary>
    void Bind(CommandBuffer cmd);
}
