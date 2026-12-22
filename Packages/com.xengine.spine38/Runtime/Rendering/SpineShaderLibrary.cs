using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;

using XEngine.Runtime;
using XEngine.Runtime.AssetImporting;
using XEngine.Runtime.Resources;

namespace XEngine.Spine38;

/// <summary>Loads all 11 packaged Spine 3.8 dual GLSL+Slang shaders (embedded + disk fallback).</summary>
public static class SpineShaderLibrary
{
    public const string SkeletonShaderAssetName = "Skeleton.shader";
    public const string SkeletonStraightAlphaShaderAssetName = "SkeletonStraightAlpha.shader";
    public const string SkeletonLitShaderAssetName = "SkeletonLit.shader";
    public const string SkeletonDiffuseShaderAssetName = "SkeletonDiffuse.shader";
    public const string SkeletonAdditiveShaderAssetName = "SkeletonAdditive.shader";
    public const string SkeletonMultiplyShaderAssetName = "SkeletonMultiply.shader";
    public const string SkeletonScreenShaderAssetName = "SkeletonScreen.shader";
    public const string SkeletonTintBlackShaderAssetName = "SkeletonTintBlack.shader";
    public const string SkeletonFillShaderAssetName = "SkeletonFill.shader";
    public const string SkeletonGhostShaderAssetName = "SkeletonGhost.shader";
    public const string SkeletonUIShaderAssetName = "SkeletonUI.shader";

    public const string SkeletonShaderPath = "$Default:Shader/Spine38Skeleton";
    public const string SkeletonStraightAlphaShaderPath = "$Default:Shader/Spine38SkeletonStraightAlpha";
    public const string SkeletonLitShaderPath = "$Default:Shader/Spine38SkeletonLit";
    public const string SkeletonDiffuseShaderPath = "$Default:Shader/Spine38SkeletonDiffuse";
    public const string SkeletonAdditiveShaderPath = "$Default:Shader/Spine38SkeletonAdditive";
    public const string SkeletonMultiplyShaderPath = "$Default:Shader/Spine38SkeletonMultiply";
    public const string SkeletonScreenShaderPath = "$Default:Shader/Spine38SkeletonScreen";
    public const string SkeletonTintBlackShaderPath = "$Default:Shader/Spine38SkeletonTintBlack";
    public const string SkeletonFillShaderPath = "$Default:Shader/Spine38SkeletonFill";
    public const string SkeletonGhostShaderPath = "$Default:Shader/Spine38SkeletonGhost";
    public const string SkeletonUIShaderPath = "$Default:Shader/Spine38SkeletonUI";

    public static Guid SkeletonShaderGuid { get; } = BuiltInAssets.DeterministicGuid(SkeletonShaderPath);
    public static Guid SkeletonStraightAlphaShaderGuid { get; } = BuiltInAssets.DeterministicGuid(SkeletonStraightAlphaShaderPath);
    public static Guid SkeletonLitShaderGuid { get; } = BuiltInAssets.DeterministicGuid(SkeletonLitShaderPath);
    public static Guid SkeletonDiffuseShaderGuid { get; } = BuiltInAssets.DeterministicGuid(SkeletonDiffuseShaderPath);
    public static Guid SkeletonAdditiveShaderGuid { get; } = BuiltInAssets.DeterministicGuid(SkeletonAdditiveShaderPath);
    public static Guid SkeletonMultiplyShaderGuid { get; } = BuiltInAssets.DeterministicGuid(SkeletonMultiplyShaderPath);
    public static Guid SkeletonScreenShaderGuid { get; } = BuiltInAssets.DeterministicGuid(SkeletonScreenShaderPath);
    public static Guid SkeletonTintBlackShaderGuid { get; } = BuiltInAssets.DeterministicGuid(SkeletonTintBlackShaderPath);
    public static Guid SkeletonFillShaderGuid { get; } = BuiltInAssets.DeterministicGuid(SkeletonFillShaderPath);
    public static Guid SkeletonGhostShaderGuid { get; } = BuiltInAssets.DeterministicGuid(SkeletonGhostShaderPath);
    public static Guid SkeletonUIShaderGuid { get; } = BuiltInAssets.DeterministicGuid(SkeletonUIShaderPath);

    private static Material? s_skeleton;
    private static Material? s_straightAlpha;
    private static Material? s_lit;
    private static Material? s_diffuse;
    private static Material? s_additive;
    private static Material? s_multiply;
    private static Material? s_screen;
    private static Material? s_tintBlack;
    private static Material? s_fill;
    private static Material? s_ghost;
    private static Material? s_ui;

    [ModuleInitializer]
    [OnAssemblyLoad(Order = -900)]
    internal static void Register()
    {
        RegisterShader(SkeletonShaderPath, "Spine38Skeleton", SkeletonShaderAssetName);
        RegisterShader(SkeletonStraightAlphaShaderPath, "Spine38SkeletonStraightAlpha", SkeletonStraightAlphaShaderAssetName);
        RegisterShader(SkeletonLitShaderPath, "Spine38SkeletonLit", SkeletonLitShaderAssetName);
        RegisterShader(SkeletonDiffuseShaderPath, "Spine38SkeletonDiffuse", SkeletonDiffuseShaderAssetName);
        RegisterShader(SkeletonAdditiveShaderPath, "Spine38SkeletonAdditive", SkeletonAdditiveShaderAssetName);
        RegisterShader(SkeletonMultiplyShaderPath, "Spine38SkeletonMultiply", SkeletonMultiplyShaderAssetName);
        RegisterShader(SkeletonScreenShaderPath, "Spine38SkeletonScreen", SkeletonScreenShaderAssetName);
        RegisterShader(SkeletonTintBlackShaderPath, "Spine38SkeletonTintBlack", SkeletonTintBlackShaderAssetName);
        RegisterShader(SkeletonFillShaderPath, "Spine38SkeletonFill", SkeletonFillShaderAssetName);
        RegisterShader(SkeletonGhostShaderPath, "Spine38SkeletonGhost", SkeletonGhostShaderAssetName);
        RegisterShader(SkeletonUIShaderPath, "Spine38SkeletonUI", SkeletonUIShaderAssetName);
    }

    private static void RegisterShader(string builtInPath, string displayName, string assetName)
    {
        BuiltInAssets.Register(builtInPath, displayName, typeof(Shader),
            () => ParseShader(assetName, $"Assets/Defaults/{displayName}.shader"), "com.xengine.spine38");
    }

    public static Shader LoadSkeletonShader() => (Shader)BuiltInAssets.Get(SkeletonShaderGuid)!;
    public static Shader LoadSkeletonStraightAlphaShader() => (Shader)BuiltInAssets.Get(SkeletonStraightAlphaShaderGuid)!;
    public static Shader LoadSkeletonLitShader() => (Shader)BuiltInAssets.Get(SkeletonLitShaderGuid)!;
    public static Shader LoadSkeletonDiffuseShader() => (Shader)BuiltInAssets.Get(SkeletonDiffuseShaderGuid)!;
    public static Shader LoadSkeletonAdditiveShader() => (Shader)BuiltInAssets.Get(SkeletonAdditiveShaderGuid)!;
    public static Shader LoadSkeletonMultiplyShader() => (Shader)BuiltInAssets.Get(SkeletonMultiplyShaderGuid)!;
    public static Shader LoadSkeletonScreenShader() => (Shader)BuiltInAssets.Get(SkeletonScreenShaderGuid)!;
    public static Shader LoadSkeletonTintBlackShader() => (Shader)BuiltInAssets.Get(SkeletonTintBlackShaderGuid)!;
    public static Shader LoadSkeletonFillShader() => (Shader)BuiltInAssets.Get(SkeletonFillShaderGuid)!;
    public static Shader LoadSkeletonGhostShader() => (Shader)BuiltInAssets.Get(SkeletonGhostShaderGuid)!;
    public static Shader LoadSkeletonUIShader() => (Shader)BuiltInAssets.Get(SkeletonUIShaderGuid)!;

    public static Material ResolveSkeletonMaterial() => s_skeleton ??= new Material(LoadSkeletonShader());
    public static Material ResolveStraightAlphaMaterial() => s_straightAlpha ??= new Material(LoadSkeletonStraightAlphaShader());
    public static Material ResolveLitMaterial() => s_lit ??= new Material(LoadSkeletonLitShader());
    public static Material ResolveDiffuseMaterial() => s_diffuse ??= new Material(LoadSkeletonDiffuseShader());
    public static Material ResolveAdditiveMaterial() => s_additive ??= new Material(LoadSkeletonAdditiveShader());
    public static Material ResolveMultiplyMaterial() => s_multiply ??= new Material(LoadSkeletonMultiplyShader());
    public static Material ResolveScreenMaterial() => s_screen ??= new Material(LoadSkeletonScreenShader());
    public static Material ResolveTintBlackMaterial() => s_tintBlack ??= new Material(LoadSkeletonTintBlackShader());
    public static Material ResolveFillMaterial() => s_fill ??= new Material(LoadSkeletonFillShader());
    public static Material ResolveGhostMaterial() => s_ghost ??= new Material(LoadSkeletonGhostShader());
    public static Material ResolveUIMaterial() => s_ui ??= new Material(LoadSkeletonUIShader());

    public static string ReadShaderSource(string assetName)
    {
        // 1. Embedded manifest resource (csproj builds / tests).
        if (TryReadEmbeddedResource(assetName, out string embedded))
            return embedded;

        // 2. Packaged / workspace filesystem (live shader editing in Editor).
        foreach (string candidate in EnumerateShaderPaths(assetName))
        {
            if (File.Exists(candidate))
                return File.ReadAllText(candidate);
        }

        // 3. Compile-time embedded source table (always available in .asmdef-compiled packaged builds).
        if (SpineShaderSources.TryGet(assetName, out string compiled))
            return compiled;

        throw new FileNotFoundException($"{assetName} was not found in the Spine 3.8 package.");
    }

    private static bool TryReadEmbeddedResource(string assetName, out string source)
    {
        Assembly asm = typeof(SpineShaderLibrary).Assembly;
        string[] names = asm.GetManifestResourceNames();
        for (int i = 0; i < names.Length; i++)
        {
            if (names[i].EndsWith(assetName, StringComparison.OrdinalIgnoreCase))
            {
                using Stream? stream = asm.GetManifestResourceStream(names[i]);
                if (stream != null)
                {
                    using var reader = new StreamReader(stream);
                    source = reader.ReadToEnd();
                    return true;
                }
            }
        }

        source = "";
        return false;
    }

    public static IEnumerable<string> EnumerateShaderPaths(string assetName)
    {
        yield return Path.Combine(
            AppContext.BaseDirectory,
            "Packages", "com.xengine.spine38", "Runtime", "Shaders", assetName);

        string? assemblyDirectory = Path.GetDirectoryName(typeof(SpineShaderLibrary).Assembly.Location);
        if (!string.IsNullOrEmpty(assemblyDirectory))
        {
            yield return Path.Combine(assemblyDirectory, "Shaders", assetName);
            yield return Path.Combine(assemblyDirectory, "Runtime", "Shaders", assetName);
        }

        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory != null)
        {
            string packaged = Path.Combine(
                directory.FullName, "Packages", "com.xengine.spine38", "Runtime", "Shaders", assetName);
            if (File.Exists(Path.Combine(directory.FullName, "XEngine.sln")) || File.Exists(packaged))
                yield return packaged;
            directory = directory.Parent;
        }

        directory = new DirectoryInfo(Environment.CurrentDirectory);
        while (directory != null)
        {
            string packaged = Path.Combine(
                directory.FullName, "Packages", "com.xengine.spine38", "Runtime", "Shaders", assetName);
            yield return packaged;
            if (File.Exists(Path.Combine(directory.FullName, "XEngine.sln")))
                yield break;
            directory = directory.Parent;
        }
    }

    private static Shader ParseShader(string assetName, string parsePath)
    {
        string source = ReadShaderSource(assetName);
        if (!ShaderParser.ParseShader(parsePath, source, ResolveInclude, out Shader? shader) || shader == null)
            throw new InvalidOperationException($"Failed to parse {assetName}.");
        return shader;
    }

    private static string? ResolveInclude(string path)
    {
        try
        {
            return EmbeddedResources.ReadAllText(path);
        }
        catch
        {
            try
            {
                return EmbeddedResources.ReadAllText($"Assets/Defaults/{path}");
            }
            catch
            {
                return null;
            }
        }
    }
}
