// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;

using XEngine.Runtime;
using XEngine.Runtime.AssetImporting;
using XEngine.Runtime.Resources;

namespace FairyGUI;

/// <summary>Registers and loads FairyGUI's four dual-backend shaders (<c>Image</c>, <c>Text</c>,
/// <c>BMFont</c>, <c>BlurFilter</c>) through <see cref="BuiltInAssets"/>.</summary>
public static class FairyShaderLibrary
{
    public const string ImageShaderAssetName = "Image.shader";
    public const string TextShaderAssetName = "Text.shader";
    public const string BMFontShaderAssetName = "BMFont.shader";
    public const string BlurFilterShaderAssetName = "BlurFilter.shader";

    public const string ImageShaderPath = "$Default:Shader/FairyImage";
    public const string TextShaderPath = "$Default:Shader/FairyText";
    public const string BMFontShaderPath = "$Default:Shader/FairyBMFont";
    public const string BlurFilterShaderPath = "$Default:Shader/FairyBlurFilter";

    public static Guid ImageShaderGuid { get; } = BuiltInAssets.DeterministicGuid(ImageShaderPath);
    public static Guid TextShaderGuid { get; } = BuiltInAssets.DeterministicGuid(TextShaderPath);
    public static Guid BMFontShaderGuid { get; } = BuiltInAssets.DeterministicGuid(BMFontShaderPath);
    public static Guid BlurFilterShaderGuid { get; } = BuiltInAssets.DeterministicGuid(BlurFilterShaderPath);

    [ModuleInitializer]
    [OnAssemblyLoad(Order = -900)]
    internal static void Register()
    {
        BuiltInAssets.Register(ImageShaderPath, "FairyImage", typeof(Shader),
            () => ParseShader(ImageShaderAssetName, "Assets/Defaults/FairyImage.shader"), FairyGUIRuntime.PackageName);
        BuiltInAssets.Register(TextShaderPath, "FairyText", typeof(Shader),
            () => ParseShader(TextShaderAssetName, "Assets/Defaults/FairyText.shader"), FairyGUIRuntime.PackageName);
        BuiltInAssets.Register(BMFontShaderPath, "FairyBMFont", typeof(Shader),
            () => ParseShader(BMFontShaderAssetName, "Assets/Defaults/FairyBMFont.shader"), FairyGUIRuntime.PackageName);
        BuiltInAssets.Register(BlurFilterShaderPath, "FairyBlurFilter", typeof(Shader),
            () => ParseShader(BlurFilterShaderAssetName, "Assets/Defaults/FairyBlurFilter.shader"), FairyGUIRuntime.PackageName);
    }

    public static Shader LoadImageShader() => (Shader)BuiltInAssets.Get(ImageShaderGuid)!;
    public static Shader LoadTextShader() => (Shader)BuiltInAssets.Get(TextShaderGuid)!;
    public static Shader LoadBMFontShader() => (Shader)BuiltInAssets.Get(BMFontShaderGuid)!;
    public static Shader LoadBlurFilterShader() => (Shader)BuiltInAssets.Get(BlurFilterShaderGuid)!;

    public static string ReadShaderSource(string assetName)
    {
        foreach (string candidate in EnumerateShaderPaths(assetName))
        {
            if (File.Exists(candidate))
                return File.ReadAllText(candidate);
        }

        throw new FileNotFoundException($"{assetName} was not found in the FairyGUI package.");
    }

    public static IEnumerable<string> EnumerateShaderPaths(string assetName)
    {
        yield return Path.Combine(
            AppContext.BaseDirectory,
            "Packages", FairyGUIRuntime.PackageName, "Runtime", "Shaders", assetName);

        string? assemblyDirectory = Path.GetDirectoryName(typeof(FairyShaderLibrary).Assembly.Location);
        if (!string.IsNullOrEmpty(assemblyDirectory))
        {
            yield return Path.Combine(assemblyDirectory, "Shaders", assetName);
            yield return Path.Combine(assemblyDirectory, "Runtime", "Shaders", assetName);
        }

        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory != null)
        {
            string packaged = Path.Combine(
                directory.FullName, "Packages", FairyGUIRuntime.PackageName, "Runtime", "Shaders", assetName);
            if (File.Exists(Path.Combine(directory.FullName, "XEngine.sln")) || File.Exists(packaged))
                yield return packaged;
            directory = directory.Parent;
        }

        directory = new DirectoryInfo(Environment.CurrentDirectory);
        while (directory != null)
        {
            string packaged = Path.Combine(
                directory.FullName, "Packages", FairyGUIRuntime.PackageName, "Runtime", "Shaders", assetName);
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
