// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Runtime.Resources;

namespace XEngine.Runtime;

/// <summary>Estimates resource payload sizes, excluding allocator and driver overhead.</summary>
public static class AssetMemory
{
    /// <summary>Returns zero for unknown or unallocated resources. Reading live properties counts as use.</summary>
    public static long EstimateBytes(EngineObject asset)
    {
        if (asset.IsDisposed) return 0;
        try
        {
            return asset switch
            {
                Texture2D t => TextureBytes(t, t.Width, t.Height),
                Texture2DArray t => TextureBytes(t, t.Width, t.Height) * t.Layers,
                Texture3D t => TextureBytes(t, t.Width, t.Height, t.Depth),
                Cubemap t => TextureBytes(t, t.Size, t.Size, levels: t.MipLevels) * 6,
                RenderTexture rt => TargetBytes(rt),
                Mesh mesh => EstimateMesh(mesh),
                AudioClip clip => (long)clip.DataSize,
                Material => Math.Max(asset.CachedPayloadBytes, 1024L),
                Shader => Math.Max(asset.CachedPayloadBytes, 4096L),
                AnimationClip => Math.Max(asset.CachedPayloadBytes, 2048L),
                _ => Math.Max(0L, asset.CachedPayloadBytes)
            };
        }
        catch (Exception e) when (e is ObjectDisposedException or OverflowException or ArgumentException
            or NotSupportedException) { return 0; }
    }

    private static long TextureBytes(Texture t, uint width, uint height, uint depth = 1, int? levels = null)
    {
        long total = 0;
        int remaining = levels ?? (t.IsMipmapped ? 32 : 1);
        while (remaining-- > 0 && width > 0 && height > 0 && depth > 0)
        {
            total += (long)Texture.GetDataSize(t.ImageFormat, width, height) * depth;
            if (width == 1 && height == 1 && depth == 1) break;
            width = Math.Max(1u, width >> 1);
            height = Math.Max(1u, height >> 1);
            depth = Math.Max(1u, depth >> 1);
        }
        return total;
    }

    private static long TargetBytes(RenderTexture rt)
    {
        long total = 0;
        if (rt.InternalTextures != null)
            foreach (var t in rt.InternalTextures)
                if (t != null) total += EstimateBytes(t);
        if (rt.InternalDepth != null) total += EstimateBytes(rt.InternalDepth);
        return total;
    }

    private static long EstimateMesh(Mesh mesh)
    {
        long total = 0;
        int vc = mesh.VertexCount;

        total += vc * 12; // Vertices (Float3)
        if (mesh.HasNormals) total += vc * 12;
        if (mesh.HasTangents) total += vc * 16;
        if (mesh.HasColors) total += vc * 16;
        if (mesh.HasColors32) total += vc * 4;
        if (mesh.HasUV) total += vc * 8;
        if (mesh.HasUV2) total += vc * 8;
        if (mesh.HasBoneIndices) total += vc * 16;
        if (mesh.HasBoneWeights) total += vc * 16;

        total += mesh.IndexCount * (mesh.IndexFormat == IndexFormat.UInt16 ? 2 : 4);
        return total;
    }
}
