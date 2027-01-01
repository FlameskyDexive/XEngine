// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Runtime.Resources;

namespace XEngine.Runtime.RHI;

/// <summary>Categorization of a live GPU allocation reported by an <see cref="IGraphicsDevice"/>.</summary>
public enum RhiResourceCategory : byte
{
    Texture = 0,
    RenderTexture = 1,
    Buffer = 2,
    AccelerationStructure = 3,
    Pipeline = 4,
    Swapchain = 5,
    Other = 6,
}

/// <summary>One live GPU resource tracked by a graphics backend.</summary>
public readonly record struct RhiResourceEntry(
    uint Handle,
    string Name,
    RhiResourceCategory Category,
    long SizeBytes,
    int Width,
    int Height,
    int DepthOrLayers,
    int MipLevels,
    int SampleCount,
    string Format);

/// <summary>
/// Point-in-time GPU / VRAM memory snapshot returned by <see cref="IGraphicsDevice.TryCaptureMemorySnapshot"/>.
/// Distinguishes engine-tracked GPU allocations (<see cref="TotalAllocatedBytes"/>) from OS/driver
/// process usage (<see cref="AdapterCurrentUsageBytes"/>) and hardware VRAM budget
/// (<see cref="AdapterBudgetBytes"/>).
/// </summary>
public readonly record struct RhiMemorySnapshot(
    GraphicsBackend Backend,
    string AdapterName,
    long TotalAllocatedBytes,
    long AdapterBudgetBytes,
    long AdapterCurrentUsageBytes,
    long TextureBytes,
    long RenderTextureBytes,
    long BufferBytes,
    long AccelStructBytes,
    int TextureCount,
    int RenderTextureCount,
    int BufferCount,
    int PipelineCount,
    int AccelStructCount,
    RhiResourceEntry[] Resources);

/// <summary>Shared byte-size estimators for RHI backend memory snapshots.</summary>
internal static class RhiMemoryHelper
{
    public static long EstimateImageBytes(
        TextureImageFormat engineFormat,
        TextureType type,
        uint width,
        uint height,
        uint depth,
        uint mipLevels,
        uint sampleCount)
    {
        uint w = Math.Max(1u, width);
        uint h = Math.Max(1u, height);
        uint d = Math.Max(1u, depth);
        uint mips = Math.Max(1u, mipLevels);
        uint samples = Math.Max(1u, sampleCount);
        uint faces = type == TextureType.TextureCubeMap ? 6u : 1u;

        long total = 0;
        for (uint m = 0; m < mips; m++)
        {
            long sliceBytes = Texture.GetDataSize(engineFormat, w, h);
            long levelBytes = type == TextureType.Texture3D
                ? sliceBytes * d
                : sliceBytes * d * faces;
            total += levelBytes * samples;
            if (w == 1 && h == 1 && (type != TextureType.Texture3D || d == 1))
                break;
            w = Math.Max(1u, w >> 1);
            h = Math.Max(1u, h >> 1);
            if (type == TextureType.Texture3D)
                d = Math.Max(1u, d >> 1);
        }
        return total;
    }
}
