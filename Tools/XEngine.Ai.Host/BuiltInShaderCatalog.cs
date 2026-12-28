using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace XEngine.Ai.Host;

/// <summary>
/// Offline deterministic GUID catalog for XEngine built-in assets (shaders, primitive meshes,
/// materials, textures). Mirrors <c>XEngine.Runtime.BuiltInAssets.DeterministicGuid</c> using pure
/// BCL SHA-256 + UUIDv5 bit masking so offline tools can reference built-in assets without loading
/// <c>XEngine.Runtime</c>.
/// </summary>
internal static class BuiltInShaderCatalog
{
    private static readonly string[] KnownShaders =
    [
        "Standard",
        "StandardTransparent",
        "StandardAnisotropic",
        "Unlit",
        "Sprite",
        "SpriteMask",
        "SpriteDiffuse",
        "SpriteAdditive",
        "SpriteSoftAdditive",
        "SpriteMultiply",
        "SpritePMA",
        "SpriteDivide",
        "SpriteRefract2D",
        "SpriteLit",
        "Light2D",
        "Shadow2D",
        "Line",
        "Invalid",
        "UI",
        "DefaultUI",
        "DefaultUIWorld",
        "DefaultText",
        "DefaultTextWorld",
        "DefaultTextMesh",
        "UIAdditive",
        "UIGrayscale",
        "UIPMA",
        "Gizmos",
        "Blit",
        "Particle",
        "Refraction",
        "ProceduralSkybox",
        "GradientSkybox",
        "CubemapSkybox",
        "ScreenSpaceDecal",
        "ScreenSpaceShadows",
        "DeferredLighting",
        "VolumetricFog",
        "Tonemapper",
        "Bloom",
        "UberPost",
    ];

    private static readonly string[] KnownModels = ["Cube", "Sphere", "Cylinder", "Plane", "SkyDome"];
    private static readonly string[] KnownMaterials = ["Standard", "Particle"];
    private static readonly string[] KnownTextures = ["White", "Gray18", "Normal", "Surface", "Emission", "Grid", "Noise", "UIPanel"];
    private static readonly string[] KnownFonts = ["Default"];

    private static readonly Dictionary<string, Guid> ShaderNameToGuid = BuildShaderMap();
    private static readonly Dictionary<Guid, string> AllBuiltInGuidToLabel = BuildReverseMap();

    /// <summary>Exact offline equivalent of <c>XEngine.Runtime.BuiltInAssets.DeterministicGuid</c>.</summary>
    public static Guid DeterministicGuid(string builtInPath)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(builtInPath));
        hash[6] = (byte)((hash[6] & 0x0F) | 0x50);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        return new Guid(hash.AsSpan(0, 16));
    }

    public static Guid GuidForShader(string enumName) => DeterministicGuid($"$Default:Shader/{enumName}");
    public static Guid GuidForModelMesh(string enumName) => DeterministicGuid($"$Default:Model/{enumName}/Mesh/0");
    public static Guid GuidForMaterial(string enumName) => DeterministicGuid($"$Default:Material/{enumName}");
    public static Guid GuidForTexture(string enumName) => DeterministicGuid($"$Default:Texture/{enumName}");
    public static Guid GuidForFont(string enumName) => DeterministicGuid($"$Default:Font/{enumName}");

    /// <summary>
    /// Resolves a shader specifier (e.g. <c>"Default/Standard"</c>, <c>"Standard"</c>, a raw GUID,
    /// or a project-relative <c>.shader</c> path whose <c>.meta</c> carries a GUID) into a GUID.
    /// </summary>
    public static bool TryResolveShaderGuid(string spec, string? projectRoot, out Guid guid, out string label)
    {
        guid = Guid.Empty;
        label = string.Empty;
        if (string.IsNullOrWhiteSpace(spec)) return false;

        string trimmed = spec.Trim();
        if (Guid.TryParse(trimmed, out Guid parsed))
        {
            guid = parsed;
            label = AllBuiltInGuidToLabel.TryGetValue(parsed, out string? known) ? known : trimmed;
            return true;
        }

        string shortName = trimmed.StartsWith("Default/", StringComparison.OrdinalIgnoreCase)
            ? trimmed["Default/".Length..]
            : trimmed;
        if (ShaderNameToGuid.TryGetValue(shortName, out Guid builtIn))
        {
            guid = builtIn;
            label = $"Default/{shortName}";
            return true;
        }

        if (projectRoot is not null)
        {
            string rel = trimmed.Replace('\\', '/').TrimStart('/');
            string abs = Path.IsPathRooted(trimmed)
                ? trimmed
                : Path.Combine(projectRoot, rel.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) ? rel : Path.Combine("Assets", rel));
            string metaPath = abs + ".meta";
            if (File.Exists(metaPath))
            {
                try
                {
                    var meta = XEngine.Echo.EchoObject.ReadFromString(File.ReadAllText(metaPath));
                    if (meta.TryGet("guid", out var g) && g!.TagType == XEngine.Echo.EchoType.String && Guid.TryParse(g.StringValue, out Guid assetGuid))
                    {
                        guid = assetGuid;
                        label = rel;
                        return true;
                    }
                }
                catch { /* fall through */ }
            }
        }

        return false;
    }

    public static bool IsKnownBuiltIn(Guid guid) => AllBuiltInGuidToLabel.ContainsKey(guid);

    public static bool TryGetBuiltInLabel(Guid guid, out string? label) =>
        AllBuiltInGuidToLabel.TryGetValue(guid, out label);

    public static IReadOnlyCollection<string> KnownShaderNames => ShaderNameToGuid.Keys;

    private static Dictionary<string, Guid> BuildShaderMap()
    {
        var map = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (string s in KnownShaders)
            map[s] = GuidForShader(s);
        return map;
    }

    private static Dictionary<Guid, string> BuildReverseMap()
    {
        var map = new Dictionary<Guid, string>();
        foreach (string s in KnownShaders) map[GuidForShader(s)] = $"$Default:Shader/{s}";
        foreach (string m in KnownModels)
        {
            map[GuidForModelMesh(m)] = $"$Default:Model/{m}/Mesh/0";
            map[DeterministicGuid($"$Default:Mesh/{m}")] = $"$Default:Mesh/{m}";
        }
        foreach (string m in KnownMaterials) map[GuidForMaterial(m)] = $"$Default:Material/{m}";
        foreach (string t in KnownTextures) map[GuidForTexture(t)] = $"$Default:Texture/{t}";
        foreach (string f in KnownFonts) map[GuidForFont(f)] = $"$Default:Font/{f}";
        map[DeterministicGuid("$Default:Sprite/UIPanel")] = "$Default:Sprite/UIPanel";
        return map;
    }
}
