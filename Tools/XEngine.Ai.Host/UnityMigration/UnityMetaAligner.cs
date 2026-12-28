using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using XEngine.Echo;
using XEngine.UnityImporter.Editor;

namespace XEngine.Ai.Host.UnityMigration;

/// <summary>Per-clip loop and animation-event metadata extracted from a Unity FBX <c>.meta</c>.</summary>
public sealed class UnityClipEventEntry
{
    public float Time { get; set; }
    public string Function { get; set; } = string.Empty;
    public float FloatParam { get; set; }
    public int IntParam { get; set; }
    public string Data { get; set; } = string.Empty;
}

public sealed class UnityClipMetaEntry
{
    public bool Loop { get; set; }
    public float FirstFrame { get; set; }
    public float LastFrame { get; set; }
    public List<UnityClipEventEntry> Events { get; set; } = new();
}

/// <summary>
/// Pure-BCL offline alignment of Unity <c>TextureImporter</c> and <c>ModelImporter</c> <c>.meta</c>
/// settings to XEngine Echo <c>.meta</c> settings compounds (zero <c>XEngine.Runtime</c> dependency).
/// </summary>
internal static class UnityMetaAligner
{
    // Mirrors XEngine.Runtime.Resources TextureMin/TextureMag/TextureWrap/TextureAlphaSource enum values.
    private const int TextureMagNearest = 0;
    private const int TextureMagLinear = 1;
    private const int TextureMinNearest = 0;
    private const int TextureMinLinear = 1;
    private const int TextureMinNearestMipmapNearest = 2;
    private const int TextureMinLinearMipmapNearest = 3;
    private const int TextureMinLinearMipmapLinear = 5;
    private const int TextureWrapRepeat = 0;
    private const int TextureWrapClampToEdge = 1;
    private const int TextureWrapMirroredRepeat = 2;

    /// <summary>Aligns TextureImporter settings including TextureImportType, sRGB, mipmaps, filter,
    /// wrap, alpha source, maxSize, and 2D Sprite slice definitions.</summary>
    public static EchoObject? AlignTextureSettings(string unityMetaPath, List<string> warnings, out int spriteCount)
    {
        spriteCount = 0;
        if (!File.Exists(unityMetaPath)) return null;
        try
        {
            UnityYamlNode root = UnityYaml.ParsePlainFile(unityMetaPath);
            UnityYamlNode? imp = root["TextureImporter"];
            if (imp?.Map is null) return null;

            int textureType = (int)imp.LongOf("textureType", 0);
            int textureShape = (int)imp.LongOf("textureShape", 1); // Unity: 1=2D, 2=Cube -> XEngine: 0=2D, 1=Cube
            int engineShape = textureShape == 2 ? 1 : 0;

            UnityYamlNode? mipmaps = imp["mipmaps"];
            UnityYamlNode? texSettings = imp["textureSettings"];
            bool srgb = mipmaps?.ScalarOf("sRGBTexture") != "0";
            if (textureType is 1 or 10 or 11 or 12) srgb = false; // NormalMap / SingleChannel / Shadowmask are linear

            bool generateMipmaps = mipmaps?.ScalarOf("enableMipMap") == "1";
            if (textureType == 8 && mipmaps?.ScalarOf("enableMipMap") is null) generateMipmaps = false;

            long filterMode = texSettings?.LongOf("filterMode") ?? 1; // 0=Point 1=Bilinear 2=Trilinear
            long wrapU = texSettings?.LongOf("wrapU") ?? (textureType == 8 ? 1 : 0);

            int mag = filterMode == 0 ? TextureMagNearest : TextureMagLinear;
            int min = !generateMipmaps
                ? (filterMode == 0 ? TextureMinNearest : TextureMinLinear)
                : filterMode switch
                {
                    0 => TextureMinNearestMipmapNearest,
                    2 => TextureMinLinearMipmapLinear,
                    _ => TextureMinLinearMipmapNearest,
                };
            int wrap = wrapU switch
            {
                1 or 3 => TextureWrapClampToEdge,
                2 => TextureWrapMirroredRepeat,
                _ => TextureWrapRepeat,
            };

            int alphaSource = ReadAlphaSource(imp);
            int maxSize = ReadMaxTextureSize(imp);

            EchoObject settings = EchoObject.NewCompound();
            settings["textureType"] = new EchoObject(textureType);
            settings["textureShape"] = new EchoObject(engineShape);
            settings["sRGB"] = new EchoObject(srgb);
            settings["generateMipmaps"] = new EchoObject(generateMipmaps);
            settings["minFilter"] = new EchoObject(min);
            settings["magFilter"] = new EchoObject(mag);
            settings["wrapMode"] = new EchoObject(wrap);
            settings["alphaSource"] = new EchoObject(alphaSource);
            if (maxSize > 0) settings["maxSize"] = new EchoObject(maxSize);

            if (textureType == 8) // Sprite
            {
                int spriteMode = (int)imp.LongOf("spriteMode", 1);
                float ppu = imp.FloatOf("spritePixelsToUnits", 100f);
                if (ppu <= 0f) ppu = 100f;
                settings["spriteMode"] = new EchoObject(spriteMode);
                settings["pixelsPerUnit"] = new EchoObject(ppu);

                List<UnityYamlNode>? sprites = imp["spriteSheet"]?["sprites"]?.List;
                if (sprites is { Count: > 0 })
                {
                    EchoObject spriteList = EchoObject.NewList();
                    foreach (UnityYamlNode sp in sprites)
                    {
                        string? name = sp.ScalarOf("name");
                        if (string.IsNullOrWhiteSpace(name)) continue;
                        UnityYamlNode? rect = sp["rect"];
                        UnityYamlNode? pivot = sp["pivot"];
                        UnityYamlNode? border = sp["border"];

                        EchoObject entry = EchoObject.NewCompound();
                        entry["name"] = new EchoObject(name);
                        entry["x"] = new EchoObject(rect?.FloatOf("x", 0f) ?? 0f);
                        entry["y"] = new EchoObject(rect?.FloatOf("y", 0f) ?? 0f);
                        entry["width"] = new EchoObject(rect?.FloatOf("width", 0f) ?? 0f);
                        entry["height"] = new EchoObject(rect?.FloatOf("height", 0f) ?? 0f);
                        entry["pivotX"] = new EchoObject(pivot?.FloatOf("x", 0.5f) ?? 0.5f);
                        entry["pivotY"] = new EchoObject(pivot?.FloatOf("y", 0.5f) ?? 0.5f);
                        entry["borderL"] = new EchoObject(border?.FloatOf("x", 0f) ?? 0f);
                        entry["borderB"] = new EchoObject(border?.FloatOf("y", 0f) ?? 0f);
                        entry["borderR"] = new EchoObject(border?.FloatOf("z", 0f) ?? 0f);
                        entry["borderT"] = new EchoObject(border?.FloatOf("w", 0f) ?? 0f);
                        spriteList.ListAdd(entry);
                        spriteCount++;
                    }
                    if (spriteCount > 0)
                        settings["sprites"] = spriteList;
                }
            }

            return settings;
        }
        catch (Exception ex)
        {
            warnings.Add($"Failed to align texture settings from '{unityMetaPath}': {ex.Message}");
            return null;
        }
    }

    /// <summary>Aligns ModelImporter settings (<c>unitScale</c>, <c>animationType</c>, <c>importAnimation</c>)
    /// and extracts <c>clipAnimations</c> loop flags and baked animation events.</summary>
    public static EchoObject? AlignModelSettings(
        string unityMetaPath,
        out Dictionary<string, UnityClipMetaEntry>? clipMeta)
    {
        clipMeta = null;
        if (!File.Exists(unityMetaPath)) return null;
        try
        {
            UnityYamlNode root = UnityYaml.ParsePlainFile(unityMetaPath);
            UnityYamlNode? imp = root["ModelImporter"];
            if (imp?.Map is null) return null;

            float scale = imp["meshes"]?.FloatOf("globalScale", 1f)
                ?? imp.FloatOf("globalScale", 1f);
            if (scale <= 0f) scale = 1f;

            bool importAnim = (imp["animations"]?.ScalarOf("importAnimation")
                ?? imp.ScalarOf("importAnimation") ?? "1") != "0";

            // Unity animationType: 0=None, 1=Legacy, 2=Generic, 3=Humanoid -> XEngine: 0=None/Generic, 2=Humanoid.
            int unityAnimType = (int)(imp["animations"]?.LongOf("animationType", 2) ?? imp.LongOf("animationType", 2));
            int engineAnimType = unityAnimType == 3 ? 2 : (unityAnimType == 0 ? 0 : 1);

            EchoObject settings = EchoObject.NewCompound();
            settings["unitScale"] = new EchoObject(scale);
            settings["animationType"] = new EchoObject(engineAnimType);
            settings["importAnimation"] = new EchoObject(importAnim);
            settings["avatarDefinition"] = new EchoObject(unityAnimType == 3 ? 0 : 2);
            XEngine.Runtime.AssetImporting.ModelMeshOptimizationPolicy.Write(settings, -1);

            // Clip animations (nested under animations: in newer Unity, or direct on ModelImporter).
            List<UnityYamlNode>? clipList = imp["clipAnimations"]?.List
                ?? imp["animations"]?["clipAnimations"]?.List;
            if (clipList is { Count: > 0 })
            {
                var clips = new Dictionary<string, UnityClipMetaEntry>(StringComparer.OrdinalIgnoreCase);
                foreach (UnityYamlNode clipNode in clipList)
                {
                    string? name = clipNode.ScalarOf("name");
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    var meta = new UnityClipMetaEntry
                    {
                        Loop = clipNode.ScalarOf("loopTime") == "1",
                        FirstFrame = clipNode.FloatOf("firstFrame", 0f),
                        LastFrame = clipNode.FloatOf("lastFrame", 0f),
                    };
                    foreach (UnityYamlNode ev in clipNode["events"]?.List ?? new List<UnityYamlNode>())
                    {
                        meta.Events.Add(new UnityClipEventEntry
                        {
                            Time = ev.FloatOf("time"),
                            Function = ev.ScalarOf("functionName") ?? "",
                            FloatParam = ev.FloatOf("floatParameter"),
                            IntParam = (int)ev.LongOf("intParameter"),
                            Data = ev.ScalarOf("data") ?? "",
                        });
                    }
                    clips[name] = meta;
                }
                if (clips.Count > 0) clipMeta = clips;
            }

            return settings;
        }
        catch
        {
            return null;
        }
    }

    private static int ReadAlphaSource(UnityYamlNode imp)
    {
        if (int.TryParse(imp.ScalarOf("alphaSource"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int cur)
            && cur is 0 or 1 or 2)
            return cur;
        if (int.TryParse(imp.ScalarOf("alphaUsage"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int legacy)
            && legacy is 0 or 1 or 2)
            return legacy;
        string? gray = imp.ScalarOf("grayScaleToAlpha") ?? imp.ScalarOf("grayscaleToAlpha");
        if (gray is "1" || string.Equals(gray, "true", StringComparison.OrdinalIgnoreCase))
            return 2;
        return 1; // FromInput
    }

    private static int ReadMaxTextureSize(UnityYamlNode imp)
    {
        foreach (UnityYamlNode plat in imp["platformSettings"]?.List ?? new List<UnityYamlNode>())
        {
            if (string.Equals(plat.ScalarOf("buildTarget"), "DefaultTexturePlatform", StringComparison.OrdinalIgnoreCase))
            {
                int sz = (int)plat.LongOf("maxTextureSize", 0);
                if (sz > 0) return sz;
            }
        }
        return (int)imp.LongOf("maxTextureSize", 0);
    }
}
