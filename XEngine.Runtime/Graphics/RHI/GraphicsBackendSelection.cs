// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

namespace XEngine.Runtime.RHI;

/// <summary>
/// Resolves the preferred <see cref="GraphicsBackend"/> from CLI args, environment,
/// and platform defaults. Used by hosts before window/device creation.
/// </summary>
public static class GraphicsBackendSelection
{
    /// <summary>Override set by hosts (CLI / preferences). Null means unresolved.</summary>
    public static GraphicsBackend? Preferred { get; set; }

    /// <summary>
    /// Optional ordered candidate list probed when <see cref="GraphicsBackend.Auto"/> is active
    /// (for example multi-backend desktop Players built with Vulkan + Direct3D 11 fallback).
    /// </summary>
    public static GraphicsBackend[]? AutoCandidatesOverride { get; set; }

    /// <summary>Resolve Auto consistently before creating a window and its graphics device.</summary>
    public static GraphicsBackend ResolveWindowedAuto(GraphicsBackend backend)
    {
        if (backend != GraphicsBackend.Auto)
            return backend;
#if XENGINE_IOS
        return GraphicsBackend.Metal;
#elif XENGINE_WEB
        return GraphicsBackend.Auto; // Factory probes WebGPU, then WebGL2.
#else
        if (AutoCandidatesOverride is { Length: > 0 } custom)
            return custom[0];
        return OperatingSystem.IsMacOS() ? GraphicsBackend.Metal : GraphicsBackend.Vulkan;
#endif
    }

    /// <summary>
    /// Ordered candidate list probed at windowed startup when <see cref="GraphicsBackend.Auto"/>
    /// is active. Windows tries Vulkan first and falls back to Direct3D 12, Direct3D 11, then
    /// OpenGL so machines without Vulkan or FL12 drivers still launch cleanly.
    /// </summary>
    internal static GraphicsBackend[] ResolveWindowedAutoCandidates()
    {
        if (AutoCandidatesOverride is { Length: > 0 } custom)
            return custom;
#if XENGINE_IOS
        return [GraphicsBackend.Metal];
#elif XENGINE_WEB
        return [GraphicsBackend.WebGPU, GraphicsBackend.WebGL2];
#else
        if (OperatingSystem.IsMacOS())
            return [GraphicsBackend.Metal, GraphicsBackend.Vulkan, GraphicsBackend.OpenGL];
        if (OperatingSystem.IsWindows())
            return [GraphicsBackend.Vulkan, GraphicsBackend.Direct3D12, GraphicsBackend.Direct3D11, GraphicsBackend.OpenGL];
        return [GraphicsBackend.Vulkan, GraphicsBackend.OpenGL];
#endif
    }

    /// <summary>
    /// Parse common CLI forms:
    /// <c>--graphics=vulkan|d3d12|d3d11|opengl|webgpu|webgl2|metal|null|auto</c>,
    /// <c>--graphics vulkan</c>, <c>-g vulkan</c>.
    /// Also honors <c>XENGINE_GRAPHICS_BACKEND</c>.
    /// </summary>
    public static GraphicsBackend Parse(string[]? args)
    {
        if (Preferred.HasValue)
            return Preferred.Value;

        string? fromEnv = Environment.GetEnvironmentVariable("XENGINE_GRAPHICS_BACKEND");
        if (TryParseName(fromEnv, out GraphicsBackend envBackend))
            return envBackend;

        if (args != null)
        {
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a.StartsWith("--graphics=", StringComparison.OrdinalIgnoreCase))
                {
                    if (TryParseName(a.AsSpan("--graphics=".Length).ToString(), out GraphicsBackend b))
                        return b;
                }
                else if (string.Equals(a, "--graphics", StringComparison.OrdinalIgnoreCase)
                         || string.Equals(a, "-g", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 < args.Length && TryParseName(args[i + 1], out GraphicsBackend b))
                        return b;
                }
            }
        }

        return GraphicsBackend.Auto;
    }

    public static bool TryParseName(string? name, out GraphicsBackend backend)
    {
        backend = GraphicsBackend.Auto;
        if (string.IsNullOrWhiteSpace(name))
            return false;

        switch (name.Trim().ToLowerInvariant())
        {
            case "auto":
                backend = GraphicsBackend.Auto;
                return true;
            case "null":
            case "headless":
            case "none":
                backend = GraphicsBackend.Null;
                return true;
            case "opengl":
            case "gl":
            case "ogl":
                backend = GraphicsBackend.OpenGL;
                return true;
            case "vulkan":
            case "vk":
                backend = GraphicsBackend.Vulkan;
                return true;
            case "d3d12":
            case "dx12":
            case "direct3d12":
            case "directx12":
                backend = GraphicsBackend.Direct3D12;
                return true;
            case "d3d11":
            case "dx11":
            case "direct3d11":
            case "directx11":
                backend = GraphicsBackend.Direct3D11;
                return true;
            case "webgpu":
            case "wgpu":
                backend = GraphicsBackend.WebGPU;
                return true;
            case "metal":
            case "mtl":
                backend = GraphicsBackend.Metal;
                return true;
            case "webgl2":
            case "webgl":
            case "gles3":
            case "gles":
                backend = GraphicsBackend.WebGL2;
                return true;
            default:
                return false;
        }
    }

    /// <summary>Human-readable name for diagnostics / editor footer.</summary>
    public static string GetDisplayName(IGraphicsDevice? device)
    {
        if (device == null)
            return "None (headless)";
        return string.IsNullOrEmpty(device.Capabilities.BackendName)
            ? device.Backend.ToString()
            : device.Capabilities.BackendName;
    }
}
