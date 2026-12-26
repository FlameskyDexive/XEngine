// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Runtime.InteropServices;

using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering.RayTracing;

/// <summary>Per-texel world-space sample point rasterized from lightmap UV1 into an atlas grid.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct GpuBakeTexel
{
    /// <summary>xyz = world position, w = valid flag (1 = covered by triangle, 0 = empty).</summary>
    public Float4 PosValid;
    /// <summary>xyz = world shading normal, w = 0.</summary>
    public Float4 Normal;
}

/// <summary>GPU light descriptor matching <c>LightmapBake.shader</c>.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct GpuBakeLight
{
    /// <summary>x = type (0=Directional, 1=Point, 2=Spot), yzw = world position.</summary>
    public Float4 TypePos;
    /// <summary>xyz = direction TO light (Directional) or forward (Spot), w = range.</summary>
    public Float4 DirRange;
    /// <summary>rgb = linear color, a = intensity.</summary>
    public Float4 ColorIntensity;
    /// <summary>x = cosOuter, y = cosInner, z = castShadows (&gt;0.5), w = shapeRadius.</summary>
    public Float4 SpotShadow;

    public static GpuBakeLight Directional(Float3 directionToLight, Float3 color, float intensity = 1f, bool castShadows = true)
    {
        Float3 d = Float3.NormalizeSafe(directionToLight, Float3.UnitY);
        return new GpuBakeLight
        {
            TypePos = new Float4(0f, 0f, 0f, 0f),
            DirRange = new Float4(d.X, d.Y, d.Z, 1e5f),
            ColorIntensity = new Float4(color.X, color.Y, color.Z, intensity),
            SpotShadow = new Float4(0f, 0f, castShadows ? 1f : 0f, 0f),
        };
    }

    public static GpuBakeLight Point(Float3 position, Float3 color, float intensity = 1f, float range = 20f, bool castShadows = true, float radius = 0.1f)
    {
        return new GpuBakeLight
        {
            TypePos = new Float4(1f, position.X, position.Y, position.Z),
            DirRange = new Float4(0f, -1f, 0f, Math.Max(range, 0.01f)),
            ColorIntensity = new Float4(color.X, color.Y, color.Z, intensity),
            SpotShadow = new Float4(0f, 0f, castShadows ? 1f : 0f, Math.Max(radius, 0f)),
        };
    }

    public static GpuBakeLight Spot(
        Float3 position,
        Float3 forwardDir,
        Float3 color,
        float intensity = 1f,
        float range = 20f,
        float outerHalfAngleDegrees = 35f,
        float innerHalfAngleDegrees = 20f,
        bool castShadows = true)
    {
        Float3 fwd = Float3.NormalizeSafe(forwardDir, Float3.UnitZ);
        float cosOuter = MathF.Cos(Math.Clamp(outerHalfAngleDegrees, 0.5f, 89f) * (MathF.PI / 180f));
        float cosInner = MathF.Cos(Math.Clamp(innerHalfAngleDegrees, 0.1f, outerHalfAngleDegrees) * (MathF.PI / 180f));
        return new GpuBakeLight
        {
            TypePos = new Float4(2f, position.X, position.Y, position.Z),
            DirRange = new Float4(fwd.X, fwd.Y, fwd.Z, Math.Max(range, 0.01f)),
            ColorIntensity = new Float4(color.X, color.Y, color.Z, intensity),
            SpotShadow = new Float4(cosOuter, cosInner, castShadows ? 1f : 0f, 0f),
        };
    }
}

/// <summary>Configuration options for <see cref="GpuLightmapBaker"/> (RT-6b).</summary>
public struct GpuLightmapBakeOptions
{
    public int Bounces;
    public int Samples;
    public int SamplesPerPass;
    public int ProbeSamples;
    public Float3 SkyColor;
    public float SkyIntensity;
    public bool IgnoreAlbedo;
    public bool DoBackfaceCull;
    public int DilatePixels;
    public float MaxRgbMRange;

    public static GpuLightmapBakeOptions Default => new()
    {
        Bounces = 3,
        Samples = 64,
        SamplesPerPass = 16,
        ProbeSamples = 128,
        SkyColor = new Float3(0.05f, 0.06f, 0.08f),
        SkyIntensity = 1f,
        IgnoreAlbedo = false,
        DoBackfaceCull = false,
        DilatePixels = 4,
        MaxRgbMRange = 8f,
    };
}

/// <summary>
/// RT-6b: Unified GPU Lightmap &amp; L2 Spherical Harmonics Probe Baker.
/// Runs identical HLSL code (<see cref="DefaultShader.LightmapBake"/>) via <see cref="RayTracingContext"/>
/// on Hardware RayQuery (D3D12 DXR 1.1 / Vulkan KHR / Metal 2.3+) or GPU Compute SAH BVH fallback,
/// supporting progressive multi-pass texel baking, conservative UV1 atlas rasterization, seam dilation,
/// RGBM encoding (compatible with Photonic's runtime shader decoder), and L2 SH light probe baking.
/// </summary>
public sealed class GpuLightmapBaker : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct GpuBakeParamsNative
    {
        public Float4 CountsSamples;
        public Float4 BounceFlags;
        public Float4 SkyColorInt;
    }

    private readonly RayTracingContext _context;
    private IRayTracingShader? _texelShader;
    private IRayTracingShader? _probeShader;
    private GraphicsBuffer? _paramsBuffer;
    private bool _disposed;

    public RayTracingContext Context => _context;
    public RayTracingBackend ActiveBackend => _context.ActiveBackend;

    public GpuLightmapBaker(RayTracingContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
    }

    private IRayTracingShader GetOrCreateShader(ref IRayTracingShader? slot, string passName)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (slot != null)
            return slot;

        Shader asset = Shader.LoadDefault(DefaultShader.LightmapBake);
        if (ReferenceEquals(_context.Device, Graphics.Device))
        {
            slot = _context.CreateShader(asset, passName);
        }
        else
        {
            string hlsl = asset.GetPass(passName).HlslComputeSource;
            slot = _context.CreateShaderFromSource($"{asset.Name}/{passName}", hlsl);
        }
        return slot;
    }

    private GraphicsBuffer UploadParams(CommandBuffer cmd, in GpuBakeParamsNative data)
    {
        uint size = (uint)Marshal.SizeOf<GpuBakeParamsNative>();
        GpuBakeParamsNative copy = data;
        ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref copy, 1));
        if (_paramsBuffer != null && !_paramsBuffer.IsDisposed && _paramsBuffer.SizeInBytes == size)
        {
            cmd.UpdateBuffer(_paramsBuffer, bytes, 0u);
            return _paramsBuffer;
        }
        if (_paramsBuffer != null && !_paramsBuffer.IsDisposed)
        {
            cmd.EncodeDisposeBuffer(_paramsBuffer);
            _paramsBuffer.Handle = 0;
        }
        var created = new GraphicsBuffer(BufferType.StructuredBuffer, size, size, _context.Device);
        cmd.EncodeCreateBuffer(created, dynamic: false, bytes);
        _paramsBuffer = created;
        return created;
    }

    /// <summary>Encodes one progressive lightmap texel bake pass into <paramref name="cmd"/>.</summary>
    public void EncodeBakeTexels(
        CommandBuffer cmd,
        IRayTracingAccelStruct accelStruct,
        GraphicsBuffer texelsBuffer,
        GraphicsBuffer lightsBuffer,
        GraphicsBuffer outIrradianceBuffer,
        int texelCount,
        int lightCount,
        int baseSampleIndex,
        int samplesPerPass,
        in GpuLightmapBakeOptions options)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        ArgumentNullException.ThrowIfNull(accelStruct);
        ArgumentNullException.ThrowIfNull(texelsBuffer);
        ArgumentNullException.ThrowIfNull(lightsBuffer);
        ArgumentNullException.ThrowIfNull(outIrradianceBuffer);
        if (texelCount <= 0) return;

        var gpu = new GpuBakeParamsNative
        {
            CountsSamples = new Float4(texelCount, Math.Max(lightCount, 0), Math.Max(baseSampleIndex, 0), Math.Max(samplesPerPass, 1)),
            BounceFlags = new Float4(Math.Clamp(options.Bounces, 0, 8), options.IgnoreAlbedo ? 1f : 0f, options.DoBackfaceCull ? 1f : 0f, 1f),
            SkyColorInt = new Float4(options.SkyColor.X, options.SkyColor.Y, options.SkyColor.Z, Math.Max(options.SkyIntensity, 0f)),
        };

        GraphicsBuffer paramsBuf = UploadParams(cmd, in gpu);
        IRayTracingShader shader = GetOrCreateShader(ref _texelShader, "BakeTexels");
        shader.SetBuffer(cmd, "_Texels", texelsBuffer);
        shader.SetBuffer(cmd, "_Lights", lightsBuffer);
        shader.SetBuffer(cmd, "_Params", paramsBuf);
        shader.SetBuffer(cmd, "_OutIrradiance", outIrradianceBuffer);
        shader.Dispatch(cmd, accelStruct, (uint)texelCount, 1u, 1u);
        cmd.ResourceBarrier(GpuBarrierKind.ComputeToCompute, outIrradianceBuffer);
    }

    /// <summary>Encodes one L2 Spherical Harmonics light probe bake pass into <paramref name="cmd"/>.</summary>
    public void EncodeBakeProbes(
        CommandBuffer cmd,
        IRayTracingAccelStruct accelStruct,
        GraphicsBuffer probePositionsBuffer,
        GraphicsBuffer lightsBuffer,
        GraphicsBuffer outProbeShBuffer,
        int probeCount,
        int lightCount,
        int seed,
        in GpuLightmapBakeOptions options)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        ArgumentNullException.ThrowIfNull(accelStruct);
        ArgumentNullException.ThrowIfNull(probePositionsBuffer);
        ArgumentNullException.ThrowIfNull(lightsBuffer);
        ArgumentNullException.ThrowIfNull(outProbeShBuffer);
        if (probeCount <= 0) return;

        int probeSamples = Math.Clamp(options.ProbeSamples <= 0 ? 128 : options.ProbeSamples, 16, 512);
        var gpu = new GpuBakeParamsNative
        {
            CountsSamples = new Float4(probeCount, Math.Max(lightCount, 0), Math.Max(seed, 0), probeSamples),
            BounceFlags = new Float4(Math.Clamp(options.Bounces, 0, 8), options.IgnoreAlbedo ? 1f : 0f, options.DoBackfaceCull ? 1f : 0f, 1f),
            SkyColorInt = new Float4(options.SkyColor.X, options.SkyColor.Y, options.SkyColor.Z, Math.Max(options.SkyIntensity, 0f)),
        };

        GraphicsBuffer paramsBuf = UploadParams(cmd, in gpu);
        IRayTracingShader shader = GetOrCreateShader(ref _probeShader, "BakeProbes");
        shader.SetBuffer(cmd, "_ProbePositions", probePositionsBuffer);
        shader.SetBuffer(cmd, "_Lights", lightsBuffer);
        shader.SetBuffer(cmd, "_Params", paramsBuf);
        shader.SetBuffer(cmd, "_OutProbeSH", outProbeShBuffer);
        shader.Dispatch(cmd, accelStruct, (uint)probeCount, 1u, 1u);
        cmd.ResourceBarrier(GpuBarrierKind.ComputeToCompute, outProbeShBuffer);
    }

    /// <summary>
    /// Synchronously bakes <paramref name="texels"/> on the GPU in progressive chunks of
    /// <c>options.SamplesPerPass</c> and reads back linear HDR irradiance (<see cref="Float4"/> per texel).
    /// </summary>
    public Float4[] BakeTexelsSync(
        IRayTracingAccelStruct accelStruct,
        ReadOnlySpan<GpuBakeTexel> texels,
        ReadOnlySpan<GpuBakeLight> lights,
        in GpuLightmapBakeOptions options)
    {
        int count = texels.Length;
        if (count == 0)
            return Array.Empty<Float4>();

        IGraphicsDevice device = _context.Device;
        GpuBakeLight[] lightData = lights.Length > 0 ? lights.ToArray() : new[] { default(GpuBakeLight) };
        int activeLights = lights.Length;

        uint texelBytes = (uint)(count * Marshal.SizeOf<GpuBakeTexel>());
        uint lightBytes = (uint)(lightData.Length * Marshal.SizeOf<GpuBakeLight>());
        uint outBytes = (uint)(count * Marshal.SizeOf<Float4>());

        var texelsBuf = new GraphicsBuffer(BufferType.StructuredBuffer, texelBytes, (uint)Marshal.SizeOf<GpuBakeTexel>(), device);
        var lightsBuf = new GraphicsBuffer(BufferType.StructuredBuffer, lightBytes, (uint)Marshal.SizeOf<GpuBakeLight>(), device);
        var outBuf = new GraphicsBuffer(BufferType.StructuredBuffer, outBytes, (uint)Marshal.SizeOf<Float4>(), device);

        try
        {
            var zeroOut = new byte[outBytes];
            using (var initCmd = Graphics.GetCommandBuffer())
            {
                initCmd.EncodeCreateBuffer(texelsBuf, dynamic: false, MemoryMarshal.AsBytes(texels));
                initCmd.EncodeCreateBuffer(lightsBuf, dynamic: false, MemoryMarshal.AsBytes(lightData.AsSpan()));
                initCmd.EncodeCreateBuffer(outBuf, dynamic: false, zeroOut);
                device.Execute(initCmd, wait: true);
            }

            int totalSamples = Math.Max(options.Samples, 1);
            int step = Math.Clamp(options.SamplesPerPass <= 0 ? 16 : options.SamplesPerPass, 1, totalSamples);
            for (int baseSample = 0; baseSample < totalSamples; baseSample += step)
            {
                int batch = Math.Min(step, totalSamples - baseSample);
                using var passCmd = Graphics.GetCommandBuffer();
                EncodeBakeTexels(passCmd, accelStruct, texelsBuf, lightsBuf, outBuf, count, activeLights, baseSample, batch, in options);
                device.Execute(passCmd, wait: true);
            }

            byte[]? raw = TryReadBuffer(device, outBuf, (int)outBytes);
            if (raw == null)
                throw new NotSupportedException($"GPU buffer readback is not implemented for backend {device.Backend}.");

            var result = new Float4[count];
            MemoryMarshal.Cast<byte, Float4>(raw).CopyTo(result);
            return result;
        }
        finally
        {
            using var cleanCmd = Graphics.GetCommandBuffer();
            if (texelsBuf.Handle != 0) cleanCmd.EncodeDisposeBuffer(texelsBuf);
            if (lightsBuf.Handle != 0) cleanCmd.EncodeDisposeBuffer(lightsBuf);
            if (outBuf.Handle != 0) cleanCmd.EncodeDisposeBuffer(outBuf);
            texelsBuf.Handle = lightsBuf.Handle = outBuf.Handle = 0;
            device.Execute(cleanCmd, wait: true);
        }
    }

    /// <summary>
    /// Synchronously bakes L2 Spherical Harmonics light probes on the GPU and returns XEngine's
    /// native <see cref="SphericalHarmonicsL2"/> array.
    /// </summary>
    public SphericalHarmonicsL2[] BakeProbesSync(
        IRayTracingAccelStruct accelStruct,
        ReadOnlySpan<Float3> probePositions,
        ReadOnlySpan<GpuBakeLight> lights,
        in GpuLightmapBakeOptions options,
        int seed = 1)
    {
        int count = probePositions.Length;
        if (count == 0)
            return Array.Empty<SphericalHarmonicsL2>();

        IGraphicsDevice device = _context.Device;
        var pos4 = new Float4[count];
        for (int i = 0; i < count; i++)
            pos4[i] = new Float4(probePositions[i].X, probePositions[i].Y, probePositions[i].Z, 1f);

        GpuBakeLight[] lightData = lights.Length > 0 ? lights.ToArray() : new[] { default(GpuBakeLight) };
        int activeLights = lights.Length;

        uint posBytes = (uint)(count * Marshal.SizeOf<Float4>());
        uint lightBytes = (uint)(lightData.Length * Marshal.SizeOf<GpuBakeLight>());
        uint shBytes = (uint)(count * 9 * Marshal.SizeOf<Float4>());

        var posBuf = new GraphicsBuffer(BufferType.StructuredBuffer, posBytes, (uint)Marshal.SizeOf<Float4>(), device);
        var lightsBuf = new GraphicsBuffer(BufferType.StructuredBuffer, lightBytes, (uint)Marshal.SizeOf<GpuBakeLight>(), device);
        var shBuf = new GraphicsBuffer(BufferType.StructuredBuffer, shBytes, (uint)Marshal.SizeOf<Float4>(), device);

        try
        {
            var zeroSh = new byte[shBytes];
            using (var cmd = Graphics.GetCommandBuffer())
            {
                cmd.EncodeCreateBuffer(posBuf, dynamic: false, MemoryMarshal.AsBytes(pos4.AsSpan()));
                cmd.EncodeCreateBuffer(lightsBuf, dynamic: false, MemoryMarshal.AsBytes(lightData.AsSpan()));
                cmd.EncodeCreateBuffer(shBuf, dynamic: false, zeroSh);
                EncodeBakeProbes(cmd, accelStruct, posBuf, lightsBuf, shBuf, count, activeLights, seed, in options);
                device.Execute(cmd, wait: true);
            }

            byte[]? raw = TryReadBuffer(device, shBuf, (int)shBytes);
            if (raw == null)
                throw new NotSupportedException($"GPU buffer readback is not implemented for backend {device.Backend}.");

            return UnpackProbeSH(MemoryMarshal.Cast<byte, Float4>(raw), count);
        }
        finally
        {
            using var cleanCmd = Graphics.GetCommandBuffer();
            if (posBuf.Handle != 0) cleanCmd.EncodeDisposeBuffer(posBuf);
            if (lightsBuf.Handle != 0) cleanCmd.EncodeDisposeBuffer(lightsBuf);
            if (shBuf.Handle != 0) cleanCmd.EncodeDisposeBuffer(shBuf);
            posBuf.Handle = lightsBuf.Handle = shBuf.Handle = 0;
            device.Execute(cleanCmd, wait: true);
        }
    }

    /// <summary>Returns true if <paramref name="device"/> supports synchronous structured-buffer GPU readback.</summary>
    public static bool SupportsBufferReadback(IGraphicsDevice? device)
    {
        if (device == null) return false;
#if XENGINE_BACKEND_D3D12
        if (device is Backends.D3D12.D3D12GraphicsDevice) return true;
#endif
#if XENGINE_BACKEND_VULKAN
        if (device is Backends.Vulkan.VulkanGraphicsDevice) return true;
#endif
#if XENGINE_BACKEND_METAL
        if (device is Backends.Metal.MetalGraphicsDevice) return true;
#endif
#if XENGINE_BACKEND_WEBGPU
        if (device is Backends.WebGPU.WebGPUGraphicsDevice) return true;
#endif
        return false;
    }

    /// <summary>Reads <paramref name="length"/> bytes back from <paramref name="buffer"/> on supported GPU backends.</summary>
    public static byte[]? TryReadBuffer(IGraphicsDevice device, GraphicsBuffer buffer, int length)
    {
        if (device == null || buffer == null || buffer.Handle == 0 || length <= 0)
            return null;
#if XENGINE_BACKEND_D3D12
        if (device is Backends.D3D12.D3D12GraphicsDevice d12 && d12.Buffers.TryGetValue(buffer.Handle, out var d12Res))
            return d12.ReadBuffer(d12Res, 0, length);
#endif
#if XENGINE_BACKEND_VULKAN
        if (device is Backends.Vulkan.VulkanGraphicsDevice vk && vk.Buffers.TryGetValue(buffer.Handle, out var vkRes))
            return vk.ReadBuffer(vkRes, 0, length);
#endif
#if XENGINE_BACKEND_METAL
        if (device is Backends.Metal.MetalGraphicsDevice mtl && mtl.Buffers.TryGetValue(buffer.Handle, out var mtlRes))
            return mtl.ReadBuffer(mtlRes, 0, length);
#endif
#if XENGINE_BACKEND_WEBGPU
        if (device is Backends.WebGPU.WebGPUGraphicsDevice wgpu && wgpu.Buffers.TryGetValue(buffer.Handle, out var wgpuRes))
            return wgpu.ReadBuffer(wgpuRes, 0, length);
#endif
        return null;
    }

    /// <summary>
    /// Conservatively rasterizes a mesh's lightmap UVs (UV2, or UV0 fallback) transformed by
    /// <paramref name="uvScale"/> and <paramref name="uvOffset"/> into <paramref name="targetTexels"/>
    /// and <paramref name="coverageMask"/> (row-major <c>y * atlasWidth + x</c>).
    /// </summary>
    public static int RasterizeMeshToAtlasGrid(
        Mesh mesh,
        Float4x4 localToWorld,
        Float2 uvScale,
        Float2 uvOffset,
        int atlasWidth,
        int atlasHeight,
        GpuBakeTexel[] targetTexels,
        byte[] coverageMask)
    {
        if (mesh == null || mesh.VertexCount == 0 || atlasWidth <= 0 || atlasHeight <= 0)
            return 0;

        Float3[] verts = mesh.VerticesForEngine;
        Float3[]? normals = mesh.NormalsForEngine;
        Float2[]? uvs = mesh.HasUV2 ? mesh.UV2ForEngine : (mesh.HasUV ? mesh.UVForEngine : null);
        uint[] indices = mesh.IndicesForEngine;
        if (uvs == null || indices == null || indices.Length < 3)
            return 0;

        // Cofactor matrix of upper 3x3 for accurate normal transform under non-uniform scale.
        Float3 c0 = new(localToWorld.c0.X, localToWorld.c0.Y, localToWorld.c0.Z);
        Float3 c1 = new(localToWorld.c1.X, localToWorld.c1.Y, localToWorld.c1.Z);
        Float3 c2 = new(localToWorld.c2.X, localToWorld.c2.Y, localToWorld.c2.Z);
        Float3 nCol0 = Float3.Cross(c1, c2);
        Float3 nCol1 = Float3.Cross(c2, c0);
        Float3 nCol2 = Float3.Cross(c0, c1);
        float det = Float3.Dot(c0, nCol0);
        if (MathF.Abs(det) < 1e-12f)
        {
            nCol0 = c0;
            nCol1 = c1;
            nCol2 = c2;
        }
        else if (det < 0f)
        {
            nCol0 = -nCol0;
            nCol1 = -nCol1;
            nCol2 = -nCol2;
        }

        int covered = 0;
        int triCount = indices.Length / 3;
        for (int t = 0; t < triCount; t++)
        {
            uint i0 = indices[t * 3];
            uint i1 = indices[t * 3 + 1];
            uint i2 = indices[t * 3 + 2];
            if (i0 >= (uint)verts.Length || i1 >= (uint)verts.Length || i2 >= (uint)verts.Length)
                continue;

            Float2 uv0 = new((uvs[i0].X * uvScale.X + uvOffset.X) * atlasWidth, (uvs[i0].Y * uvScale.Y + uvOffset.Y) * atlasHeight);
            Float2 uv1 = new((uvs[i1].X * uvScale.X + uvOffset.X) * atlasWidth, (uvs[i1].Y * uvScale.Y + uvOffset.Y) * atlasHeight);
            Float2 uv2 = new((uvs[i2].X * uvScale.X + uvOffset.X) * atlasWidth, (uvs[i2].Y * uvScale.Y + uvOffset.Y) * atlasHeight);

            float area = (uv1.X - uv0.X) * (uv2.Y - uv0.Y) - (uv2.X - uv0.X) * (uv1.Y - uv0.Y);
            if (MathF.Abs(area) < 1e-6f)
                continue;

            Float3 p0 = TransformPoint(localToWorld, verts[i0]);
            Float3 p1 = TransformPoint(localToWorld, verts[i1]);
            Float3 p2 = TransformPoint(localToWorld, verts[i2]);

            Float3 geoN = Float3.NormalizeSafe(Float3.Cross(p1 - p0, p2 - p0), Float3.UnitY);
            Float3 n0 = normals != null && i0 < (uint)normals.Length ? TransformNormal(nCol0, nCol1, nCol2, normals[i0], geoN) : geoN;
            Float3 n1 = normals != null && i1 < (uint)normals.Length ? TransformNormal(nCol0, nCol1, nCol2, normals[i1], geoN) : geoN;
            Float3 n2 = normals != null && i2 < (uint)normals.Length ? TransformNormal(nCol0, nCol1, nCol2, normals[i2], geoN) : geoN;

            int minX = Math.Clamp((int)MathF.Floor(MathF.Min(uv0.X, MathF.Min(uv1.X, uv2.X))) - 1, 0, atlasWidth - 1);
            int maxX = Math.Clamp((int)MathF.Ceiling(MathF.Max(uv0.X, MathF.Max(uv1.X, uv2.X))) + 1, 0, atlasWidth - 1);
            int minY = Math.Clamp((int)MathF.Floor(MathF.Min(uv0.Y, MathF.Min(uv1.Y, uv2.Y))) - 1, 0, atlasHeight - 1);
            int maxY = Math.Clamp((int)MathF.Ceiling(MathF.Max(uv0.Y, MathF.Max(uv1.Y, uv2.Y))) + 1, 0, atlasHeight - 1);

            float invArea = 1f / area;
            for (int y = minY; y <= maxY; y++)
            {
                float py = y + 0.5f;
                int row = y * atlasWidth;
                for (int x = minX; x <= maxX; x++)
                {
                    float px = x + 0.5f;
                    float w0 = ((uv1.X - px) * (uv2.Y - py) - (uv2.X - px) * (uv1.Y - py)) * invArea;
                    float w1 = ((uv2.X - px) * (uv0.Y - py) - (uv0.X - px) * (uv2.Y - py)) * invArea;
                    float w2 = 1f - w0 - w1;

                    int idx = row + x;
                    bool exactInside = w0 >= -1e-4f && w1 >= -1e-4f && w2 >= -1e-4f;
                    if (!exactInside)
                    {
                        // Conservative border fill (only if texel not yet strictly covered) so chart boundaries never leak black.
                        if (coverageMask[idx] >= 2)
                            continue;
                        if (w0 < -0.5f || w1 < -0.5f || w2 < -0.5f)
                            continue;
                        // Clamp onto triangle boundary.
                        w0 = Math.Max(0f, w0);
                        w1 = Math.Max(0f, w1);
                        w2 = Math.Max(0f, w2);
                        float s = w0 + w1 + w2;
                        if (s <= 1e-6f) continue;
                        w0 /= s; w1 /= s; w2 /= s;
                    }

                    Float3 wp = p0 * w0 + p1 * w1 + p2 * w2;
                    Float3 wn = Float3.NormalizeSafe(n0 * w0 + n1 * w1 + n2 * w2, geoN);
                    if (coverageMask[idx] == 0)
                        covered++;
                    coverageMask[idx] = exactInside ? (byte)2 : (byte)1;
                    targetTexels[idx] = new GpuBakeTexel
                    {
                        PosValid = new Float4(wp.X, wp.Y, wp.Z, 1f),
                        Normal = new Float4(wn.X, wn.Y, wn.Z, 0f),
                    };
                }
            }
        }

        // Normalize coverage mask values to 0/1 to match Photonic's LightmapTarget.Coverage contract.
        for (int i = 0; i < coverageMask.Length; i++)
            if (coverageMask[i] > 1) coverageMask[i] = 1;

        return covered;
    }

    /// <summary>
    /// Dilates covered atlas texels into adjacent uncovered gutter texels so bilinear filtering
    /// and mipmaps never bleed dark seams across UV chart boundaries.
    /// </summary>
    public static void DilateIrradianceGrid(Float4[] irradiance, byte[] coverage, int width, int height, int iterations)
    {
        if (iterations <= 0 || width <= 0 || height <= 0)
            return;

        int n = width * height;
        var filled = new byte[n];
        Array.Copy(coverage, filled, n);
        var nextFilled = new byte[n];
        var nextIrr = new Float4[n];

        for (int it = 0; it < iterations; it++)
        {
            Array.Copy(filled, nextFilled, n);
            Array.Copy(irradiance, nextIrr, n);
            bool anyFilled = false;

            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int idx = y * width + x;
                    if (filled[idx] != 0)
                        continue;

                    Float3 sum = Float3.Zero;
                    int count = 0;
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        int ny = y + dy;
                        if ((uint)ny >= (uint)height) continue;
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            if (dx == 0 && dy == 0) continue;
                            int nx = x + dx;
                            if ((uint)nx >= (uint)width) continue;
                            int nIdx = ny * width + nx;
                            if (filled[nIdx] != 0)
                            {
                                Float4 v = irradiance[nIdx];
                                sum += new Float3(v.X, v.Y, v.Z);
                                count++;
                            }
                        }
                    }

                    if (count > 0)
                    {
                        Float3 avg = sum / count;
                        nextIrr[idx] = new Float4(avg.X, avg.Y, avg.Z, 1f);
                        nextFilled[idx] = 1;
                        anyFilled = true;
                    }
                }
            }

            Array.Copy(nextIrr, irradiance, n);
            Array.Copy(nextFilled, filled, n);
            if (!anyFilled)
                break;
        }
    }

    /// <summary>
    /// Encodes linear HDR irradiance into 8-bit RGBM (RGBA8), matching <c>LightmapTarget.ReadRGBM(maxRange)</c>
    /// so GPU-baked lightmaps decode identically in runtime shaders.
    /// </summary>
    public static byte[] EncodeRGBM(ReadOnlySpan<Float4> irradiance, int width, int height, float maxRange = 8f)
    {
        if (maxRange <= 0f) maxRange = 8f;
        int n = Math.Min(width * height, irradiance.Length);
        var bytes = new byte[width * height * 4];
        float invMax = 1f / maxRange;

        for (int i = 0; i < n; i++)
        {
            float r = Math.Max(0f, irradiance[i].X);
            float g = Math.Max(0f, irradiance[i].Y);
            float b = Math.Max(0f, irradiance[i].Z);

            float m = Math.Max(r, Math.Max(g, b)) * invMax;
            m = Math.Clamp(m, 1f / 255f, 1f);
            float a = MathF.Ceiling(m * 255f) / 255f;

            float inv = 1f / (maxRange * a);
            bytes[i * 4] = (byte)Math.Clamp((int)(r * inv * 255f + 0.5f), 0, 255);
            bytes[i * 4 + 1] = (byte)Math.Clamp((int)(g * inv * 255f + 0.5f), 0, 255);
            bytes[i * 4 + 2] = (byte)Math.Clamp((int)(b * inv * 255f + 0.5f), 0, 255);
            bytes[i * 4 + 3] = (byte)Math.Clamp((int)(a * 255f + 0.5f), 0, 255);
        }
        return bytes;
    }

    /// <summary>Unpacks 9 <see cref="Float4"/> values per probe from GPU readback into <see cref="SphericalHarmonicsL2"/>.</summary>
    public static SphericalHarmonicsL2[] UnpackProbeSH(ReadOnlySpan<Float4> rawSh, int probeCount)
    {
        var result = new SphericalHarmonicsL2[probeCount];
        for (int i = 0; i < probeCount; i++)
        {
            int b = i * 9;
            if (b + 8 >= rawSh.Length) break;
            result[i] = new SphericalHarmonicsL2
            {
                C0 = new Float3(rawSh[b + 0].X, rawSh[b + 0].Y, rawSh[b + 0].Z),
                C1 = new Float3(rawSh[b + 1].X, rawSh[b + 1].Y, rawSh[b + 1].Z),
                C2 = new Float3(rawSh[b + 2].X, rawSh[b + 2].Y, rawSh[b + 2].Z),
                C3 = new Float3(rawSh[b + 3].X, rawSh[b + 3].Y, rawSh[b + 3].Z),
                C4 = new Float3(rawSh[b + 4].X, rawSh[b + 4].Y, rawSh[b + 4].Z),
                C5 = new Float3(rawSh[b + 5].X, rawSh[b + 5].Y, rawSh[b + 5].Z),
                C6 = new Float3(rawSh[b + 6].X, rawSh[b + 6].Y, rawSh[b + 6].Z),
                C7 = new Float3(rawSh[b + 7].X, rawSh[b + 7].Y, rawSh[b + 7].Z),
                C8 = new Float3(rawSh[b + 8].X, rawSh[b + 8].Y, rawSh[b + 8].Z),
            };
        }
        return result;
    }

    private static Float3 TransformPoint(in Float4x4 m, Float3 p) => new(
        m.c0.X * p.X + m.c1.X * p.Y + m.c2.X * p.Z + m.c3.X,
        m.c0.Y * p.X + m.c1.Y * p.Y + m.c2.Y * p.Z + m.c3.Y,
        m.c0.Z * p.X + m.c1.Z * p.Y + m.c2.Z * p.Z + m.c3.Z);

    private static Float3 TransformNormal(Float3 nc0, Float3 nc1, Float3 nc2, Float3 n, Float3 fallback)
    {
        Float3 r = new(
            nc0.X * n.X + nc1.X * n.Y + nc2.X * n.Z,
            nc0.Y * n.X + nc1.Y * n.Y + nc2.Y * n.Z,
            nc0.Z * n.X + nc1.Z * n.Y + nc2.Z * n.Z);
        return Float3.NormalizeSafe(r, fallback);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _texelShader?.Dispose();
        _texelShader = null;
        _probeShader?.Dispose();
        _probeShader = null;

        if (_paramsBuffer != null && !_paramsBuffer.IsDisposed && _paramsBuffer.Handle != 0)
        {
            using var cmd = Graphics.GetCommandBuffer();
            cmd.EncodeDisposeBuffer(_paramsBuffer);
            _paramsBuffer.Handle = 0;
            _context.Device.Execute(cmd, wait: false);
        }
        _paramsBuffer = null;
    }
}
