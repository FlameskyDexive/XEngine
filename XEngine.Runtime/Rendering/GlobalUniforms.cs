// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Runtime.InteropServices;

using XEngine.Vector;

namespace XEngine.Runtime.Rendering;

/// <summary>
/// Structure matching the layout of global uniforms in ShaderVariables.glsl
/// Uses std140 layout for uniform buffer compatibility
/// Contains only per-frame data that is constant across all draw calls
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 16)]
public struct GlobalUniformsData
{
    public static int SizeInBytes => Marshal.SizeOf<GlobalUniformsData>();

    // Suppress IDE0130 warning about naming rule violation, as these are meant to match the naming of the Shader code
#pragma warning disable IDE1006 // Naming Styles

    // Camera matrices (each mat4 = 64 bytes)
    public Float4x4 xengine_MatV;               // 64 bytes
    public Float4x4 xengine_MatIV;              // 64 bytes
    public Float4x4 xengine_MatP;               // 64 bytes
    public Float4x4 xengine_MatVP;              // 64 bytes
    public Float4x4 xengine_PrevViewProj;       // 64 bytes
    public Float4x4 xengine_MatIP;              // 64 bytes (inverse projection)
    public Float4x4 xengine_MatIVP;             // 64 bytes (inverse view-projection)
    public Float4x4 xengine_MatVP_NonJittered;  // 64 bytes (current view-projection without TAA jitter)

    // Camera parameters
    public Float3 _WorldSpaceCameraPos;       // 12 bytes
    public float _padding0;                   // 4 bytes (padding)

    public Float4 _ProjectionParams;          // 16 bytes
    public Float4 _ScreenParams;              // 16 bytes
    public Float2 _CameraJitter;              // 8 bytes
    public Float2 _CameraPreviousJitter;      // 8 bytes

    // Time parameters
    public Float4 _Time;                      // 16 bytes
    public Float4 _SinTime;                   // 16 bytes
    public Float4 _CosTime;                   // 16 bytes
    public Float4 xengine_DeltaTime;          // 16 bytes

    // Color space parameters: x = 1 in Gamma color space (0 in Linear), y = 1 - x
    public Float4 _ColorSpaceParams;          // 16 bytes

    // Global distance fog parameters (mirrors _FogColor/_FogParams/_FogStates for lightweight Slang shaders)
    public Float4 _GlobalFogColor;            // 16 bytes
    public Float4 _GlobalFogParams;           // 16 bytes
    public Float4 _GlobalFogStates;           // 16 bytes

#pragma warning restore IDE1006 // Naming Styles
}

/// <summary>
/// Manages the global uniform buffer for efficient shader data upload
/// </summary>
public static class GlobalUniforms
{
    private static GraphicsBuffer? s_uniformBuffer;
    private static GlobalUniformsData s_data;
    private static bool s_isDirty = true;

    /// <summary>
    /// Initializes the global uniform buffer
    /// </summary>
    public static void Initialize()
    {
        if (s_uniformBuffer == null)
        {
            // Create a dynamic uniform buffer
            s_uniformBuffer = Graphics.CreateBuffer<GlobalUniformsData>(
                BufferType.UniformBuffer,
                [s_data],
                true
            );
            s_isDirty = true;
        }
    }

    /// <summary>
    /// Updates the GPU buffer if data has changed. Encodes through a CommandBuffer
    /// so any subsequent rendering CB sees the new uniforms (submit order is
    /// preserved by the executor).
    /// </summary>
    public static void Upload()
    {
        Initialize();

        if (s_isDirty && s_uniformBuffer != null)
        {
            using var cmd = Graphics.GetCommandBuffer("GlobalUniforms.Upload");
            ReadOnlySpan<GlobalUniformsData> data = MemoryMarshal.CreateReadOnlySpan(ref s_data, 1);
            cmd.UpdateBuffer(s_uniformBuffer, data);
            Graphics.Submit(cmd);
            s_isDirty = false;
        }
    }

    /// <summary>
    /// Gets the uniform buffer for binding to shaders. Does NOT lazily initialize:
    /// this is called by the executor on the render thread, and the non-atomic
    /// create-if-null in <see cref="Initialize"/> must only ever run on the main
    /// thread. <see cref="Upload"/> (called by the pipeline each frame before any
    /// draw) creates the buffer, so by submit order it is non-null here. Returns
    /// null only before the first Upload; PrepareDraw skips the bind in that case.
    /// </summary>
    public static GraphicsBuffer? GetBuffer() => s_uniformBuffer;

    /// <summary>
    /// Returns the current CPU-side values by copy. Explicit backends snapshot this at command-buffer
    /// submission so later camera updates cannot mutate uniforms already queued for GPU execution.
    /// </summary>
    internal static GlobalUniformsData GetDataSnapshot() => s_data;

    /// <summary>
    /// Cleans up the global uniform buffer resources
    /// </summary>
    public static void Dispose()
    {
        s_uniformBuffer?.Dispose();
        s_uniformBuffer = null;
    }

    // Camera matrix setters (per-frame data)
    public static void SetMatrixV(Float4x4 value)
    {
        s_data.xengine_MatV = (Float4x4)value;
        s_isDirty = true;
    }

    public static void SetMatrixIV(Float4x4 value)
    {
        s_data.xengine_MatIV = (Float4x4)value;
        s_isDirty = true;
    }

    public static void SetMatrixP(Float4x4 value)
    {
        s_data.xengine_MatP = (Float4x4)value;
        s_isDirty = true;
    }

    public static void SetMatrixVP(Float4x4 value)
    {
        s_data.xengine_MatVP = (Float4x4)value;
        s_isDirty = true;
    }

    public static void SetMatrixIP(Float4x4 value)
    {
        s_data.xengine_MatIP = (Float4x4)value;
        s_isDirty = true;
    }

    public static void SetMatrixIVP(Float4x4 value)
    {
        s_data.xengine_MatIVP = (Float4x4)value;
        s_isDirty = true;
    }

    public static void SetMatrixVPNonJittered(Float4x4 value)
    {
        s_data.xengine_MatVP_NonJittered = (Float4x4)value;
        s_isDirty = true;
    }

    public static void SetPrevViewProj(Float4x4 value)
    {
        s_data.xengine_PrevViewProj = (Float4x4)value;
        s_isDirty = true;
    }

    // Camera parameters
    public static void SetWorldSpaceCameraPos(Float3 value)
    {
        s_data._WorldSpaceCameraPos = (Float3)value;
        s_isDirty = true;
    }

    public static void SetProjectionParams(Float4 value)
    {
        s_data._ProjectionParams = (Float4)value;
        s_isDirty = true;
    }

    public static void SetScreenParams(Float4 value)
    {
        s_data._ScreenParams = (Float4)value;
        s_isDirty = true;
    }

    public static void SetCameraJitter(Float2 value)
    {
        s_data._CameraJitter = (Float2)value;
        s_isDirty = true;
    }

    public static void SetCameraPreviousJitter(Float2 value)
    {
        s_data._CameraPreviousJitter = (Float2)value;
        s_isDirty = true;
    }

    // Time parameters
    public static void SetTime(Float4 value)
    {
        s_data._Time = (Float4)value;
        s_isDirty = true;
    }

    public static void SetSinTime(Float4 value)
    {
        s_data._SinTime = (Float4)value;
        s_isDirty = true;
    }

    public static void SetCosTime(Float4 value)
    {
        s_data._CosTime = (Float4)value;
        s_isDirty = true;
    }

    public static void SetDeltaTime(Float4 value)
    {
        s_data.xengine_DeltaTime = (Float4)value;
        s_isDirty = true;
    }

    public static void SetColorSpace(ColorSpace colorSpace)
    {
        float gamma = colorSpace == ColorSpace.Gamma ? 1.0f : 0.0f;
        var next = new Float4(gamma, 1.0f - gamma, 0.0f, 0.0f);
        if (s_data._ColorSpaceParams == next)
            return;
        s_data._ColorSpaceParams = next;
        s_isDirty = true;
    }

    public static void SetFog(in Resources.Scene.FogParams fog)
    {
        Float4 fogColor = new Float4(fog.Color.R, fog.Color.G, fog.Color.B, fog.Color.A);
        Float4 fogParams = Float4.Zero;
        fogParams.X = fog.Density / 1.2011224f;
        fogParams.Y = fog.Density / 0.693147181f;
        float fogRange = fog.End - fog.Start;
        if (MathF.Abs(fogRange) < 0.0001f) fogRange = 0.0001f;
        fogParams.Z = -1.0f / fogRange;
        fogParams.W = fog.End / fogRange;
        Float4 fogStates = new Float4(
            fog.Mode == Resources.Scene.FogParams.FogMode.Linear ? 1f : 0f,
            fog.Mode == Resources.Scene.FogParams.FogMode.Exponential ? 1f : 0f,
            fog.Mode == Resources.Scene.FogParams.FogMode.ExponentialSquared ? 1f : 0f,
            0f);

        if (s_data._GlobalFogColor == fogColor && s_data._GlobalFogParams == fogParams && s_data._GlobalFogStates == fogStates)
            return;
        s_data._GlobalFogColor = fogColor;
        s_data._GlobalFogParams = fogParams;
        s_data._GlobalFogStates = fogStates;
        s_isDirty = true;
    }

    /// <summary>
    /// Resets all data to defaults
    /// </summary>
    public static void Clear()
    {
        s_data = new GlobalUniformsData();
        s_isDirty = true;
    }
}
