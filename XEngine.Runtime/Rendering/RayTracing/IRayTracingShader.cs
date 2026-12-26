// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Vector;

namespace XEngine.Runtime.Rendering.RayTracing;

/// <summary>
/// Backend-neutral Unified Ray Tracing shader compiled from a single HLSL / <c>.urtshader</c> source
/// against either hardware inline RayQuery (<c>XENGINE_RT_HARDWARE</c>) or GPU compute SAH BVH
/// (<c>XENGINE_RT_COMPUTE</c>).
/// </summary>
public interface IRayTracingShader : IDisposable
{
    /// <summary>Active backend compiled for this shader.</summary>
    RayTracingBackend Backend { get; }

    /// <summary>Diagnostic shader name.</summary>
    string ShaderName { get; }

    /// <summary>Compute threadgroup dimensions parsed from <c>[numthreads(x, y, z)]</c>.</summary>
    (uint X, uint Y, uint Z) ThreadGroupSize { get; }

    /// <summary>Binds a structured or constant buffer resource by shader variable name.</summary>
    void SetBuffer(CommandBuffer cmd, string name, GraphicsBuffer buffer);

    /// <summary>Binds a read-only sampled texture by shader variable name.</summary>
    void SetTexture(CommandBuffer cmd, string name, GraphicsTexture texture);

    /// <summary>Binds a random-write storage texture (<c>RWTexture2D</c>) by shader variable name.</summary>
    void SetStorageTexture(CommandBuffer cmd, string name, GraphicsTexture texture);

    /// <summary>Sets a scalar integer uniform.</summary>
    void SetInt(CommandBuffer cmd, string name, int value);

    /// <summary>Sets a scalar float uniform.</summary>
    void SetFloat(CommandBuffer cmd, string name, float value);

    /// <summary>Sets a 4-component float vector uniform.</summary>
    void SetVector(CommandBuffer cmd, string name, Float4 value);

    /// <summary>Sets a 4x4 matrix uniform.</summary>
    void SetMatrix(CommandBuffer cmd, string name, Float4x4 value);

    /// <summary>
    /// Binds <paramref name="accelStruct"/> and dispatches enough threadgroups to cover
    /// <paramref name="width"/> × <paramref name="height"/> × <paramref name="depth"/> rays.
    /// </summary>
    void Dispatch(CommandBuffer cmd, IRayTracingAccelStruct accelStruct, uint width, uint height, uint depth = 1);
}
