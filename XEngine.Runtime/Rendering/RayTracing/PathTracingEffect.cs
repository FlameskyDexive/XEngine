// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Runtime.InteropServices;

using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering.RayTracing;

/// <summary>Direct light hint for Next-Event Estimation in <see cref="PathTracingEffect"/>.</summary>
public enum PathTracingDirectLightType
{
    None = 0,
    Point = 1,
    Directional = 2,
}

/// <summary>Per-dispatch configuration for <see cref="PathTracingEffect"/> (RT-6a).</summary>
public struct PathTracingSettings
{
    public int Width;
    public int Height;
    public int MinDepth;
    public int MaxDepth;
    public float MaxIntensity;
    public bool EnableSky;
    public Float3 SkyColor;

    public Float3 CameraPosition;
    public Float3 CameraRight;
    public Float3 CameraUp;
    public Float3 CameraForward;
    public float TanHalfFovY;
    public float Aspect;
    public float ApertureRadius;
    public float FocusDistance;
    public uint InstanceMask;

    public PathTracingDirectLightType DirectLightType;
    public Float3 DirectLightPosOrDir;
    public Float3 DirectLightColor;
    public float DirectLightRadius;

    public static PathTracingSettings FromLookAt(
        int width,
        int height,
        Float3 eye,
        Float3 target,
        Float3 up,
        float fovYDegrees = 50f,
        int minDepth = 3,
        int maxDepth = 6)
    {
        Float3 fwd = Float3.NormalizeSafe(target - eye, Float3.UnitZ);
        Float3 right = Float3.NormalizeSafe(Float3.Cross(fwd, up), Float3.UnitX);
        Float3 camUp = Float3.NormalizeSafe(Float3.Cross(right, fwd), Float3.UnitY);
        float tanHalf = MathF.Tan(fovYDegrees * 0.5f * (MathF.PI / 180f));
        return new PathTracingSettings
        {
            Width = width,
            Height = height,
            MinDepth = minDepth,
            MaxDepth = maxDepth,
            MaxIntensity = 12f,
            EnableSky = true,
            SkyColor = new Float3(0.05f, 0.06f, 0.08f),
            CameraPosition = eye,
            CameraRight = right,
            CameraUp = camUp,
            CameraForward = fwd,
            TanHalfFovY = tanHalf,
            Aspect = width / (float)Math.Max(height, 1),
            ApertureRadius = 0f,
            FocusDistance = 4f,
            InstanceMask = 0xFFu,
            DirectLightType = PathTracingDirectLightType.None,
            DirectLightPosOrDir = Float3.UnitY,
            DirectLightColor = Float3.Zero,
            DirectLightRadius = 0f,
        };
    }

    public static PathTracingSettings FromCamera(
        Camera camera,
        int width,
        int height,
        PathTracingVolumeComponent? volume,
        Float3 skyColor,
        PathTracingDirectLightType directLightType = PathTracingDirectLightType.None,
        Float3 directLightPosOrDir = default,
        Float3 directLightColor = default,
        float directLightRadius = 0f)
    {
        Float4x4 ltw = camera.Transform.LocalToWorldMatrix;
        Float3 pos = new(ltw.c3.X, ltw.c3.Y, ltw.c3.Z);
        Float3 right = Float3.NormalizeSafe(new Float3(ltw.c0.X, ltw.c0.Y, ltw.c0.Z), Float3.UnitX);
        Float3 up = Float3.NormalizeSafe(new Float3(ltw.c1.X, ltw.c1.Y, ltw.c1.Z), Float3.UnitY);
        Float3 fwd = Float3.NormalizeSafe(new Float3(ltw.c2.X, ltw.c2.Y, ltw.c2.Z), Float3.UnitZ);
        float tanHalf = MathF.Tan(camera.FieldOfView * 0.5f * (MathF.PI / 180f));
        return new PathTracingSettings
        {
            Width = width,
            Height = height,
            MinDepth = volume != null ? Math.Clamp(volume.MinDepth, 1, 12) : 2,
            MaxDepth = volume != null ? Math.Clamp(volume.MaxDepth, 1, 12) : 6,
            MaxIntensity = volume != null ? Math.Max(volume.MaxIntensity, 1f) : 10f,
            EnableSky = volume == null || volume.EnableSky,
            SkyColor = skyColor,
            CameraPosition = pos,
            CameraRight = right,
            CameraUp = up,
            CameraForward = fwd,
            TanHalfFovY = tanHalf,
            Aspect = width / (float)Math.Max(height, 1),
            ApertureRadius = volume != null ? Math.Max(volume.ApertureRadius, 0f) : 0f,
            FocusDistance = volume != null ? Math.Max(volume.FocusDistance, 0.1f) : 5f,
            InstanceMask = 0xFFu,
            DirectLightType = directLightType,
            DirectLightPosOrDir = directLightPosOrDir,
            DirectLightColor = directLightColor,
            DirectLightRadius = directLightRadius,
        };
    }
}

/// <summary>
/// RT-6a: Progressive Unidirectional Monte Carlo Path Tracer (Ground Truth Reference).
/// Uses <see cref="DefaultShader.PathTracing"/> via <see cref="RayTracingContext"/> so identical
/// path-tracing code runs on Hardware RayQuery (D3D12 DXR 1.1 / Vulkan KHR / Metal 2.3+) and
/// GPU Compute SAH BVH fallback, accumulating into RGBA32F ping-pong targets and auto-resetting
/// whenever camera, DoF/depth parameters, or acceleration-structure version change.
/// </summary>
public sealed class PathTracingEffect : RayTracingEffectBase
{
    [StructLayout(LayoutKind.Sequential)]
    private struct PathTraceParamsGpu
    {
        public Float4 TexSizeSample;
        public Float4 DepthClampMask;
        public Float4 CameraPosAperture;
        public Float4 CameraRightFov;
        public Float4 CameraUpFov;
        public Float4 CameraFwdFocus;
        public Float4 SkyColorFlags;
        public Float4 LightPosType;
        public Float4 LightColorRadius;
    }

    private int _accumulatedSamples;
    private ulong _lastAccelVersion;
    private ulong _lastSettingsHash;
    private bool _hasHistory;

    /// <summary>Total samples accumulated since the last <see cref="ResetAccumulation"/> or auto-reset.</summary>
    public int AccumulatedSamples => _accumulatedSamples;

    /// <summary>Acceleration-structure version observed on the previous dispatch.</summary>
    public ulong LastAccelVersion => _lastAccelVersion;

    public PathTracingEffect(RayTracingContext context)
        : base(context, DefaultShader.PathTracing, "RayTracing")
    {
    }

    /// <summary>Resets progressive accumulation so the next dispatch starts from sample 0.</summary>
    public void ResetAccumulation()
    {
        _accumulatedSamples = 0;
        _hasHistory = false;
    }

    /// <summary>
    /// Computes a stable 64-bit hash of camera pose, lens/depth settings, and scene lighting so
    /// progressive accumulation automatically resets whenever any view or path-trace parameter changes.
    /// </summary>
    public static ulong ComputeSettingsHash(in PathTracingSettings s)
    {
        ulong h = 14695981039346656037ul;
        Mix(ref h, (uint)s.Width);
        Mix(ref h, (uint)s.Height);
        Mix(ref h, (uint)s.MinDepth);
        Mix(ref h, (uint)s.MaxDepth);
        MixFloat(ref h, s.MaxIntensity);
        Mix(ref h, s.EnableSky ? 1u : 0u);
        MixFloat3(ref h, s.SkyColor);
        MixFloat3(ref h, s.CameraPosition);
        MixFloat3(ref h, s.CameraRight);
        MixFloat3(ref h, s.CameraUp);
        MixFloat3(ref h, s.CameraForward);
        MixFloat(ref h, s.TanHalfFovY);
        MixFloat(ref h, s.Aspect);
        MixFloat(ref h, s.ApertureRadius);
        MixFloat(ref h, s.FocusDistance);
        Mix(ref h, s.InstanceMask);
        Mix(ref h, (uint)s.DirectLightType);
        MixFloat3(ref h, s.DirectLightPosOrDir);
        MixFloat3(ref h, s.DirectLightColor);
        MixFloat(ref h, s.DirectLightRadius);
        return h;
    }

    /// <summary>
    /// Checks whether the scene acceleration structure or settings changed since the last dispatch,
    /// resetting <see cref="AccumulatedSamples"/> to 0 when dirty. Returns true if a reset occurred.
    /// </summary>
    public bool CheckAndAutoReset(IRayTracingAccelStruct accelStruct, in PathTracingSettings settings)
    {
        ulong hash = ComputeSettingsHash(in settings);
        ulong ver = accelStruct.Version;
        if (!_hasHistory || _lastSettingsHash != hash || _lastAccelVersion != ver)
        {
            _accumulatedSamples = 0;
            _lastSettingsHash = hash;
            _lastAccelVersion = ver;
            _hasHistory = true;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Encodes one progressive path-tracing sample batch into <paramref name="cmd"/>.
    /// <paramref name="prevAccum"/> and <paramref name="outAccum"/> MUST be distinct RGBA32F
    /// (<see cref="TextureImageFormat.Float4"/>) textures (ping-pong pair) so shader reads and
    /// UAV writes never alias.
    /// </summary>
    public void EncodeSampleBatch(
        CommandBuffer cmd,
        IRayTracingAccelStruct accelStruct,
        GraphicsTexture prevAccum,
        GraphicsTexture outAccum,
        in PathTracingSettings settings,
        int samplesPerDispatch = 1,
        int? explicitBaseSample = null)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        ArgumentNullException.ThrowIfNull(accelStruct);
        ArgumentNullException.ThrowIfNull(prevAccum);
        ArgumentNullException.ThrowIfNull(outAccum);
        if (ReferenceEquals(prevAccum, outAccum))
            throw new ArgumentException("prevAccum and outAccum must be distinct ping-pong textures.");
        if (settings.Width <= 0 || settings.Height <= 0)
            throw new ArgumentOutOfRangeException(nameof(settings), "Resolution must be positive.");

        int batch = Math.Max(samplesPerDispatch, 1);
        int baseSample;
        if (explicitBaseSample.HasValue)
        {
            baseSample = Math.Max(explicitBaseSample.Value, 0);
            _lastAccelVersion = accelStruct.Version;
            _lastSettingsHash = ComputeSettingsHash(in settings);
            _hasHistory = true;
            _accumulatedSamples = baseSample + batch;
        }
        else
        {
            CheckAndAutoReset(accelStruct, in settings);
            baseSample = _accumulatedSamples;
            _accumulatedSamples += batch;
        }

        int minDepth = Math.Clamp(settings.MinDepth, 1, 12);
        int maxDepth = Math.Clamp(settings.MaxDepth, minDepth, 12);

        var gpu = new PathTraceParamsGpu
        {
            TexSizeSample = new Float4(settings.Width, settings.Height, baseSample, batch),
            DepthClampMask = new Float4(minDepth, maxDepth, Math.Max(settings.MaxIntensity, 1f), settings.InstanceMask == 0u ? 255f : settings.InstanceMask),
            CameraPosAperture = new Float4(settings.CameraPosition.X, settings.CameraPosition.Y, settings.CameraPosition.Z, Math.Max(settings.ApertureRadius, 0f)),
            CameraRightFov = new Float4(settings.CameraRight.X, settings.CameraRight.Y, settings.CameraRight.Z, settings.TanHalfFovY * settings.Aspect),
            CameraUpFov = new Float4(settings.CameraUp.X, settings.CameraUp.Y, settings.CameraUp.Z, settings.TanHalfFovY),
            CameraFwdFocus = new Float4(settings.CameraForward.X, settings.CameraForward.Y, settings.CameraForward.Z, Math.Max(settings.FocusDistance, 0.1f)),
            SkyColorFlags = new Float4(settings.SkyColor.X, settings.SkyColor.Y, settings.SkyColor.Z, settings.EnableSky ? 1f : 0f),
            LightPosType = new Float4(settings.DirectLightPosOrDir.X, settings.DirectLightPosOrDir.Y, settings.DirectLightPosOrDir.Z, (float)(int)settings.DirectLightType),
            LightColorRadius = new Float4(settings.DirectLightColor.X, settings.DirectLightColor.Y, settings.DirectLightColor.Z, Math.Max(settings.DirectLightRadius, 0f)),
        };

        GraphicsBuffer paramsBuf = UploadParams(cmd, in gpu);
        IRayTracingShader shader = GetOrCreateShader();
        shader.SetBuffer(cmd, "_Params", paramsBuf);
        shader.SetTexture(cmd, "_PrevAccum", prevAccum);
        shader.SetStorageTexture(cmd, "_OutAccum", outAccum);
        shader.Dispatch(cmd, accelStruct, (uint)settings.Width, (uint)settings.Height, 1u);
        cmd.ResourceBarrier(GpuBarrierKind.ComputeWriteToSample, outAccum);
    }

    private static void Mix(ref ulong h, uint v)
    {
        h ^= v;
        h *= 1099511628211ul;
    }

    private static void MixFloat(ref ulong h, float f)
    {
        // Quantize slightly or normalize -0 to +0 so identical views hash identically.
        if (f == 0f) f = 0f;
        Mix(ref h, BitConverter.SingleToUInt32Bits(f));
    }

    private static void MixFloat3(ref ulong h, Float3 v)
    {
        MixFloat(ref h, v.X);
        MixFloat(ref h, v.Y);
        MixFloat(ref h, v.Z);
    }
}
