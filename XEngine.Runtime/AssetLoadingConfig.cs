// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

namespace XEngine.Runtime;

/// <summary>
/// Global toggle for asynchronous (background-threaded) asset loading.
/// <para>
/// When <see cref="AsyncEnabled"/> is true, <see cref="AssetRef{T}.Res"/> resolves
/// non-blocking: it returns the cached instance if present, otherwise queues a load on
/// the <see cref="AssetLoader"/> background thread and returns null until the asset
/// streams in. When false, <c>.Res</c> blocks and loads synchronously (legacy behavior).
/// </para>
/// <para>
/// Driven by the "Async Asset Loading" project setting (default ON). The editor's
/// settings apply path and the standalone <c>PlayerSettingsLoader</c> both write here.
/// </para>
/// </summary>
public static class AssetLoadingConfig
{
    /// <summary>Whether asset resolution streams on a background thread (true) or blocks (false).</summary>
    public static volatile bool AsyncEnabled = true;

    /// <summary>Discover referenced render, animation and audio resources during streaming.</summary>
    public static volatile bool PreloadDependencies = true;
    /// <summary>Maximum speculative requests admitted per frame, behind explicit loads.</summary>
    public static int DependencyRequestsPerFrame { get; set; } = 8;
    /// <summary>Prime enabled auto-play videos while building an asynchronous scene.</summary>
    public static bool PredecodeSceneVideos { get; set; } = true;
    /// <summary>Queue mesh/material combinations encountered in asynchronous scenes.</summary>
    public static bool WarmupSceneShaders { get; set; } = true;
    /// <summary>Soft main-thread time limit. A single shader pass cannot be interrupted.</summary>
    public static double ShaderWarmupBudgetMilliseconds { get; set; } = 1;
    /// <summary>Soft limit on estimated cached asset payloads. Zero disables pressure eviction.</summary>
    public static long CacheBudgetBytes { get; set; } = 512L * 1024 * 1024;
    /// <summary>Maximum number of cold assets released per frame under pressure.</summary>
    public static int CacheEvictionsPerFrame { get; set; } = 4;

    /// <summary>Upper bound on scene construction time. Busy frames get a smaller slice.</summary>
    public static double SceneLoadBudgetMilliseconds { get; set; } = 8;

    /// <summary>Upper bound on scene construction steps per frame, including hierarchy and registration.</summary>
    public static int SceneLoadStepsPerFrame { get; set; } = 2048;

    /// <summary>Soft time limit for queued texture uploads per frame. A single row or mip is indivisible.</summary>
    public static double TextureUploadBudgetMilliseconds { get; set; } = 2;

    /// <summary>Shared byte budget for streamed textures per frame. At least one row or mip can progress.</summary>
    public static int TextureUploadBytesPerFrame { get; set; } = 4 * 1024 * 1024;
}
