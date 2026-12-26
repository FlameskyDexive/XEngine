// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace XEngine.Runtime;

/// <summary>
/// Shared payload sizes for ray-tracing opcodes. Every backend skip table and the Frame Debugger
/// invoke this through <see cref="ComputeCommandLayout.TrySkip"/> so command streams never desync
/// on backends without hardware ray tracing.
/// </summary>
internal static class RayTracingCommandLayout
{
    public static bool TrySkip(
        CommandOpcode op,
        ReadOnlySpan<byte> stream,
        ref int pos,
        IReadOnlyList<object?> objects)
    {
        switch (op)
        {
            case CommandOpcode.CreateAccelerationStructure:
            case CommandOpcode.DisposeAccelerationStructure:
                _ = objects[ReadU16(stream, ref pos)];
                return true;
            case CommandOpcode.BuildBottomLevelAS:
                _ = objects[ReadU16(stream, ref pos)];
                _ = objects[ReadU16(stream, ref pos)];
                pos += 1; // isUpdate flag
                return true;
            case CommandOpcode.BuildTopLevelAS:
                _ = objects[ReadU16(stream, ref pos)];
                _ = objects[ReadU16(stream, ref pos)];
                _ = objects[ReadU16(stream, ref pos)]; // optional GraphicsAccelerationStructure[] blasRefs
                pos += 1; // isUpdate flag
                return true;
            case CommandOpcode.SetAccelerationStructure:
                pos += sizeof(ushort); // interned uniform name id
                _ = objects[ReadU16(stream, ref pos)];
                return true;
            case CommandOpcode.CreateRayTracingPipeline:
            case CommandOpcode.DisposeRayTracingPipeline:
                _ = objects[ReadU16(stream, ref pos)];
                return true;
            case CommandOpcode.DispatchRays:
                _ = objects[ReadU16(stream, ref pos)];
                pos += sizeof(uint) * 4; // width, height, depth, missShaderIndex
                return true;
            default:
                return false;
        }
    }

    internal static void ResolveInstanceBlasHandles(
        RHI.RayTracingInstanceDesc[] instances,
        GraphicsAccelerationStructure[]? blasRefs)
    {
        if (blasRefs == null)
            return;
        int count = Math.Min(instances.Length, blasRefs.Length);
        for (int i = 0; i < count; i++)
        {
            GraphicsAccelerationStructure? blas = blasRefs[i];
            if (blas != null)
                instances[i].BlasHandle = blas.Handle;
        }
    }

    private static ushort ReadU16(ReadOnlySpan<byte> s, ref int pos)
    {
        ushort v = MemoryMarshal.Read<ushort>(s.Slice(pos));
        pos += sizeof(ushort);
        return v;
    }
}
