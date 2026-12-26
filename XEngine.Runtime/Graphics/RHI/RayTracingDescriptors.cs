// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Runtime.InteropServices;

using XEngine.Vector;

namespace XEngine.Runtime.RHI;

/// <summary>Hierarchy level of a ray-tracing acceleration structure.</summary>
public enum AccelerationStructureLevel : byte
{
    /// <summary>Bottom-level acceleration structure holding triangle or procedural mesh geometry.</summary>
    BottomLevel = 0,
    /// <summary>Top-level acceleration structure holding transformed instances of BLAS entries.</summary>
    TopLevel = 1,
}

/// <summary>Build hints controlling ray-tracing acceleration structure quality, memory, and refit support.</summary>
[Flags]
public enum AccelerationStructureBuildFlags : uint
{
    None = 0,
    AllowUpdate = 1 << 0,
    AllowCompaction = 1 << 1,
    PreferFastTrace = 1 << 2,
    PreferFastBuild = 1 << 3,
    MinimizeMemory = 1 << 4,
}

/// <summary>Per-geometry intersection flags for a triangle slice in a BLAS.</summary>
[Flags]
public enum RayTracingGeometryFlags : uint
{
    None = 0,
    /// <summary>Geometry is fully opaque and may skip any-hit evaluation.</summary>
    Opaque = 1 << 0,
    /// <summary>Guarantees at most one any-hit invocation per ray-triangle pair.</summary>
    NoDuplicateAnyHitInvocation = 1 << 1,
}

/// <summary>Per-instance flags in a TLAS matching DXR / Vulkan / Metal bit semantics.</summary>
[Flags]
public enum RayTracingInstanceFlags : byte
{
    None = 0,
    TriangleCullDisable = 1 << 0,
    TriangleFrontCounterClockwise = 1 << 1,
    ForceOpaque = 1 << 2,
    ForceNonOpaque = 1 << 3,
}

/// <summary>Triangle mesh slice supplied to <see cref="CommandBuffer.BuildBottomLevelAS"/>.</summary>
public readonly struct RayTracingTriangleGeometryDesc
{
    public GraphicsBuffer VertexBuffer { get; init; }
    public uint VertexByteOffset { get; init; }
    public uint VertexCount { get; init; }
    public uint VertexStride { get; init; }
    public GraphicsBuffer? IndexBuffer { get; init; }
    public uint IndexByteOffset { get; init; }
    public uint IndexCount { get; init; }
    public bool Index32Bit { get; init; }
    public RayTracingGeometryFlags Flags { get; init; }
}

/// <summary>
/// Backend-neutral 64-byte TLAS instance record. Stores the 3×4 row-major affine local-to-world
/// matrix, 24-bit user InstanceID + 8-bit visibility mask, 24-bit SBT offset + 8-bit flags, and
/// the engine BLAS handle (resolved to native GPU address / handle during TLAS build).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct RayTracingInstanceDesc
{
    public Float4 TransformRow0;
    public Float4 TransformRow1;
    public Float4 TransformRow2;
    public uint InstanceIDAndMask;
    public uint SbtOffsetAndFlags;
    public uint BlasHandle;
    public uint Reserved;

    public uint InstanceID => InstanceIDAndMask & 0x00FF_FFFFu;
    public byte InstanceMask => (byte)((InstanceIDAndMask >> 24) & 0xFFu);
    public uint ShaderBindingTableOffset => SbtOffsetAndFlags & 0x00FF_FFFFu;
    public RayTracingInstanceFlags Flags => (RayTracingInstanceFlags)((SbtOffsetAndFlags >> 24) & 0xFFu);

    /// <summary>
    /// Creates an instance descriptor from an XEngine column-vector <see cref="Float4x4"/>
    /// local-to-world matrix (<c>c3</c> holds translation).
    /// </summary>
    public static RayTracingInstanceDesc Create(
        in Float4x4 localToWorld,
        GraphicsAccelerationStructure blas,
        uint instanceId = 0,
        byte mask = 0xFF,
        uint sbtOffset = 0,
        RayTracingInstanceFlags flags = RayTracingInstanceFlags.None)
    {
        ArgumentNullException.ThrowIfNull(blas);
        if (blas.Level != AccelerationStructureLevel.BottomLevel)
            throw new ArgumentException("TLAS instances must reference a BottomLevel acceleration structure.", nameof(blas));
        return Create(in localToWorld, blas.Handle, instanceId, mask, sbtOffset, flags);
    }

    public static RayTracingInstanceDesc Create(
        in Float4x4 localToWorld,
        uint blasHandle,
        uint instanceId = 0,
        byte mask = 0xFF,
        uint sbtOffset = 0,
        RayTracingInstanceFlags flags = RayTracingInstanceFlags.None)
    {
        return new RayTracingInstanceDesc
        {
            TransformRow0 = new Float4(localToWorld.c0.X, localToWorld.c1.X, localToWorld.c2.X, localToWorld.c3.X),
            TransformRow1 = new Float4(localToWorld.c0.Y, localToWorld.c1.Y, localToWorld.c2.Y, localToWorld.c3.Y),
            TransformRow2 = new Float4(localToWorld.c0.Z, localToWorld.c1.Z, localToWorld.c2.Z, localToWorld.c3.Z),
            InstanceIDAndMask = (instanceId & 0x00FF_FFFFu) | ((uint)mask << 24),
            SbtOffsetAndFlags = (sbtOffset & 0x00FF_FFFFu) | ((uint)flags << 24),
            BlasHandle = blasHandle,
            Reserved = 0,
        };
    }
}
