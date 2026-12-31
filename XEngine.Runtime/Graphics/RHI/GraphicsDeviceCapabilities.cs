// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

namespace XEngine.Runtime.RHI;

/// <summary>Hardware and compute ray-tracing capability tier reported by an <see cref="IGraphicsDevice"/>.</summary>
public enum RayTracingHardwareTier : byte
{
    /// <summary>No ray tracing support (neither hardware RT nor compute shaders).</summary>
    None = 0,
    /// <summary>Software BVH ray tracing via GPU compute shaders (any compute-capable GPU).</summary>
    ComputeFallback = 1,
    /// <summary>Hardware inline ray tracing (DXR 1.1 / VK_KHR_ray_query / Metal intersector).</summary>
    InlineRayQuery = 2,
    /// <summary>Full hardware RT pipeline (SBT / DispatchRays) plus inline ray tracing.</summary>
    FullPipeline = 3,
}

/// <summary>Device ray-tracing capability snapshot captured during graphics backend initialization.</summary>
public sealed class RayTracingCapabilities
{
    public static readonly RayTracingCapabilities Unsupported = new();

    public RayTracingHardwareTier Tier { get; init; } = RayTracingHardwareTier.None;
    public bool SupportsComputeRayTracing { get; init; }
    public bool SupportsInlineRayTracing => Tier >= RayTracingHardwareTier.InlineRayQuery;
    public bool SupportsRayTracingPipeline => Tier >= RayTracingHardwareTier.FullPipeline;
    public bool SupportsAccelerationStructureBuild => Tier >= RayTracingHardwareTier.InlineRayQuery;
    public uint ShaderGroupHandleSize { get; init; }
    public uint ShaderGroupHandleAlignment { get; init; }
    public uint ShaderGroupBaseAlignment { get; init; }
    public uint MaxRayRecursionDepth { get; init; }
    public ulong MinAccelerationStructureScratchOffsetAlignment { get; init; } = 256;
}

/// <summary>Device limits and feature flags queried after <see cref="IGraphicsDevice.Initialize"/>.</summary>
public sealed class GraphicsDeviceCapabilities
{
    /// <summary>Capacity of the dedicated or largest device-local heap as reported by the driver.
    /// Zero means unavailable. On unified-memory devices this can overlap system memory.
    /// This is not a measurement of free video memory.</summary>
    public long LocalMemoryBytes { get; init; }

    public int MaxTextureSize { get; init; } = 16384;
    public int MaxCubeMapTextureSize { get; init; } = 16384;
    public int MaxArrayTextureLayers { get; init; } = 2048;
    public int MaxFramebufferColorAttachments { get; init; } = 8;

    /// <summary>
    /// Effective vertex uniform vector limit after applying platform driver clamps
    /// (e.g. iOS WeChat WebGL2 via Metal &lt;= 256, iOS Safari &lt;= 512).
    /// </summary>
    public int MaxVertexUniformVectors { get; init; } = 1024;

    /// <summary>Maximum frames the backend may keep in flight before retiring GPU work.</summary>
    public int MaxFramesInFlight { get; init; } = 2;

    public bool SupportsCompute { get; init; }
    public bool SupportsGeometryShader { get; init; }

    /// <summary>True when compute/ray-tracing shaders can write to <c>RWTexture2D</c> storage textures.</summary>
    public bool SupportsStorageTextures { get; init; }

    /// <summary>Use the full GPU-expanded indices when same-frame compaction
    /// is known to lose color draws on this adapter. Independent of compute
    /// support and of ordinary indirect draws.</summary>
    public bool DisableVirtualGeometryCompaction { get; init; }

    /// <summary>Ray-tracing hardware and compute capability snapshot for this device.</summary>
    public RayTracingCapabilities RayTracing { get; init; } = RayTracingCapabilities.Unsupported;

    /// <summary>True when hardware inline ray tracing (<c>RayQuery</c> / Metal <c>intersector</c>) is available.</summary>
    public bool SupportsInlineRayTracing => RayTracing.SupportsInlineRayTracing;

    /// <summary>True when full hardware ray-tracing pipelines (<c>DispatchRays</c> / SBT) are available.</summary>
    public bool SupportsRayTracingPipeline => RayTracing.SupportsRayTracingPipeline;

    /// <summary>True when GPU compute BVH ray tracing is available (all compute-capable backends).</summary>
    public bool SupportsComputeRayTracing => RayTracing.SupportsComputeRayTracing || SupportsCompute;

    /// <summary>True when the backend can rasterize triangle fill as wireframe. Required by the
    /// Scene view's Wireframe and Shaded Wireframe modes; unsupported backends must not silently
    /// turn those modes into solid rendering.</summary>
    public bool SupportsWireframeRasterization { get; init; }

    /// <summary>
    /// Multisample counts usable for color render targets, as a bitmask in which the bit whose
    /// value equals the sample count is set: 1 = 1×, 2 = 2×, 4 = 4×, 8 = 8×, 16 = 16×. This is the
    /// same encoding as Vulkan's <c>VkSampleCountFlags</c>, so a backend can forward the driver
    /// limit unchanged. Defaults to 1 (single-sample only) for backends without MSAA support.
    /// </summary>
    public int SupportedColorSampleCounts { get; init; } = 1;

    /// <summary>Depth/stencil counterpart of <see cref="SupportedColorSampleCounts"/>, same encoding.</summary>
    public int SupportedDepthSampleCounts { get; init; } = 1;

    /// <summary>True when the device can render to multisample color <em>and</em> depth targets.</summary>
    public bool SupportsMultisampleTargets => MaxSampleCount > 1;

    /// <summary>
    /// Highest sample count valid for a combined color+depth MSAA target. A render pass requires
    /// every attachment to share one sample count, so this is the intersection of the color and
    /// depth masks.
    /// </summary>
    public int MaxSampleCount
    {
        get
        {
            int mask = SupportedColorSampleCounts & SupportedDepthSampleCounts;
            for (int samples = MaxSupportedSampleCount; samples > 1; samples >>= 1)
            {
                if ((mask & samples) != 0)
                    return samples;
            }
            return 1;
        }
    }

    /// <summary>Largest sample count the engine will ever request (matches the MSAA 8× quality tier).</summary>
    internal const int MaxSupportedSampleCount = 8;

    /// <summary>True when <paramref name="samples"/> can back a color+depth MSAA target.</summary>
    public bool SupportsSampleCount(int samples)
    {
        if (samples <= 1)
            return true;
        if (samples > MaxSupportedSampleCount || (samples & (samples - 1)) != 0)
            return false;
        return ((SupportedColorSampleCounts & SupportedDepthSampleCounts) & samples) != 0;
    }

    /// <summary>
    /// Round <paramref name="samples"/> down to the nearest supported power-of-two sample count,
    /// returning 1 when the device has no MSAA support. Callers use this so an unsupported quality
    /// setting silently degrades to single-sample instead of failing target creation.
    /// </summary>
    public int ClampSampleCount(int samples)
    {
        if (samples <= 1)
            return 1;
        if (samples > MaxSupportedSampleCount)
            samples = MaxSupportedSampleCount;
        // Snap a non-power-of-two request down to the next power of two before probing the mask.
        while (samples > 1 && (samples & (samples - 1)) != 0)
            samples--;
        int mask = SupportedColorSampleCounts & SupportedDepthSampleCounts;
        for (; samples > 1; samples >>= 1)
        {
            if ((mask & samples) != 0)
                return samples;
        }
        return 1;
    }

    /// <summary>True when the device can sample ETC2 compressed textures natively.</summary>
    public bool SupportsEtc2 { get; init; }

    /// <summary>True when the device can sample ASTC 4x4 compressed textures natively.</summary>
    public bool SupportsAstc { get; init; }

    /// <summary>True when the device supports rendering into floating-point color attachments.</summary>
    public bool SupportsFloatColorTargets { get; init; } = true;

    /// <summary>True when XEngine has wired asynchronous timestamp collection for this backend.</summary>
    public bool SupportsTimestampQueries { get; init; }

    /// <summary>Hardware queue capability discovered during device initialization.</summary>
    public bool HardwareSupportsTimestampQueries { get; init; }

    /// <summary>Stable device facts captured during backend initialization, when available.</summary>
    public GraphicsCapabilityBaseline? Baseline { get; init; }

    /// <summary>Human-readable backend name (e.g. "Null", "OpenGL 4.1", "Vulkan").</summary>
    public string BackendName { get; init; } = "Unknown";
}
