// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

namespace XEngine.Runtime.Rendering;

/// <summary>Runtime GI implementation selected by the scene or volume resolver.</summary>
public enum GiMethod : byte
{
    ScreenSpace = 0,
    SurfaceCache = 1,
    RayTraced = 2,
}

/// <summary>Surface Cache ray query implementation.</summary>
public enum GiTraceMode : byte
{
    Auto = 0,
    Software = 1,
    Hardware = 2,
}

/// <summary>Stable quality presets shared by the editor and runtime.</summary>
public enum GiQuality : byte
{
    Low = 0,
    Medium = 1,
    High = 2,
    Ultra = 3,
    Custom = 4,
}

/// <summary>
/// Resolved per-camera settings. Keeping this as a small value type makes the renderer able to
/// cache the result and avoids constructing a settings object in the frame loop.
/// </summary>
public readonly struct SurfaceCacheSettings
{
    // Hard safety bounds; quality/performance acceptance may lower these further.
    public const int MaxCacheCapacity = 262144;
    public readonly bool Enabled;
    public readonly GiTraceMode TraceMode;
    public readonly GiQuality Quality;
    public readonly float Intensity;
    public readonly float CacheSize;
    public readonly int CascadeCount;
    public readonly int CacheCapacity;
    public readonly int UpdatesPerFrame;
    public readonly bool MultiBounce;

    public SurfaceCacheSettings(
        bool enabled,
        GiTraceMode traceMode,
        GiQuality quality,
        float intensity,
        float cacheSize,
        int cascadeCount,
        int cacheCapacity,
        int updatesPerFrame,
        bool multiBounce)
    {
        Enabled = enabled;
        TraceMode = traceMode;
        Quality = quality;
        Intensity = intensity;
        CacheSize = cacheSize;
        CascadeCount = cascadeCount;
        CacheCapacity = cacheCapacity;
        UpdatesPerFrame = updatesPerFrame;
        MultiBounce = multiBounce;
    }

    public static SurfaceCacheSettings FromScene(in XEngine.Runtime.Resources.Scene.GiParams gi)
    {
        int cascades = gi.CascadeCount < 1 ? 1 : gi.CascadeCount > 8 ? 8 : gi.CascadeCount;
        int capacity = System.Math.Clamp(gi.CacheCapacity, 256, MaxCacheCapacity);
        int updates = System.Math.Clamp(gi.CacheUpdatesPerFrame, 1, capacity);
        float size = float.IsFinite(gi.CacheSize) ? System.Math.Clamp(gi.CacheSize, 1f, 65536f) : 32f;
        return new SurfaceCacheSettings(
            gi.Enable && gi.Method == GiMethod.SurfaceCache,
            System.Enum.IsDefined(gi.TraceMode) ? gi.TraceMode : GiTraceMode.Auto,
            System.Enum.IsDefined(gi.Quality) ? gi.Quality : GiQuality.Medium,
            float.IsFinite(gi.Intensity) ? System.Math.Max(gi.Intensity, 0f) : 1f,
            size,
            cascades,
            capacity,
            updates,
            gi.MultiBounce);
    }

    /// <summary>Resolves a scene baseline with an optional blended volume override.</summary>
    public static SurfaceCacheSettings FromSceneAndVolume(
        in XEngine.Runtime.Resources.Scene.GiParams scene,
        GlobalIlluminationVolumeComponent? volume)
    {
        SurfaceCacheSettings baseSettings = FromScene(in scene);
        if (volume == null || !volume.Active)
            return baseSettings;
        bool enabled = volume.OverrideEnable ? volume.Enable : scene.Enable;
        GiMethod method = volume.OverrideMethod ? volume.Method : scene.Method;
        GiTraceMode trace = volume.OverrideTraceMode ? volume.TraceMode : baseSettings.TraceMode;
        GiQuality quality = volume.OverrideQuality ? volume.Quality : baseSettings.Quality;
        float size = volume.OverrideCacheSize ? volume.CacheSize : baseSettings.CacheSize;
        int cascades = volume.OverrideCascadeCount ? volume.CascadeCount : baseSettings.CascadeCount;
        int capacity = volume.OverrideCacheCapacity ? volume.CacheCapacity : baseSettings.CacheCapacity;
        int updates = volume.OverrideCacheUpdatesPerFrame ? volume.CacheUpdatesPerFrame : baseSettings.UpdatesPerFrame;
        bool multiBounce = volume.OverrideMultiBounce ? volume.MultiBounce : baseSettings.MultiBounce;
        var merged = new XEngine.Runtime.Resources.Scene.GiParams
        {
            Enable = enabled,
            Method = method,
            TraceMode = trace,
            Quality = quality,
            Intensity = volume.OverrideIntensity ? volume.Intensity : baseSettings.Intensity,
            CacheSize = size,
            CascadeCount = cascades,
            CacheCapacity = capacity,
            CacheUpdatesPerFrame = updates,
            MultiBounce = multiBounce,
        };
        return FromScene(in merged);
    }
}
