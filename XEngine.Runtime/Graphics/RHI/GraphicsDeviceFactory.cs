// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Runtime.CompilerServices;

#if XENGINE_BACKEND_METAL
using XEngine.Runtime.Backends.Metal;
#endif
#if XENGINE_BACKEND_D3D12
using XEngine.Runtime.Backends.D3D12;
#endif
#if XENGINE_BACKEND_D3D11
using XEngine.Runtime.Backends.D3D11;
#endif
#if XENGINE_BACKEND_OPENGL
using XEngine.Runtime.Backends.OpenGL;
#endif
#if XENGINE_BACKEND_WEBGPU
using XEngine.Runtime.Backends.WebGPU;
#endif
#if XENGINE_BACKEND_WEBGL2
using XEngine.Runtime.Backends.WebGL2;
#endif
#if XENGINE_BACKEND_VULKAN
using XEngine.Runtime.Backends.Vulkan;
#endif

namespace XEngine.Runtime.RHI;

/// <summary>Creates an <see cref="IGraphicsDevice"/> for the requested backend.</summary>
public static class GraphicsDeviceFactory
{
    /// <summary>
    /// Create a device for <paramref name="options"/>.
    /// <see cref="GraphicsBackend.Auto"/> prefers the host's native backend.
    /// On iOS, Auto is Metal. On web, Auto is WebGPU then WebGL2.
    /// </summary>
    public static IGraphicsDevice Create(GraphicsDeviceOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (options.Backend == GraphicsBackend.Auto)
        {
            foreach (GraphicsBackend candidate in AutoCandidates())
            {
                try
                {
                    return CreateExplicit(candidate, WithBackend(options, candidate));
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"Backend {candidate} unavailable: {ex.Message}");
                }
            }

#if XENGINE_IOS
            throw new PlatformNotSupportedException("No Metal graphics device is available on this iOS target.");
#elif XENGINE_WEB
            throw new PlatformNotSupportedException("No WebGPU or WebGL2 graphics device is available on this web target.");
#elif XENGINE_MOBILE
            throw new PlatformNotSupportedException("No Vulkan graphics device is available on this mobile target.");
#elif XENGINE_BACKEND_OPENGL
            return new OpenGLGraphicsDevice(WithBackend(options, GraphicsBackend.OpenGL));
#else
            throw new PlatformNotSupportedException("No configured graphics backend is available on this target.");
#endif
        }

        return CreateExplicit(options.Backend, options);
    }

    internal static GraphicsBackend[] GetAutoCandidatesForTests() => AutoCandidates();

    /// <summary>
    /// Web Auto prefers WebGPU (emdawnwebgpu) and falls back to WebGL2. Desktop Auto never
    /// includes either. Douyin publishes force WebGL2 and do not link emdawnwebgpu.
    /// </summary>
    internal static GraphicsBackend[] GetWebAutoCandidates() => [GraphicsBackend.WebGPU, GraphicsBackend.WebGL2];

    private static IGraphicsDevice CreateExplicit(GraphicsBackend backend, GraphicsDeviceOptions options) =>
        backend switch
        {
            GraphicsBackend.Null => new NullGraphicsDevice(),
#if XENGINE_BACKEND_VULKAN
            GraphicsBackend.Vulkan => CreateVulkan(options),
#else
            GraphicsBackend.Vulkan => throw new PlatformNotSupportedException("Graphics backend Vulkan is not included in this player build."),
#endif
#if XENGINE_BACKEND_METAL
            GraphicsBackend.Metal => CreateMetal(options),
#else
            GraphicsBackend.Metal => throw new PlatformNotSupportedException("Graphics backend Metal is not included in this player build."),
#endif
#if XENGINE_BACKEND_WEBGPU
            GraphicsBackend.WebGPU => CreateWebGpu(options),
#else
            GraphicsBackend.WebGPU => throw new PlatformNotSupportedException("Graphics backend WebGPU is not included in this player build."),
#endif
#if XENGINE_BACKEND_WEBGL2
            GraphicsBackend.WebGL2 => CreateWebGl2(options),
#else
            GraphicsBackend.WebGL2 => throw new PlatformNotSupportedException("Graphics backend WebGL2 is not included in this player build."),
#endif
#if XENGINE_BACKEND_OPENGL
            GraphicsBackend.OpenGL => CreateOpenGl(options),
#else
            GraphicsBackend.OpenGL => throw new PlatformNotSupportedException("Graphics backend OpenGL is not included in this player build."),
#endif
#if XENGINE_BACKEND_D3D12
            GraphicsBackend.Direct3D12 => CreateD3D12(options),
#else
            GraphicsBackend.Direct3D12 => throw new PlatformNotSupportedException("Graphics backend Direct3D12 is not included in this player build."),
#endif
#if XENGINE_BACKEND_D3D11
            GraphicsBackend.Direct3D11 => CreateD3D11(options),
#else
            GraphicsBackend.Direct3D11 => throw new PlatformNotSupportedException("Graphics backend Direct3D11 is not included in this player build."),
#endif
            _ => throw new ArgumentOutOfRangeException(nameof(backend), backend, "Unknown graphics backend."),
        };

#if XENGINE_BACKEND_VULKAN
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static IGraphicsDevice CreateVulkan(GraphicsDeviceOptions options) => new VulkanGraphicsDevice(options);
#endif
#if XENGINE_BACKEND_METAL
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static IGraphicsDevice CreateMetal(GraphicsDeviceOptions options) => new MetalGraphicsDevice(options);
#endif
#if XENGINE_BACKEND_WEBGPU
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static IGraphicsDevice CreateWebGpu(GraphicsDeviceOptions options) => new WebGPUGraphicsDevice(options);
#endif
#if XENGINE_BACKEND_WEBGL2
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static IGraphicsDevice CreateWebGl2(GraphicsDeviceOptions options) => new WebGL2GraphicsDevice(options);
#endif
#if XENGINE_BACKEND_OPENGL
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static IGraphicsDevice CreateOpenGl(GraphicsDeviceOptions options) => new OpenGLGraphicsDevice(options);
#endif
#if XENGINE_BACKEND_D3D12
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static IGraphicsDevice CreateD3D12(GraphicsDeviceOptions options) => new D3D12GraphicsDevice(options);
#endif
#if XENGINE_BACKEND_D3D11
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static IGraphicsDevice CreateD3D11(GraphicsDeviceOptions options) => new D3D11GraphicsDevice(options);
#endif

    private static GraphicsBackend[] AutoCandidates()
    {
#if XENGINE_IOS
        return [GraphicsBackend.Metal];
#elif XENGINE_WEB
        return GetWebAutoCandidates();
#elif XENGINE_MOBILE
        return [GraphicsBackend.Vulkan];
#else
        if (OperatingSystem.IsWindows())
        {
            return [
#if XENGINE_BACKEND_D3D12
                GraphicsBackend.Direct3D12,
#endif
#if XENGINE_BACKEND_VULKAN
                GraphicsBackend.Vulkan,
#endif
#if XENGINE_BACKEND_D3D11
                GraphicsBackend.Direct3D11,
#endif
#if XENGINE_BACKEND_OPENGL
                GraphicsBackend.OpenGL,
#endif
            ];
        }
        if (OperatingSystem.IsMacOS())
        {
            return [
#if XENGINE_BACKEND_METAL
                GraphicsBackend.Metal,
#endif
#if XENGINE_BACKEND_VULKAN
                GraphicsBackend.Vulkan,
#endif
#if XENGINE_BACKEND_OPENGL
                GraphicsBackend.OpenGL,
#endif
            ];
        }
        return [
#if XENGINE_BACKEND_VULKAN
            GraphicsBackend.Vulkan,
#endif
#if XENGINE_BACKEND_OPENGL
            GraphicsBackend.OpenGL,
#endif
        ];
#endif
    }

    private static GraphicsDeviceOptions WithBackend(GraphicsDeviceOptions options, GraphicsBackend backend) =>
        new()
        {
            Backend = backend,
            Debug = options.Debug,
            PreferredAdapterIndex = options.PreferredAdapterIndex,
            EnableValidation = options.EnableValidation,
            VSync = options.VSync,
        };
}
