// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Runtime.InteropServices;

using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering.RayTracing;

/// <summary>Light descriptor for <see cref="RayTracedShadowsEffect"/>.</summary>
public struct RayTracedShadowLightDesc
{
    public LightType Type;
    public Float3 Position;
    /// <summary>For Directional: unit vector pointing TOWARD the light. For Spot: light forward direction.</summary>
    public Float3 Direction;
    /// <summary>Directional angular diameter in degrees (soft sun penumbra).</summary>
    public float AngularDiameterDegrees;
    /// <summary>Point/Spot emitter sphere radius in meters.</summary>
    public float ShapeRadius;
    public float MaxRange;
    public float NormalBias;
    public int SampleCount;
    public uint InstanceMask;

    public static RayTracedShadowLightDesc Directional(Float3 directionToLight, float angularDiameterDeg = 2.0f, int samples = 4) => new()
    {
        Type = LightType.Directional,
        Direction = Float3.NormalizeSafe(directionToLight, Float3.UnitY),
        AngularDiameterDegrees = angularDiameterDeg,
        MaxRange = 100f,
        NormalBias = 0.005f,
        SampleCount = Math.Clamp(samples, 1, 16),
        InstanceMask = 0xFFu,
    };

    public static RayTracedShadowLightDesc Point(Float3 position, float shapeRadius = 0.25f, float maxRange = 25f, int samples = 4) => new()
    {
        Type = LightType.Point,
        Position = position,
        ShapeRadius = shapeRadius,
        MaxRange = maxRange,
        NormalBias = 0.005f,
        SampleCount = Math.Clamp(samples, 1, 16),
        InstanceMask = 0xFFu,
    };
}

/// <summary>
/// Shared base for Unified Ray Tracing screen-space/world-space GPU effects (RT-5a..e).
/// Lazily compiles the corresponding <see cref="DefaultShader"/> for the active
/// <see cref="RayTracingContext"/> and reuses a persistent parameter buffer with zero per-frame allocations.
/// </summary>
public abstract class RayTracingEffectBase : IDisposable
{
    private readonly RayTracingContext _context;
    private readonly DefaultShader _defaultShader;
    private readonly string _passName;
    private IRayTracingShader? _shader;
    private GraphicsBuffer? _paramsBuffer;
    private bool _disposed;

    public RayTracingContext Context => _context;
    public RayTracingBackend ActiveBackend => _context.ActiveBackend;
    public bool IsCompiled => _shader != null;

    protected RayTracingEffectBase(RayTracingContext context, DefaultShader defaultShader, string passName = "RayTracing")
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _defaultShader = defaultShader;
        _passName = passName;
    }

    protected IRayTracingShader GetOrCreateShader()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_shader != null)
            return _shader;

        Shader asset = Shader.LoadDefault(_defaultShader);
        if (ReferenceEquals(_context.Device, Graphics.Device))
        {
            _shader = _context.CreateShader(asset, _passName);
        }
        else
        {
            string hlsl = asset.GetPass(_passName).HlslComputeSource;
            _shader = _context.CreateShaderFromSource($"{asset.Name}/{_passName}", hlsl);
        }
        return _shader;
    }

    protected GraphicsBuffer UploadParams<T>(CommandBuffer cmd, in T data) where T : unmanaged
    {
        uint size = (uint)Marshal.SizeOf<T>();
        T copy = data;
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

    public virtual void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _shader?.Dispose();
        _shader = null;
        _paramsBuffer?.Dispose();
        _paramsBuffer = null;
    }
}

/// <summary>RT-5a: Unified Ray-Traced Area Shadows GPU dispatcher.</summary>
public sealed class RayTracedShadowsEffect : RayTracingEffectBase
{
    [StructLayout(LayoutKind.Sequential)]
    private struct GpuParams
    {
        public Float4 TexSizeFrame;
        public Float4 LightTypePos;
        public Float4 LightDirRadius;
        public Float4 RangeBiasFlags;
    }

    public RayTracedShadowsEffect(RayTracingContext context)
        : base(context, DefaultShader.RayTracedShadows) { }

    public void Encode(
        CommandBuffer cmd,
        IRayTracingAccelStruct accelStruct,
        GraphicsTexture worldPosDepth,
        GraphicsTexture worldNormalRoughness,
        GraphicsTexture outShadowMask,
        uint width,
        uint height,
        uint frameIndex,
        in RayTracedShadowLightDesc light)
    {
        float radiusParam = light.Type == LightType.Directional
            ? MathF.Tan(Math.Clamp(light.AngularDiameterDegrees, 0f, 45f) * 0.5f * MathF.PI / 180f)
            : Math.Max(light.ShapeRadius, 0f);

        var p = new GpuParams
        {
            TexSizeFrame = new Float4(width, height, frameIndex, Math.Clamp(light.SampleCount, 1, 16)),
            LightTypePos = new Float4((float)light.Type, light.Position.X, light.Position.Y, light.Position.Z),
            LightDirRadius = new Float4(light.Direction.X, light.Direction.Y, light.Direction.Z, radiusParam),
            RangeBiasFlags = new Float4(
                Math.Max(light.MaxRange, 0.1f),
                Math.Max(light.NormalBias, 0.001f),
                0f,
                light.InstanceMask == 0u ? 0xFFu : light.InstanceMask),
        };

        IRayTracingShader shader = GetOrCreateShader();
        GraphicsBuffer paramsBuf = UploadParams(cmd, in p);
        accelStruct.Build(cmd);
        shader.SetTexture(cmd, "_WorldPosDepth", worldPosDepth);
        shader.SetTexture(cmd, "_WorldNormalRough", worldNormalRoughness);
        shader.SetBuffer(cmd, "_Params", paramsBuf);
        shader.SetStorageTexture(cmd, "_OutShadowMask", outShadowMask);
        shader.Dispatch(cmd, accelStruct, width, height);
        cmd.ResourceBarrier(GpuBarrierKind.ComputeWriteToSample, outShadowMask);
    }
}

/// <summary>RT-5b: Unified Ray-Traced Ambient Occlusion GPU dispatcher.</summary>
public sealed class RayTracedAOEffect : RayTracingEffectBase
{
    [StructLayout(LayoutKind.Sequential)]
    private struct GpuParams
    {
        public Float4 TexSizeFrame;
        public Float4 AoSettings;
    }

    public RayTracedAOEffect(RayTracingContext context)
        : base(context, DefaultShader.RayTracedAO) { }

    public void Encode(
        CommandBuffer cmd,
        IRayTracingAccelStruct accelStruct,
        GraphicsTexture worldPosDepth,
        GraphicsTexture worldNormalRoughness,
        GraphicsTexture outAo,
        uint width,
        uint height,
        uint frameIndex,
        float radius = 1.5f,
        float intensity = 1.0f,
        int sampleCount = 4,
        float occluderBias = 0.005f,
        uint instanceMask = 0xFFu)
    {
        var p = new GpuParams
        {
            TexSizeFrame = new Float4(width, height, frameIndex, Math.Clamp(sampleCount, 1, 16)),
            AoSettings = new Float4(Math.Max(radius, 0.05f), Math.Max(intensity, 0f), Math.Max(occluderBias, 0.001f), instanceMask == 0u ? 0xFFu : instanceMask),
        };

        IRayTracingShader shader = GetOrCreateShader();
        GraphicsBuffer paramsBuf = UploadParams(cmd, in p);
        accelStruct.Build(cmd);
        shader.SetTexture(cmd, "_WorldPosDepth", worldPosDepth);
        shader.SetTexture(cmd, "_WorldNormalRough", worldNormalRoughness);
        shader.SetBuffer(cmd, "_Params", paramsBuf);
        shader.SetStorageTexture(cmd, "_OutAo", outAo);
        shader.Dispatch(cmd, accelStruct, width, height);
        cmd.ResourceBarrier(GpuBarrierKind.ComputeWriteToSample, outAo);
    }
}

/// <summary>RT-5c: Unified Ray-Traced Specular Reflections (GGX VNDF) GPU dispatcher.</summary>
public sealed class RayTracedReflectionsEffect : RayTracingEffectBase
{
    [StructLayout(LayoutKind.Sequential)]
    private struct GpuParams
    {
        public Float4 TexSizeFrame;
        public Float4 CameraPosMaxLen;
        public Float4 ReflSettings;
        public Float4 LightDirInt;
        public Float4 LightColorSky;
        public Float4 SkyColorPad;
    }

    public RayTracedReflectionsEffect(RayTracingContext context)
        : base(context, DefaultShader.RayTracedReflections) { }

    public void Encode(
        CommandBuffer cmd,
        IRayTracingAccelStruct accelStruct,
        GraphicsTexture worldPosDepth,
        GraphicsTexture worldNormalRoughness,
        GraphicsTexture outReflections,
        uint width,
        uint height,
        uint frameIndex,
        Float3 cameraPosition,
        Float3 lightDirToLight,
        Float3 lightColor,
        float lightIntensity,
        Float3 skyColor,
        float skyIntensity = 0.35f,
        float maxRoughness = 0.65f,
        float maxRayLength = 60f,
        int sampleCount = 1,
        float clampValue = 16f,
        uint instanceMask = 0xFFu,
        bool isPointLight = false)
    {
        Float3 lVec = isPointLight ? lightDirToLight : Float3.NormalizeSafe(lightDirToLight, Float3.UnitY);
        var p = new GpuParams
        {
            TexSizeFrame = new Float4(width, height, frameIndex, Math.Clamp(sampleCount, 1, 8)),
            CameraPosMaxLen = new Float4(cameraPosition.X, cameraPosition.Y, cameraPosition.Z, Math.Max(maxRayLength, 1f)),
            ReflSettings = new Float4(Math.Clamp(maxRoughness, 0.01f, 1f), Math.Max(clampValue, 1f), 1f, instanceMask == 0u ? 0xFFu : instanceMask),
            LightDirInt = new Float4(lVec.X, lVec.Y, lVec.Z, Math.Max(lightIntensity, 0f)),
            LightColorSky = new Float4(lightColor.X, lightColor.Y, lightColor.Z, Math.Max(skyIntensity, 0f)),
            SkyColorPad = new Float4(skyColor.X, skyColor.Y, skyColor.Z, isPointLight ? 1f : 0f),
        };

        IRayTracingShader shader = GetOrCreateShader();
        GraphicsBuffer paramsBuf = UploadParams(cmd, in p);
        accelStruct.Build(cmd);
        shader.SetTexture(cmd, "_WorldPosDepth", worldPosDepth);
        shader.SetTexture(cmd, "_WorldNormalRough", worldNormalRoughness);
        shader.SetBuffer(cmd, "_Params", paramsBuf);
        shader.SetStorageTexture(cmd, "_OutReflections", outReflections);
        shader.Dispatch(cmd, accelStruct, width, height);
        cmd.ResourceBarrier(GpuBarrierKind.ComputeWriteToSample, outReflections);
    }
}

/// <summary>RT-5d: Per-pixel Ray-Traced Diffuse Global Illumination (RTGI) GPU dispatcher.</summary>
public sealed class RayTracedGiEffect : RayTracingEffectBase
{
    [StructLayout(LayoutKind.Sequential)]
    private struct GpuParams
    {
        public Float4 TexSizeFrame;
        public Float4 GiSettings;
        public Float4 LightDirInt;
        public Float4 LightColorSky;
        public Float4 SkyColorPad;
    }

    public RayTracedGiEffect(RayTracingContext context)
        : base(context, DefaultShader.RayTracedGI) { }

    public void Encode(
        CommandBuffer cmd,
        IRayTracingAccelStruct accelStruct,
        GraphicsTexture worldPosDepth,
        GraphicsTexture worldNormalRoughness,
        GraphicsTexture outGi,
        uint width,
        uint height,
        uint frameIndex,
        Float3 lightDirToLight,
        Float3 lightColor,
        float lightIntensity,
        Float3 skyColor,
        float skyIntensity = 0.25f,
        float maxRayLength = 30f,
        float intensity = 1.0f,
        int sampleCount = 4,
        float clampValue = 16f,
        uint instanceMask = 0xFFu,
        bool isPointLight = false)
    {
        Float3 lVec = isPointLight ? lightDirToLight : Float3.NormalizeSafe(lightDirToLight, Float3.UnitY);
        var p = new GpuParams
        {
            TexSizeFrame = new Float4(width, height, frameIndex, Math.Clamp(sampleCount, 1, 16)),
            GiSettings = new Float4(Math.Max(maxRayLength, 0.5f), Math.Max(intensity, 0f), Math.Max(clampValue, 1f), instanceMask == 0u ? 0xFFu : instanceMask),
            LightDirInt = new Float4(lVec.X, lVec.Y, lVec.Z, Math.Max(lightIntensity, 0f)),
            LightColorSky = new Float4(lightColor.X, lightColor.Y, lightColor.Z, Math.Max(skyIntensity, 0f)),
            SkyColorPad = new Float4(skyColor.X, skyColor.Y, skyColor.Z, isPointLight ? 1f : 0f),
        };

        IRayTracingShader shader = GetOrCreateShader();
        GraphicsBuffer paramsBuf = UploadParams(cmd, in p);
        accelStruct.Build(cmd);
        shader.SetTexture(cmd, "_WorldPosDepth", worldPosDepth);
        shader.SetTexture(cmd, "_WorldNormalRough", worldNormalRoughness);
        shader.SetBuffer(cmd, "_Params", paramsBuf);
        shader.SetStorageTexture(cmd, "_OutGi", outGi);
        shader.Dispatch(cmd, accelStruct, width, height);
        cmd.ResourceBarrier(GpuBarrierKind.ComputeWriteToSample, outGi);
    }
}

/// <summary>RT-5e: Iterative Multi-Bounce Recursive Rendering (glass refraction &amp; mirrors) GPU dispatcher.</summary>
public sealed class RecursiveRenderingEffect : RayTracingEffectBase
{
    [StructLayout(LayoutKind.Sequential)]
    private struct GpuParams
    {
        public Float4 TexSizeDepth;
        public Float4 CameraPosMask;
        public Float4 CameraRightFov;
        public Float4 CameraUpFov;
        public Float4 CameraForward;
        public Float4 LightDirInt;
        public Float4 LightColorSky;
        public Float4 SkyColorPad;
    }

    public RecursiveRenderingEffect(RayTracingContext context)
        : base(context, DefaultShader.RecursiveRendering) { }

    public void Encode(
        CommandBuffer cmd,
        IRayTracingAccelStruct accelStruct,
        GraphicsTexture outColor,
        uint width,
        uint height,
        Float3 cameraPos,
        Float3 cameraForward,
        Float3 cameraRight,
        Float3 cameraUp,
        float verticalFovDegrees,
        Float3 lightDirToLight,
        Float3 lightColor,
        float lightIntensity,
        Float3 skyColor,
        float skyIntensity = 0.6f,
        int maxDepth = 6,
        float maxRayLength = 60f,
        uint instanceMask = 0xFFu,
        bool isPointLight = false)
    {
        float aspect = height > 0 ? width / (float)height : 1f;
        float tanHalfFov = MathF.Tan(Math.Clamp(verticalFovDegrees, 5f, 160f) * 0.5f * MathF.PI / 180f);
        Float3 fwd = Float3.NormalizeSafe(cameraForward, -Float3.UnitZ);
        Float3 right = Float3.NormalizeSafe(cameraRight, Float3.UnitX);
        Float3 up = Float3.NormalizeSafe(cameraUp, Float3.UnitY);
        Float3 lVec = isPointLight ? lightDirToLight : Float3.NormalizeSafe(lightDirToLight, Float3.UnitY);

        var p = new GpuParams
        {
            TexSizeDepth = new Float4(width, height, Math.Clamp(maxDepth, 1, 8), Math.Max(maxRayLength, 1f)),
            CameraPosMask = new Float4(cameraPos.X, cameraPos.Y, cameraPos.Z, instanceMask == 0u ? 0xFFu : instanceMask),
            CameraRightFov = new Float4(right.X, right.Y, right.Z, tanHalfFov * aspect),
            CameraUpFov = new Float4(up.X, up.Y, up.Z, tanHalfFov),
            CameraForward = new Float4(fwd.X, fwd.Y, fwd.Z, 0f),
            LightDirInt = new Float4(lVec.X, lVec.Y, lVec.Z, Math.Max(lightIntensity, 0f)),
            LightColorSky = new Float4(lightColor.X, lightColor.Y, lightColor.Z, Math.Max(skyIntensity, 0f)),
            SkyColorPad = new Float4(skyColor.X, skyColor.Y, skyColor.Z, isPointLight ? 1f : 0f),
        };

        IRayTracingShader shader = GetOrCreateShader();
        GraphicsBuffer paramsBuf = UploadParams(cmd, in p);
        accelStruct.Build(cmd);
        shader.SetBuffer(cmd, "_Params", paramsBuf);
        shader.SetStorageTexture(cmd, "_OutColor", outColor);
        shader.Dispatch(cmd, accelStruct, width, height);
        cmd.ResourceBarrier(GpuBarrierKind.ComputeWriteToSample, outColor);
    }
}
