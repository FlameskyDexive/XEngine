// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Runtime.InteropServices;

using XEngine.Vector;

namespace XEngine.Runtime.Rendering.RayTracing;

/// <summary>
/// Selects the execution backend for <see cref="RayTracingContext"/>.
/// Mirrors Unity 7's unified ray tracing backend selection: <see cref="Auto"/> picks hardware
/// inline ray tracing when available and transparently falls back to GPU compute BVH traversal.
/// </summary>
public enum RayTracingBackend
{
    /// <summary>Prefer hardware ray tracing when supported by the active device; otherwise fall back to GPU compute BVH.</summary>
    Auto = 0,

    /// <summary>Hardware acceleration structures + inline RayQuery (D3D12 DXR 1.1, Vulkan KHR ray query, Metal 2.3+).</summary>
    Hardware = 1,

    /// <summary>Software GPU compute SAH BVH traversal (runs on D3D12, Vulkan, Metal, D3D11, and WebGPU).</summary>
    Compute = 2,
}

/// <summary>
/// Controls how a renderer participates in the scene ray tracing acceleration structure.
/// </summary>
public enum RayTracingMode
{
    /// <summary>Excluded from ray tracing acceleration structures.</summary>
    Off = 0,

    /// <summary>Static geometry and static transform (shared BLAS built once).</summary>
    Static = 1,

    /// <summary>Static mesh geometry with dynamic per-frame transform updates (TLAS update only).</summary>
    DynamicTransform = 2,

    /// <summary>Dynamic per-frame vertex deformation such as skinning or morph targets (BLAS refit).</summary>
    DynamicGeometry = 3,
}

/// <summary>Per-submesh ray tracing traversal flags.</summary>
[Flags]
public enum RayTracingSubMeshFlags : uint
{
    None = 0,
    Enabled = 1u << 0,
    ClosestHitOnly = 1u << 1,
    UniqueAnyHitCalls = 1u << 2,
    Default = Enabled | ClosestHitOnly,
}

/// <summary>Material properties uploaded to the unified GPU ray tracing material table.</summary>
public struct RayTracingMaterialDesc : IEquatable<RayTracingMaterialDesc>
{
    public Float3 Albedo;
    public Float3 Emission;
    public float Roughness;
    public float Metallic;
    public float Opacity;
    public float AlphaClipThreshold;
    public bool AlphaClip;
    public float Ior;
    public float Transmission;

    public static RayTracingMaterialDesc Default => new()
    {
        Albedo = new Float3(0.8f, 0.8f, 0.8f),
        Emission = Float3.Zero,
        Roughness = 0.5f,
        Metallic = 0.0f,
        Opacity = 1.0f,
        AlphaClipThreshold = 0.5f,
        AlphaClip = false,
        Ior = 1.5f,
        Transmission = 0.0f,
    };

    public readonly bool Equals(RayTracingMaterialDesc other) =>
        Albedo == other.Albedo
        && Emission == other.Emission
        && Roughness == other.Roughness
        && Metallic == other.Metallic
        && Opacity == other.Opacity
        && AlphaClipThreshold == other.AlphaClipThreshold
        && AlphaClip == other.AlphaClip
        && Ior == other.Ior
        && Transmission == other.Transmission;

    public readonly override bool Equals(object? obj) => obj is RayTracingMaterialDesc other && Equals(other);

    public readonly override int GetHashCode() => HashCode.Combine(
        Albedo, Emission, Roughness, Metallic, Opacity, AlphaClipThreshold, AlphaClip, HashCode.Combine(Ior, Transmission));
}

/// <summary>Mesh/submesh instance descriptor submitted to <see cref="IRayTracingAccelStruct"/>.</summary>
public struct RayTracingMeshInstanceDesc
{
    /// <summary>Local-space vertex positions. Must be non-empty.</summary>
    public Float3[] Positions;

    /// <summary>Optional local-space vertex normals (matched 1:1 with <see cref="Positions"/>). If null, flat face normals are generated.</summary>
    public Float3[]? Normals;

    /// <summary>Optional vertex texture coordinates (matched 1:1 with <see cref="Positions"/>).</summary>
    public Float2[]? Uvs;

    /// <summary>Triangle index list (length must be a positive multiple of 3).</summary>
    public uint[] Indices;

    /// <summary>Optional stable mesh identity key used to deduplicate shared static BLAS instances across copies.</summary>
    public object? MeshKey;

    /// <summary>Object-to-world transform matrix.</summary>
    public Float4x4 LocalToWorld;

    /// <summary>8-bit ray visibility mask (0x01..0xFF). Default 0xFF.</summary>
    public uint Mask;

    /// <summary>User-defined custom instance identifier surfaced via <c>XEngineRtHit.CustomInstanceId</c>.</summary>
    public uint CustomInstanceId;

    /// <summary>Per-submesh ray tracing flags.</summary>
    public RayTracingSubMeshFlags SubMeshFlags;

    /// <summary>True if the geometry is opaque (skips AnyHit). Set false for alpha-clip / cutout geometry.</summary>
    public bool Opaque;

    /// <summary>Enable backface/frontface culling during ray traversal. Default false (double-sided).</summary>
    public bool EnableTriangleCulling;

    /// <summary>True when front-facing triangles are counter-clockwise in object space.</summary>
    public bool FrontTriangleCounterClockwise;

    /// <summary>True when vertex positions are updated dynamically (enables BLAS refit).</summary>
    public bool IsDynamicGeometry;

    /// <summary>Surface material attributes used by unified ray tracing shaders.</summary>
    public RayTracingMaterialDesc Material;

    public static RayTracingMeshInstanceDesc Create(
        Float3[] positions,
        uint[] indices,
        in Float4x4 localToWorld,
        in RayTracingMaterialDesc material,
        Float3[]? normals = null,
        Float2[]? uvs = null,
        object? meshKey = null,
        uint mask = 0xFFu,
        uint customInstanceId = 0u,
        bool opaque = true)
    {
        return new RayTracingMeshInstanceDesc
        {
            Positions = positions,
            Normals = normals,
            Uvs = uvs,
            Indices = indices,
            MeshKey = meshKey,
            LocalToWorld = localToWorld,
            Mask = mask & 0xFFu,
            CustomInstanceId = customInstanceId,
            SubMeshFlags = opaque ? RayTracingSubMeshFlags.Default : RayTracingSubMeshFlags.Enabled,
            Opaque = opaque && !material.AlphaClip,
            EnableTriangleCulling = false,
            FrontTriangleCounterClockwise = true,
            IsDynamicGeometry = false,
            Material = material,
        };
    }
}

/// <summary>32-byte unified GPU ray tracing vertex matching <c>XEngineRtVertex</c> in <c>UnifiedRayTracing.hlsl</c>.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GpuRtVertex
{
    public Float4 PosU;    // xyz = local position, w = uv.x
    public Float4 NormalV; // xyz = local normal,   w = uv.y
}

/// <summary>160-byte unified GPU ray tracing instance matching <c>XEngineRtInstance</c> in <c>UnifiedRayTracing.hlsl</c>.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GpuRtInstance
{
    public const uint InstFlagOpaque = 0x00000100u;
    public const uint InstFlagAlphaClip = 0x00000200u;
    public const uint InstFlagCullBack = 0x00000400u;
    public const uint InstFlagFrontCcw = 0x00000800u;

    public Float4x4 LocalToWorld;
    public Float4x4 WorldToLocal;
    public UInt4 GeometryInfo; // x = vertexOffset, y = indexOffset, z = materialIndex, w = packedFlagsMask
    public UInt4 BvhInfo;      // x = blasNodeOffset, y = blasTriOffset, z = customInstanceId, w = subMeshFlags
}

/// <summary>48-byte unified GPU ray tracing material matching <c>XEngineRtMaterial</c> in <c>UnifiedRayTracing.hlsl</c>.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GpuRtMaterial
{
    public Float4 AlbedoOpacity;             // rgb = albedo, a = opacity
    public Float4 EmissionAlphaCutoff;       // rgb = emission, a = alphaClip ? threshold : -1.0
    public Float4 RoughnessMetallicIorTrans; // x = roughness, y = metallic, z = ior, w = transmission

    public static GpuRtMaterial FromDesc(in RayTracingMaterialDesc desc)
    {
        float opacity = Math.Clamp(desc.Opacity, 0f, 1f);
        float cutoff = desc.AlphaClip ? Math.Clamp(desc.AlphaClipThreshold, 0f, 1f) : -1f;
        return new GpuRtMaterial
        {
            AlbedoOpacity = new Float4(desc.Albedo.X, desc.Albedo.Y, desc.Albedo.Z, opacity),
            EmissionAlphaCutoff = new Float4(desc.Emission.X, desc.Emission.Y, desc.Emission.Z, cutoff),
            RoughnessMetallicIorTrans = new Float4(
                Math.Clamp(desc.Roughness, 0.02f, 1f),
                Math.Clamp(desc.Metallic, 0f, 1f),
                desc.Ior > 0.01f ? desc.Ior : 1.5f,
                Math.Clamp(desc.Transmission, 0f, 1f)),
        };
    }
}

/// <summary>32-byte GPU BVH node matching <c>XEngineRtBvhNode</c> in <c>UnifiedRayTracing.hlsl</c>.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GpuRtBvhNode
{
    public Float4 MinLeft;  // xyz = min, w = asfloat(isLeaf ? -(first + 1) : left)
    public Float4 MaxRight; // xyz = max, w = asfloat(isLeaf ? count : right)

    public static GpuRtBvhNode CreateEmptySentinel() => new()
    {
        MinLeft = new Float4(0f, 0f, 0f, BitConverter.Int32BitsToSingle(0)),
        MaxRight = new Float4(0f, 0f, 0f, BitConverter.Int32BitsToSingle(0)),
    };
}

/// <summary>48-byte pre-flattened GPU BVH triangle matching <c>XEngineRtBvhTriangle</c> in <c>UnifiedRayTracing.hlsl</c>.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GpuRtBvhTriangle
{
    public Float4 V0PrimIdx; // xyz = v0, w = asfloat(primitiveIndex)
    public Float4 E1;        // xyz = v1 - v0, w = 0
    public Float4 E2;        // xyz = v2 - v0, w = 0
}
