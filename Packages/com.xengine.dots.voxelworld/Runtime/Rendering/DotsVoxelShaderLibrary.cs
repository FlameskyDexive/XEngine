using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using XEngine.Runtime;
using XEngine.Runtime.AssetImporting;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Dots.VoxelWorld;

/// <summary>Vibrant Visuals graphics quality presets toggleable at runtime ([F7]).</summary>
public enum VoxelGraphicsPreset : byte
{
    /// <summary>Default balanced high-FPS Vibrant Visuals: 2048px 2-cascade static-cached soft shadows + fast HDR Bloom + ACES + FXAA.</summary>
    High = 0,
    /// <summary>Maximum fidelity: 4096px 4-cascade soft shadows (140m) + dynamic mob shadows + 13-tap Kino Bloom + ACES + FXAA.</summary>
    Ultra = 1,
    /// <summary>Maximum FPS: baked smooth voxel skylight/AO/torchlight (no realtime shadow atlas) + ACES + FXAA.</summary>
    Performance = 2,
}

/// <summary>
/// Loads and configures all 4 dual-backend (GLSL + Slang) Vibrant Visuals voxel shaders:
/// <c>DotsVoxelTerrain</c> (CSM-shadowed PBR terrain + ShadowCaster),
/// <c>DotsVoxelCutout</c> (wind-swaying subsurface foliage + alpha-cutout ShadowCaster),
/// <c>DotsVoxelWater</c> (shadow-receiving depth-tinted reflective water &amp; HDR lava),
/// and <c>DotsVoxelSkyDome</c> (Rayleigh/Mie atmospheric gradient sky dome &amp; twinkling stars),
/// plus one-call camera HDR + Kino Bloom + ACES Tonemapping + SMAA + CSM DirectionalLight setup.
/// </summary>
public static class DotsVoxelShaderLibrary
{
    public const string TerrainShaderFile = "DotsVoxelTerrain.shader";
    public const string CutoutShaderFile = "DotsVoxelCutout.shader";
    public const string WaterShaderFile = "DotsVoxelWater.shader";
    public const string SkyDomeShaderFile = "DotsVoxelSkyDome.shader";

    private static Shader? s_terrainShader;
    private static Shader? s_cutoutShader;
    private static Shader? s_waterShader;
    private static Shader? s_skyDomeShader;

    private static readonly Assembly s_runtimeAsm = typeof(Shader).Assembly;
    private static readonly string[] s_runtimeResources = s_runtimeAsm.GetManifestResourceNames();

    public static Shader LoadTerrainShader()
        => s_terrainShader ??= ParseShaderFile(TerrainShaderFile, "Assets/Defaults/DotsVoxelTerrain.shader");

    public static Shader LoadCutoutShader()
        => s_cutoutShader ??= ParseShaderFile(CutoutShaderFile, "Assets/Defaults/DotsVoxelCutout.shader");

    public static Shader LoadWaterShader()
        => s_waterShader ??= ParseShaderFile(WaterShaderFile, "Assets/Defaults/DotsVoxelWater.shader");

    public static Shader LoadSkyDomeShader()
        => s_skyDomeShader ??= ParseShaderFile(SkyDomeShaderFile, "Assets/Defaults/DotsVoxelSkyDome.shader");

    /// <summary>
    /// Configures a <see cref="Camera"/> and <see cref="DirectionalLight"/> with XEngine's native Vibrant Visuals
    /// stack: HDR render target, Bloom, ACES Filmic Tonemapping, FXAA 3.11 Anti-Aliasing, and Soft CSM Shadows.
    /// </summary>
    public static void ConfigureVibrantCameraAndSun(
        Camera camera,
        DirectionalLight sun,
        bool enableSoftShadows = true,
        VoxelGraphicsPreset preset = VoxelGraphicsPreset.High)
    {
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(sun);

        camera.HDR = true;
        camera.ClearFlags = CameraClearFlags.SolidColor;
        camera.Effects.Clear();

        if (preset == VoxelGraphicsPreset.Ultra)
        {
            QualitySettings.ShadowAtlasSize = 4096;
            QualitySettings.SoftShadowQuality = SoftShadowQuality.Medium;
            camera.Effects.Add(new BloomEffect
            {
                Threshold = 1.48f,
                SoftKnee = 0.42f,
                Intensity = 0.26f,
                Diffusion = 5.6f,
                Clamp = 6.0f,
                HighQualityDownsample = true,
                UseVolumeOverrides = false,
            });
        }
        else if (preset == VoxelGraphicsPreset.High)
        {
            QualitySettings.ShadowAtlasSize = 2048;
            QualitySettings.SoftShadowQuality = SoftShadowQuality.Low;
            camera.Effects.Add(new BloomEffect
            {
                Threshold = 1.48f,
                SoftKnee = 0.42f,
                Intensity = 0.26f,
                Iterations = 4,
                Diffusion = 0f,
                Clamp = 6.0f,
                HighQualityDownsample = false,
                UseVolumeOverrides = false,
            });
        }

        camera.Effects.Add(new TonemapperEffect
        {
            Type = TonemapperType.ACES,
            Contrast = 1.04f,
            Saturation = 1.05f,
            UseVolumeOverrides = false,
        });
        // FXAA 3.11 samples via SV_Position + BlitFramebuffer (100% upright on Vulkan, D3D12, Metal & OpenGL!).
        camera.Effects.Add(new FXAAEffect
        {
            EdgeThresholdMax = 0.0625f,
            EdgeThresholdMin = 0.0312f,
            SubpixelQuality = 0.65f,
            UseVolumeOverrides = false,
        });

        sun.CastShadows = enableSoftShadows && preset != VoxelGraphicsPreset.Performance;
        if (preset == VoxelGraphicsPreset.Ultra)
        {
            sun.ShadowResolution = DirectionalLight.Resolution._2048;
            sun.Cascades = DirectionalLight.CascadeCount.Four;
            sun.SplitMode = DirectionalLight.CascadeSplitMode.Custom;
            sun.Cascade4Splits = new Float3(0.08f, 0.22f, 0.50f);
            sun.ShadowDistance = 140f;
            sun.ShadowPancakeDepth = 180f;
        }
        else
        {
            sun.ShadowResolution = DirectionalLight.Resolution._1024;
            sun.Cascades = DirectionalLight.CascadeCount.Two;
            sun.SplitMode = DirectionalLight.CascadeSplitMode.Custom;
            sun.Cascade2Split = 0.28f;
            sun.ShadowDistance = 96f;
            sun.ShadowPancakeDepth = 128f;
        }
        sun.CascadeBlendWidth = 0.14f;
        sun.ShadowFadeFraction = 0.22f;
        sun.ShadowQuality = ShadowQuality.Soft;
        sun.ShadowBias = 0.0012f;
        sun.ShadowNormalBias = 0.07f;
        sun.ShadowStrength = 0.58f;
    }

    public static Material CreateTerrainMaterial(Texture2DArray atlas, Texture2D? materialLut = null)
    {
        ArgumentNullException.ThrowIfNull(atlas);
        var mat = new Material(LoadTerrainShader()) { Name = "DotsVoxelTerrain" };
        mat.SetTexture2DArray("_VoxelAtlas", atlas);
        if (materialLut is not null) mat.SetTexture("_MaterialLut", materialLut);
        ApplyDaylightUniforms(mat, new Float3(0.48f, 0.78f, -0.34f), 1.0f, new Color(0.64f, 0.84f, 0.98f, 1f), 140f, 520f);
        ApplyHandLightUniforms(mat, new Float3(0, -999, 0), 0f, new Float3(1.12f, 0.72f, 0.34f), 0f);
        return mat;
    }

    public static Material CreateCutoutMaterial(Texture2DArray atlas, Texture2D? materialLut = null)
    {
        ArgumentNullException.ThrowIfNull(atlas);
        var mat = new Material(LoadCutoutShader()) { Name = "DotsVoxelCutout" };
        mat.SetTexture2DArray("_VoxelAtlas", atlas);
        if (materialLut is not null) mat.SetTexture("_MaterialLut", materialLut);
        ApplyDaylightUniforms(mat, new Float3(0.48f, 0.78f, -0.34f), 1.0f, new Color(0.64f, 0.84f, 0.98f, 1f), 140f, 520f);
        ApplyHandLightUniforms(mat, new Float3(0, -999, 0), 0f, new Float3(1.12f, 0.72f, 0.34f), 0f);
        return mat;
    }

    public static Material CreateWaterMaterial(Texture2DArray atlas)
    {
        ArgumentNullException.ThrowIfNull(atlas);
        var mat = new Material(LoadWaterShader()) { Name = "DotsVoxelWater" };
        mat.SetTexture2DArray("_VoxelAtlas", atlas);
        mat.SetColor("_WaterTint", new Color(0.18f, 0.66f, 0.84f, 0.78f));
        mat.SetColor("_SkyReflect", new Color(0.58f, 0.82f, 0.98f, 1.0f));
        ApplyDaylightUniforms(mat, new Float3(0.48f, 0.78f, -0.34f), 1.0f, new Color(0.64f, 0.84f, 0.98f, 1f), 140f, 520f);
        return mat;
    }

    public static Material CreateSkyDomeMaterial()
    {
        var mat = new Material(LoadSkyDomeShader()) { Name = "DotsVoxelSkyDome" };
        ApplySkyDomeUniforms(mat,
            new Color(0.16f, 0.44f, 0.88f, 1f),
            new Color(0.64f, 0.84f, 0.98f, 1f),
            new Color(0.36f, 0.52f, 0.68f, 1f),
            new Float3(0.48f, 0.78f, -0.34f), 1.0f,
            new Color(1.60f, 1.15f, 0.72f, 1f),
            new Float3(-0.36f, 0.52f, 0.64f), 0.0f);
        return mat;
    }

    public static void ApplySkyDomeUniforms(
        Material material,
        Color zenithColor,
        Color horizonColor,
        Color groundColor,
        Float3 sunDirection,
        float dayFactor,
        Color sunGlowColor,
        Float3 moonDirection,
        float nightFactor)
    {
        Float3 sd = Float3.Normalize(sunDirection);
        Float3 md = Float3.Normalize(moonDirection);
        material.SetColor("_ZenithColor", zenithColor);
        material.SetColor("_HorizonColor", horizonColor);
        material.SetColor("_GroundColor", groundColor);
        material.SetVector("_SunDirection", new Float4(sd.X, sd.Y, sd.Z, dayFactor));
        material.SetColor("_SunGlowColor", sunGlowColor);
        material.SetVector("_MoonDirection", new Float4(md.X, md.Y, md.Z, nightFactor));
    }

    public static void ApplyDaylightUniforms(
        Material material,
        Float3 sunDirection,
        float dayFactor,
        Color fogColor,
        float fogStart,
        float fogEnd,
        Color? sunGlowColor = null)
    {
        Float3 dir = Float3.Normalize(sunDirection);
        material.SetVector("_SunDirection", new Float4(dir.X, dir.Y, dir.Z, dayFactor));
        material.SetColor("_VoxelFogColor", fogColor);
        material.SetVector("_VoxelFogParams", new Float4(fogStart, fogEnd, 1.0f, 1.0f));
        if (sunGlowColor.HasValue)
            material.SetColor("_SunGlowColor", sunGlowColor.Value);
    }

    public static void ApplyHandLightUniforms(
        Material material,
        Float3 position,
        float radius,
        Float3 color,
        float intensity)
    {
        material.SetVector("_HandLightPos", new Float4(position.X, position.Y, position.Z, radius));
        material.SetVector("_HandLightColor", new Float4(color.X, color.Y, color.Z, intensity));
    }

    public static string ReadShaderSource(string fileName)
    {
        foreach (string path in EnumerateShaderPaths(fileName))
        {
            if (File.Exists(path))
                return File.ReadAllText(path);
        }
        throw new FileNotFoundException(
            $"Could not locate {fileName} under Packages/com.xengine.dots.voxelworld/Runtime/Shaders/.");
    }

    public static IEnumerable<string> EnumerateShaderPaths(string fileName)
    {
        yield return Path.Combine(
            AppContext.BaseDirectory,
            "Packages", "com.xengine.dots.voxelworld", "Runtime", "Shaders", fileName);

        string? asmDir = Path.GetDirectoryName(typeof(DotsVoxelShaderLibrary).Assembly.Location);
        if (!string.IsNullOrEmpty(asmDir))
        {
            yield return Path.Combine(asmDir, "Shaders", fileName);
            yield return Path.Combine(asmDir, "Runtime", "Shaders", fileName);
        }

        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, "Packages", "com.xengine.dots.voxelworld", "Runtime", "Shaders", fileName);
            if (File.Exists(candidate))
                yield return candidate;
            if (File.Exists(Path.Combine(dir.FullName, "XEngine.sln")))
                break;
            dir = dir.Parent;
        }

        dir = new DirectoryInfo(Environment.CurrentDirectory);
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, "Packages", "com.xengine.dots.voxelworld", "Runtime", "Shaders", fileName);
            if (File.Exists(candidate))
                yield return candidate;
            if (File.Exists(Path.Combine(dir.FullName, "XEngine.sln")))
                break;
            dir = dir.Parent;
        }
    }

    private static Shader ParseShaderFile(string fileName, string virtualPath)
    {
        string source = ReadShaderSource(fileName);
        if (!ShaderParser.ParseShader(virtualPath, source, ResolveRuntimeInclude, out Shader? shader) || shader is null)
            throw new InvalidOperationException($"Failed to parse shader {fileName}.");
        return shader;
    }

    private static string? ResolveRuntimeInclude(string path)
    {
        string normalized = path.Replace('\\', '/').TrimStart('/');
        string? text = TryReadEmbeddedResource(normalized)
            ?? TryReadEmbeddedResource($"Assets/Defaults/{normalized}");
        if (text != null) return text;

        DirectoryInfo? dir = new(Environment.CurrentDirectory);
        while (dir != null)
        {
            string p = Path.Combine(dir.FullName, "XEngine.Runtime", "Assets", "Defaults", normalized);
            if (File.Exists(p)) return File.ReadAllText(p);
            if (File.Exists(Path.Combine(dir.FullName, "XEngine.sln"))) break;
            dir = dir.Parent;
        }
        return null;
    }

    private static string? TryReadEmbeddedResource(string logicalPath)
    {
        string suffix = logicalPath.Replace('/', '.');
        for (int i = 0; i < s_runtimeResources.Length; i++)
        {
            string res = s_runtimeResources[i];
            if (res.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return ReadResourceText(res, CompressionModeKind.None);
            if (res.EndsWith(suffix + ".br", StringComparison.OrdinalIgnoreCase))
                return ReadResourceText(res, CompressionModeKind.Brotli);
            if (res.EndsWith(suffix + ".gz", StringComparison.OrdinalIgnoreCase))
                return ReadResourceText(res, CompressionModeKind.GZip);
        }
        return null;
    }

    private enum CompressionModeKind : byte { None, Brotli, GZip }

    private static string? ReadResourceText(string resourceName, CompressionModeKind mode)
    {
        using Stream? raw = s_runtimeAsm.GetManifestResourceStream(resourceName);
        if (raw == null) return null;
        using Stream decoded = mode switch
        {
            CompressionModeKind.Brotli => new BrotliStream(raw, CompressionMode.Decompress),
            CompressionModeKind.GZip => new GZipStream(raw, CompressionMode.Decompress),
            _ => raw,
        };
        using var reader = new StreamReader(decoded);
        return reader.ReadToEnd();
    }
}
