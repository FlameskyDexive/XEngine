// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Runtime.InteropServices;

namespace XEngine.Runtime.Backends.Metal.Native;

[StructLayout(LayoutKind.Sequential)]
internal struct MTLAccelerationStructureSizes
{
    public nuint AccelerationStructureSize;
    public nuint BuildScratchBufferSize;
    public nuint RefitScratchBufferSize;
}

/// <summary>Metal 64-byte MTLAccelerationStructureInstanceDescriptor (column-major 4x3 float matrix + metadata).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct MTLAccelerationStructureInstanceDescriptor
{
    public float M00, M01, M02; // column 0
    public float M10, M11, M12; // column 1
    public float M20, M21, M22; // column 2
    public float M30, M31, M32; // column 3 (translation)
    public uint Options;
    public uint Mask;
    public uint IntersectionFunctionTableOffset;
    public uint AccelerationStructureIndex;
}

/// <summary>
/// ObjC runtime P/Invoke surface for Apple Metal 2.3+ hardware ray tracing
/// (<c>MTLAccelerationStructure</c>, <c>MTLAccelerationStructureCommandEncoder</c>).
/// Loaded lazily on macOS/iOS so non-Apple hosts compile cleanly with zero native dependencies.
/// </summary>
internal static unsafe class MetalRayTracingNative
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    [DllImport(ObjC, EntryPoint = "objc_getClass")]
    private static extern nint objc_getClass(string name);

    [DllImport(ObjC, EntryPoint = "sel_registerName")]
    private static extern nint sel_registerName(string name);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint objc_msgSend(nint receiver, nint selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint objc_msgSend_nint(nint receiver, nint selector, nint arg0);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint objc_msgSend_nuint(nint receiver, nint selector, nuint arg0);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void objc_msgSend_nint_nuint(nint receiver, nint selector, nint arg0, nuint arg1);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern MTLAccelerationStructureSizes objc_msgSend_sizes(nint receiver, nint selector, nint desc);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void objc_msgSend_buildAS(
        nint encoder, nint selector, nint accelStruct, nint descriptor, nint scratchBuffer, nuint scratchOffset);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void objc_msgSend_refitAS(
        nint encoder, nint selector, nint srcAS, nint descriptor, nint dstAS, nint scratchBuffer, nuint scratchOffset);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint objc_msgSend_arrayWithObjectsCount(nint cls, nint selector, nint* objects, nuint count);

    private static bool s_initialized;
    private static nint s_nsArrayClass;
    private static nint s_triGeomDescClass;
    private static nint s_primDescClass;
    private static nint s_instDescClass;

    private static nint s_descriptor;
    private static nint s_arrayWithObjectsCount;
    private static nint s_setVertexBuffer;
    private static nint s_setVertexBufferOffset;
    private static nint s_setVertexStride;
    private static nint s_setIndexBuffer;
    private static nint s_setIndexBufferOffset;
    private static nint s_setIndexType;
    private static nint s_setTriangleCount;
    private static nint s_setOpaque;
    private static nint s_setAllowDuplicateIntersectionFunctionInvocation;
    private static nint s_setGeometryDescriptors;
    private static nint s_setUsage;
    private static nint s_setInstanceDescriptorBuffer;
    private static nint s_setInstanceCount;
    private static nint s_setInstancedAccelerationStructures;
    private static nint s_accelerationStructureSizesWithDescriptor;
    private static nint s_newAccelerationStructureWithSize;
    private static nint s_accelerationStructureCommandEncoder;
    private static nint s_buildAccelerationStructure;
    private static nint s_refitAccelerationStructure;
    private static nint s_setAccelerationStructureAtBufferIndex;
    private static nint s_useResourceUsage;

    private static void EnsureInitialized()
    {
        if (s_initialized)
            return;
        s_nsArrayClass = objc_getClass("NSArray");
        s_triGeomDescClass = objc_getClass("MTLAccelerationStructureTriangleGeometryDescriptor");
        s_primDescClass = objc_getClass("MTLPrimitiveAccelerationStructureDescriptor");
        s_instDescClass = objc_getClass("MTLInstanceAccelerationStructureDescriptor");

        s_descriptor = sel_registerName("descriptor");
        s_arrayWithObjectsCount = sel_registerName("arrayWithObjects:count:");
        s_setVertexBuffer = sel_registerName("setVertexBuffer:");
        s_setVertexBufferOffset = sel_registerName("setVertexBufferOffset:");
        s_setVertexStride = sel_registerName("setVertexStride:");
        s_setIndexBuffer = sel_registerName("setIndexBuffer:");
        s_setIndexBufferOffset = sel_registerName("setIndexBufferOffset:");
        s_setIndexType = sel_registerName("setIndexType:");
        s_setTriangleCount = sel_registerName("setTriangleCount:");
        s_setOpaque = sel_registerName("setOpaque:");
        s_setAllowDuplicateIntersectionFunctionInvocation = sel_registerName("setAllowDuplicateIntersectionFunctionInvocation:");
        s_setGeometryDescriptors = sel_registerName("setGeometryDescriptors:");
        s_setUsage = sel_registerName("setUsage:");
        s_setInstanceDescriptorBuffer = sel_registerName("setInstanceDescriptorBuffer:");
        s_setInstanceCount = sel_registerName("setInstanceCount:");
        s_setInstancedAccelerationStructures = sel_registerName("setInstancedAccelerationStructures:");
        s_accelerationStructureSizesWithDescriptor = sel_registerName("accelerationStructureSizesWithDescriptor:");
        s_newAccelerationStructureWithSize = sel_registerName("newAccelerationStructureWithSize:");
        s_accelerationStructureCommandEncoder = sel_registerName("accelerationStructureCommandEncoder");
        s_buildAccelerationStructure = sel_registerName("buildAccelerationStructure:descriptor:scratchBuffer:scratchBufferOffset:");
        s_refitAccelerationStructure = sel_registerName("refitAccelerationStructure:descriptor:destination:scratchBuffer:scratchBufferOffset:");
        s_setAccelerationStructureAtBufferIndex = sel_registerName("setAccelerationStructure:atBufferIndex:");
        s_useResourceUsage = sel_registerName("useResource:usage:");
        s_initialized = true;
    }

    internal static nint NewTriangleGeometryDescriptor(
        nint vertexBuffer, nuint vertexOffset, nuint vertexStride,
        nint indexBuffer, nuint indexOffset, bool index32Bit,
        nuint triangleCount, bool opaque, bool noDuplicateAnyHit)
    {
        EnsureInitialized();
        nint desc = objc_msgSend(s_triGeomDescClass, s_descriptor);
        objc_msgSend_nint(desc, s_setVertexBuffer, vertexBuffer);
        objc_msgSend_nuint(desc, s_setVertexBufferOffset, vertexOffset);
        objc_msgSend_nuint(desc, s_setVertexStride, vertexStride);
        if (indexBuffer != 0)
        {
            objc_msgSend_nint(desc, s_setIndexBuffer, indexBuffer);
            objc_msgSend_nuint(desc, s_setIndexBufferOffset, indexOffset);
            objc_msgSend_nuint(desc, s_setIndexType, index32Bit ? 1u : 0u); // MTLIndexTypeUInt32=1, UInt16=0
        }
        objc_msgSend_nuint(desc, s_setTriangleCount, triangleCount);
        objc_msgSend_nuint(desc, s_setOpaque, opaque ? 1u : 0u);
        objc_msgSend_nuint(desc, s_setAllowDuplicateIntersectionFunctionInvocation, noDuplicateAnyHit ? 0u : 1u);
        return desc;
    }

    internal static nint NewPrimitiveDescriptor(nint* geometryDescriptors, int count, nuint usage)
    {
        EnsureInitialized();
        nint array = objc_msgSend_arrayWithObjectsCount(s_nsArrayClass, s_arrayWithObjectsCount, geometryDescriptors, (nuint)count);
        nint desc = objc_msgSend(s_primDescClass, s_descriptor);
        objc_msgSend_nint(desc, s_setGeometryDescriptors, array);
        objc_msgSend_nuint(desc, s_setUsage, usage);
        return desc;
    }

    internal static nint NewInstanceDescriptor(nint instanceBuffer, nuint instanceCount, nint* blasHandles, int blasCount, nuint usage)
    {
        EnsureInitialized();
        nint array = objc_msgSend_arrayWithObjectsCount(s_nsArrayClass, s_arrayWithObjectsCount, blasHandles, (nuint)blasCount);
        nint desc = objc_msgSend(s_instDescClass, s_descriptor);
        objc_msgSend_nint(desc, s_setInstanceDescriptorBuffer, instanceBuffer);
        objc_msgSend_nuint(desc, s_setInstanceCount, instanceCount);
        objc_msgSend_nint(desc, s_setInstancedAccelerationStructures, array);
        objc_msgSend_nuint(desc, s_setUsage, usage);
        return desc;
    }

    internal static MTLAccelerationStructureSizes GetSizes(nint device, nint descriptor)
    {
        EnsureInitialized();
        return objc_msgSend_sizes(device, s_accelerationStructureSizesWithDescriptor, descriptor);
    }

    internal static nint NewAccelerationStructure(nint device, nuint size)
    {
        EnsureInitialized();
        return objc_msgSend_nuint(device, s_newAccelerationStructureWithSize, size);
    }

    internal static nint NewAccelerationStructureCommandEncoder(nint commandBuffer)
    {
        EnsureInitialized();
        return objc_msgSend(commandBuffer, s_accelerationStructureCommandEncoder);
    }

    internal static void Build(nint encoder, nint accelStruct, nint descriptor, nint scratchBuffer, nuint scratchOffset)
    {
        EnsureInitialized();
        objc_msgSend_buildAS(encoder, s_buildAccelerationStructure, accelStruct, descriptor, scratchBuffer, scratchOffset);
    }

    internal static void Refit(nint encoder, nint srcAS, nint descriptor, nint dstAS, nint scratchBuffer, nuint scratchOffset)
    {
        EnsureInitialized();
        objc_msgSend_refitAS(encoder, s_refitAccelerationStructure, srcAS, descriptor, dstAS, scratchBuffer, scratchOffset);
    }

    internal static void SetComputeAccelerationStructure(nint computeEncoder, nint accelStruct, nuint bufferIndex)
    {
        EnsureInitialized();
        objc_msgSend_nint_nuint(computeEncoder, s_setAccelerationStructureAtBufferIndex, accelStruct, bufferIndex);
    }

    internal static void UseResourceRead(nint computeEncoder, nint resource)
    {
        EnsureInitialized();
        objc_msgSend_nint_nuint(computeEncoder, s_useResourceUsage, resource, 1u); // MTLResourceUsageRead = 1
    }
}
