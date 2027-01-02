// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

using ImageMagick;

using XEngine.Echo;
using XEngine.Editor.AssetBundles.PlatformVariants;
using XEngine.Editor.Projects;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Editor.Importers;

/// <summary>Unity's <c>TextureImporterType</c> values: what a texture is for, and so which rows its
/// Inspector shows and which defaults it takes.</summary>
public enum TextureImportType
{
    /// <summary>A colour texture: sRGB, alpha from the input, mipmaps.</summary>
    Default = 0,
    /// <summary>A tangent-space normal map: linear by default, with mipmaps. Its alpha is whatever the
    /// alpha source says, so a map with roughness in alpha keeps it.</summary>
    NormalMap = 1,
    /// <summary>A sprite: taken without mipmaps and clamped by default, with a Sprite sub-asset (see
    /// the sprite settings).</summary>
    Sprite = 8,
    /// <summary>A cursor image: like a sprite's defaults, without a Sprite sub-asset.</summary>
    Cursor = 7,
    /// <summary>A baked lightmap: clamped, without an alpha channel.</summary>
    Lightmap = 6,
    /// <summary>A baked directional lightmap: linear, clamped.</summary>
    DirectionalLightmap = 12,
    /// <summary>A baked shadowmask: linear, clamped, without an alpha channel.</summary>
    Shadowmask = 11,
    /// <summary>A one-component texture: linear by default.</summary>
    SingleChannel = 10,
}

/// <summary>Unity's <c>TextureImporterShape</c>: whether the imported asset is a 2D texture or a 6-face Cubemap.</summary>
public enum TextureShape
{
    Texture2D = 0,
    Cube = 1,
}

/// <summary>Unity's <c>TextureImporterNPOTScale</c>: how an image whose sides are not powers of two is
/// scaled on import.</summary>
public enum TextureNPOTScale
{
    None = 0,
    ToNearest = 1,
    ToLarger = 2,
    ToSmaller = 3,
}

[ImporterFor(".png", ".jpg", ".jpeg", ".bmp", ".tga", ".psd", ".hdr", ".dds", ".exr")]
public class TextureImporter : AssetImporter
{
    public override int Version => 11; // Persistent sprite slice ids, including legacy source keys.

    // ---- Strongly-typed importer properties for AssetPostprocessor & scripting ----

    public TextureImportType TextureType
    {
        get => ResolveImportType(MetaSettings);
        set => SetIntSetting("textureType", (int)value);
    }

    public TextureShape TextureShape
    {
        get => ResolveTextureShape(MetaSettings);
        set => SetIntSetting("textureShape", (int)value);
    }

    public int MaxTextureSize
    {
        get => ResolveMaxSize(MetaSettings);
        set => SetIntSetting("maxTextureSize", Math.Clamp(value, 32, UnlimitedSize));
    }

    public TextureNPOTScale NpotScale
    {
        get => TryGetInt(MetaSettings, "npotScale", out int v) && Enum.IsDefined(typeof(TextureNPOTScale), v)
            ? (TextureNPOTScale)v : TextureNPOTScale.None;
        set => SetIntSetting("npotScale", (int)value);
    }

    public TextureAlphaSource AlphaSource
    {
        get => ResolveAlphaSource(MetaSettings);
        set => SetIntSetting("alphaSource", (int)value);
    }

    public bool AlphaIsTransparency
    {
        get => GetBoolSetting("alphaIsTransparency", false);
        set => SetBoolSetting("alphaIsTransparency", value);
    }

    public bool MipmapEnabled
    {
        get => GetBoolSetting("generateMipmaps", true);
        set => SetBoolSetting("generateMipmaps", value);
    }

    public bool SRGBTexture
    {
        get => GetBoolSetting("sRGB", true);
        set => SetBoolSetting("sRGB", value);
    }

    public bool SrgbSampling
    {
        get => ResolveSrgbSampling(MetaSettings);
        set => SetBoolSetting("sRGBSampling", value);
    }

    public TextureMin MinFilter
    {
        get => TryGetInt(MetaSettings, "minFilter", out int v) ? (TextureMin)v : TextureMin.LinearMipmapLinear;
        set => SetIntSetting("minFilter", (int)value);
    }

    public TextureMag MagFilter
    {
        get => TryGetInt(MetaSettings, "magFilter", out int v) ? (TextureMag)v : TextureMag.Linear;
        set => SetIntSetting("magFilter", (int)value);
    }

    public TextureWrap WrapMode
    {
        get => TryGetInt(MetaSettings, "wrapMode", out int v) ? (TextureWrap)v : TextureWrap.Repeat;
        set => SetIntSetting("wrapMode", (int)value);
    }

    public int AnisoLevel
    {
        get => ResolveAnisoLevel(MetaSettings);
        set => SetIntSetting("anisoLevel", Math.Clamp(value, 1, 16));
    }

    public float MipMapBias
    {
        get => ResolveMipBias(MetaSettings);
        set => SetFloatSetting("mipBias", value);
    }

    public int CubemapFaceSize
    {
        get => (int)ResolveCubemapFaceSize(MetaSettings);
        set => SetIntSetting("cubemapFaceSize", Math.Clamp(value, 16, 2048));
    }

    public SpriteMode SpriteImportMode
    {
        get => TextureSpriteMeta.ReadFrom(MetaSettings).Mode;
        set
        {
            var settings = EnsureSettings();
            var sprite = TextureSpriteMeta.ReadFrom(settings);
            sprite.Mode = value;
            TextureSpriteMeta.WriteInto(settings, sprite);
        }
    }

    public float SpritePixelsPerUnit
    {
        get => TextureSpriteMeta.ReadFrom(MetaSettings).PixelsPerUnit;
        set
        {
            var settings = EnsureSettings();
            var sprite = TextureSpriteMeta.ReadFrom(settings);
            sprite.PixelsPerUnit = MathF.Max(0.01f, value);
            TextureSpriteMeta.WriteInto(settings, sprite);
        }
    }

    /// <summary>What a texture with no max size of its own may be. Textures imported before the setting
    /// existed had no limit, and keep having none.</summary>
    public const int UnlimitedSize = 16384;

    /// <summary>Unity's default for a texture imported from now on.</summary>
    public const int DefaultMaxSize = 2048;

    /// <summary>How far Alpha Is Transparency spreads the colour, in texel steps of the uploaded image:
    /// each mip level averages a neighbourhood twice as wide, so this covers the chain down to a
    /// sixteenth of the image. Scaling to the max size needs none of it on its own: ImageMagick scales
    /// with the alpha multiplied in, which keeps the colour of the edge.</summary>
    internal const int AlphaIsTransparencyPasses = 16;

    /// <summary>
    /// The texture's type as it is stored. A meta written before types existed has none: a texture that
    /// was given a sprite mode then is a sprite, any other one a default texture. A stored type is what it
    /// says. A default texture keeps the sprite mode it once had (choosing another type does not clear it,
    /// as in Unity) and makes no sprites.
    /// </summary>
    public static TextureImportType ResolveImportType(EchoObject? settings)
    {
        if (TryGetInt(settings, "textureType", out int type) && Enum.IsDefined(typeof(TextureImportType), type))
            return (TextureImportType)type;
        return TextureSpriteMeta.ReadFrom(settings).Mode != SpriteMode.None ? TextureImportType.Sprite : TextureImportType.Default;
    }

    /// <summary>The longest side a texture may have after import.</summary>
    public static int ResolveMaxSize(EchoObject? settings)
        => TryGetInt(settings, "maxTextureSize", out int size) && size > 0 ? size : UnlimitedSize;

    /// <summary>
    /// Resolves the current alpha policy while accepting both the engine's current setting and
    /// legacy Unity/Hovl names. The current key is authoritative whenever it is present; this
    /// keeps an explicit <c>FromInput</c> selection from being overridden by stale legacy keys.
    /// Missing current settings fall back to the legacy names and finally to <c>FromInput</c>.
    /// </summary>
    public static TextureAlphaSource ResolveAlphaSource(EchoObject? settings)
    {
        if (settings == null || settings.TagType != EchoType.Compound)
            return TextureAlphaSource.FromInput;

        bool hasCurrent = TryGetInt(settings, "alphaSource", out int current);
        bool hasLegacy = TryGetInt(settings, "alphaUsage", out int legacy);

        if (hasCurrent && IsValidAlphaSource(current))
            return (TextureAlphaSource)current;

        if (hasLegacy && IsValidAlphaSource(legacy))
            return (TextureAlphaSource)legacy;

        if (IsTrue(settings, "grayScaleToAlpha") || IsTrue(settings, "grayscaleToAlpha"))
            return TextureAlphaSource.FromGrayScale;

        return TextureAlphaSource.FromInput;
    }

    /// <summary>Whether the asset imports as a 2D texture (default) or a 6-face Cubemap.</summary>
    public static TextureShape ResolveTextureShape(EchoObject? settings)
        => TryGetInt(settings, "textureShape", out int shape) && Enum.IsDefined(typeof(TextureShape), shape)
            ? (TextureShape)shape : TextureShape.Texture2D;

    /// <summary>Cubemap face resolution (power of two clamped to [16, 2048], default 256).</summary>
    public static uint ResolveCubemapFaceSize(EchoObject? settings)
    {
        int raw = TryGetInt(settings, "cubemapFaceSize", out int sz) && sz > 0 ? sz : 256;
        return FitPowerOfTwo((uint)Math.Clamp(raw, 16, 2048), TextureNPOTScale.ToNearest);
    }

    public static CubemapSourceLayout ResolveCubemapLayout(EchoObject? settings)
        => TryGetInt(settings, "cubemapMapping", out int layout) && Enum.IsDefined(typeof(CubemapSourceLayout), layout)
            ? (CubemapSourceLayout)layout : CubemapSourceLayout.Auto;

    public static CubemapConvolutionMode ResolveCubemapConvolution(EchoObject? settings)
        => TryGetInt(settings, "cubemapConvolution", out int mode) && Enum.IsDefined(typeof(CubemapConvolutionMode), mode)
            ? (CubemapConvolutionMode)mode : CubemapConvolutionMode.Specular;

    public static float ResolveCubemapHdrMultiplier(EchoObject? settings)
        => TryGetFloat(settings, "cubemapHdrDecodeMultiplier", out float val) && float.IsFinite(val) && val >= 0f ? val : 1f;

    public static float ResolveCubemapRotationY(EchoObject? settings)
        => TryGetFloat(settings, "cubemapRotationY", out float val) && float.IsFinite(val) ? val : 0f;

    /// <summary>Returns whether hardware sRGB texture sampling (<c>Color4bSrgb</c>) is enabled for this texture.</summary>
    public static bool ResolveSrgbSampling(EchoObject? settings)
    {
        bool srgb = settings?.TryGet("sRGB", out var srgbTag) != true || srgbTag.BoolValue;
        return srgb && settings?.TryGet("sRGBSampling", out var samplingTag) == true && samplingTag.BoolValue;
    }

    /// <summary>
    /// Applies the Unity-parity linear-workflow texture sampling preset to <paramref name="settings"/>:
    /// sets <c>sRGBSampling</c> to match whether <paramref name="settings"/> is an sRGB color texture
    /// (true for Default/Sprite/Cursor/Lightmap color textures, false for NormalMap/Shadowmask/SingleChannel/linear data).
    /// </summary>
    public static void ApplyUnityLinearSrgbPreset(EchoObject settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        bool srgb = settings.TryGet("sRGB", out var srgbTag) != true || srgbTag.BoolValue;
        settings["sRGBSampling"] = new EchoObject(srgb);
    }

    public override bool Import(ImportContext ctx)
    {
        if (ResolveTextureShape(ctx.Settings) == TextureShape.Cube)
            return ImportCubemap(ctx);

        // Settings are guaranteed to have defaults merged by EditorAssetDatabase.RunImport
        bool generateMipmaps = ctx.Settings?.TryGet("generateMipmaps", out var mipTag) == true && mipTag.BoolValue;
        // The colour space and the alpha policy are settings, as in Unity: choosing a texture type sets
        // them (TextureImportDefaults), importing does not. A normal map therefore keeps the alpha its
        // Alpha Source asks for, which is how a map with smoothness in alpha is imported.
        bool srgb = ctx.Settings?.TryGet("sRGB", out var srgbTag) != true || srgbTag.BoolValue;
        bool srgbSampling = ResolveSrgbSampling(ctx.Settings);
        TextureAlphaSource alphaSource = ResolveAlphaSource(ctx.Settings);

        // Load texture WITHOUT mipmaps first we'll generate them after applying settings
#if !XENGINE_MOBILE
        Texture2D texture;
        if (NeedsPixelPasses(ctx.Settings, alphaSource))
        {
            bool preserveHdr = Path.GetExtension(ctx.AbsolutePath).Equals(".exr", StringComparison.OrdinalIgnoreCase)
                || Path.GetExtension(ctx.AbsolutePath).Equals(".hdr", StringComparison.OrdinalIgnoreCase);
            using var image = new MagickImage(ctx.AbsolutePath);
            ApplyPixelSettings(image, ctx.Settings, alphaSource, preserveHdr);
            texture = MagickTextureLoader.FromImage(image, false, srgbSampling, TextureAlphaSource.FromInput, preserveHdr);
        }
        else
        {
            texture = MagickTextureLoader.FromFile(ctx.AbsolutePath, false, srgbSampling, alphaSource);
        }
#else
        var texture = Texture2D.FromFile(ctx.AbsolutePath, false, srgbSampling, alphaSource);
#endif
        texture.Name = Path.GetFileNameWithoutExtension(ctx.AbsolutePath);

        // Read filter/wrap settings (defaults merged by RunImport)
        var minFilter = ctx.Settings?.TryGet("minFilter", out var minTag2) == true
            ? (TextureMin)minTag2.IntValue : (generateMipmaps ? TextureMin.LinearMipmapLinear : TextureMin.Linear);
        var magFilter = ctx.Settings?.TryGet("magFilter", out var magTag) == true
            ? (TextureMag)magTag.IntValue : TextureMag.Linear;
        var wrapMode = ctx.Settings?.TryGet("wrapMode", out var wrapTag) == true
            ? (TextureWrap)wrapTag.IntValue : TextureWrap.Repeat;

        // Authored color space (aligned with Unity's sRGBTexture): recorded on the texture so
        // shaders can decide whether a slot needs gamma→linear decoding on sample.
        texture.Srgb = srgb;

        // Generate mipmaps if requested (must happen before setting mipmap filters)
        if (generateMipmaps)
            texture.GenerateMipmaps();

        // Downgrade mipmap filters if no mipmaps
        if (!generateMipmaps)
        {
            minFilter = minFilter switch
            {
                TextureMin.NearestMipmapNearest or TextureMin.NearestMipmapLinear => TextureMin.Nearest,
                TextureMin.LinearMipmapNearest or TextureMin.LinearMipmapLinear => TextureMin.Linear,
                _ => minFilter
            };
        }

        texture.SetTextureFilters(minFilter, magFilter);
        texture.SetWrapModes(wrapMode, wrapMode);
        if (ctx.Settings is { } samplerSettings)
        {
            texture.SetTextureSamplerParameters(ResolveMipBias(samplerSettings), ResolveAnisoLevel(samplerSettings));
        }

        ctx.SetMainAsset(texture);

        // Sprite sub-assets: the texture's sprite config lives in settings["sprite"] (edited in the Sprite Editor).
        SpriteImportSettings spriteSettings = TextureSpriteMeta.ReadFrom(ctx.Settings);
        if (ResolveImportType(ctx.Settings) == TextureImportType.Sprite && spriteSettings.Mode != SpriteMode.None)
        {
            foreach (var kv in spriteSettings.SecondaryTextures)
                if (!kv.Value.IsExplicitNull) ctx.AddDependency(kv.Value.AssetID);

            int index = 0;
            foreach (var (name, sprite) in SpriteBuilder.Build(texture, spriteSettings))
            {
                // Old implicit single-sprite textures had no slice record. Their display name was the source key.
                string id = spriteSettings.Slices.Count == 0 ? spriteSettings.SingleSpriteId : spriteSettings.Slices[index].SpriteId;
                sprite.Name = ""; // Let ImportContext disambiguate duplicate display names independently of identity.
                ctx.AddSubAsset(string.IsNullOrWhiteSpace(id) ? name : id, name, sprite);
                index++;
            }
        }

        return true;
    }

    /// <summary>
    /// Native Cubemap importer: loads equirectangular HDR/EXR/LDR panoramas, 6-face Cross/Strip
    /// sheets, or 6-face multi-image DDS cubemaps and outputs a GGX-prefiltered mipmapped <see cref="Cubemap"/>.
    /// </summary>
    private static bool ImportCubemap(ImportContext ctx)
    {
        bool generateMipmaps = ctx.Settings?.TryGet("generateMipmaps", out var mipTag) != true || mipTag.BoolValue;
        bool srgb = ctx.Settings?.TryGet("sRGB", out var srgbTag) != true || srgbTag.BoolValue;
        uint faceSize = ResolveCubemapFaceSize(ctx.Settings);
        CubemapSourceLayout layout = ResolveCubemapLayout(ctx.Settings);
        CubemapConvolutionMode convolution = ResolveCubemapConvolution(ctx.Settings);
        float hdrMultiplier = ResolveCubemapHdrMultiplier(ctx.Settings);
        float rotationY = ResolveCubemapRotationY(ctx.Settings);

        string ext = Path.GetExtension(ctx.AbsolutePath);
        bool isHdrSource = ext.Equals(".hdr", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".exr", StringComparison.OrdinalIgnoreCase);

        Cubemap cubemap;
#if !XENGINE_MOBILE
        using var collection = new MagickImageCollection();
        collection.Read(ctx.AbsolutePath);
        if (collection.Count == 6 && layout == CubemapSourceLayout.Auto)
        {
            var faces = new Float3[6][];
            int s = (int)faceSize;
            for (int f = 0; f < 6; f++)
            {
                var faceImg = collection[f];
                if (faceImg.Width != faceSize || faceImg.Height != faceSize)
                    faceImg.Resize(new MagickGeometry(faceSize, faceSize) { IgnoreAspectRatio = true }, FilterType.Mitchell);
                float[] rgba = ReadLinearRgbaFloat(faceImg, !isHdrSource && srgb);
                var rgb = new Float3[s * s];
                for (int i = 0; i < rgb.Length; i++)
                {
                    int o = i * 4;
                    rgb[i] = new Float3(rgba[o + 0], rgba[o + 1], rgba[o + 2]) * hdrMultiplier;
                }
                faces[f] = rgb;
            }
            cubemap = CubemapPrefilter.BuildFromFaces(faces, faceSize, convolution, generateMipmaps);
        }
        else
        {
            var img = collection[0];
            float[] rgba = ReadLinearRgbaFloat(img, !isHdrSource && srgb);
            cubemap = CubemapPrefilter.BuildFromLinearImage(
                rgba,
                (int)img.Width,
                (int)img.Height,
                faceSize,
                layout,
                convolution,
                generateMipmaps,
                hdrMultiplier,
                rotationY);
        }
#else
        var emptyFaces = new Float3[6][];
        for (int f = 0; f < 6; f++)
            emptyFaces[f] = new Float3[faceSize * faceSize];
        cubemap = CubemapPrefilter.BuildFromFaces(emptyFaces, faceSize, CubemapConvolutionMode.None, generateMipmaps);
#endif

        cubemap.Name = Path.GetFileNameWithoutExtension(ctx.AbsolutePath);
        var minFilter = ctx.Settings?.TryGet("minFilter", out var minTag) == true
            ? (TextureMin)minTag.IntValue : (generateMipmaps ? TextureMin.LinearMipmapLinear : TextureMin.Linear);
        var magFilter = ctx.Settings?.TryGet("magFilter", out var magTag) == true
            ? (TextureMag)magTag.IntValue : TextureMag.Linear;
        if (!generateMipmaps)
        {
            minFilter = minFilter switch
            {
                TextureMin.NearestMipmapNearest or TextureMin.NearestMipmapLinear => TextureMin.Nearest,
                TextureMin.LinearMipmapNearest or TextureMin.LinearMipmapLinear => TextureMin.Linear,
                _ => minFilter
            };
        }
        cubemap.SetTextureFilters(minFilter, magFilter);
        cubemap.SetWrapModes(TextureWrap.ClampToEdge);
        ctx.SetMainAsset(cubemap);
        return true;
    }

#if !XENGINE_MOBILE
    private static float[] ReadLinearRgbaFloat(IMagickImage<float> image, bool decodeSrgbToLinear)
    {
        if (decodeSrgbToLinear)
        {
            image.ColorSpace = ImageMagick.ColorSpace.sRGB;
        }
        else if (image.ColorSpace != ImageMagick.ColorSpace.RGB && image.ColorSpace != ImageMagick.ColorSpace.sRGB)
        {
            // Keep already-linear EXR/HDR floats untouched when ImageMagick tags EXR as sRGB.
            image.ColorSpace = ImageMagick.ColorSpace.RGB;
        }
        image.ColorType = ColorType.TrueColorAlpha;
        int pixelCount = checked((int)(image.Width * image.Height));
        float[] linear = new float[checked(pixelCount * 4)];

        using var pixels = image.GetPixelsUnsafe();
        int channels = (int)pixels.Channels;
        if (channels <= 0)
            return linear;

        float[]? raw = pixels.ToArray();
        if (raw == null || raw.Length < pixelCount * channels)
            return linear;

        int rCh = (int)(pixels.GetChannelIndex(PixelChannel.Red) ?? 0u);
        int gCh = (int)(pixels.GetChannelIndex(PixelChannel.Green) ?? (channels > 1 ? 1u : 0u));
        int bCh = (int)(pixels.GetChannelIndex(PixelChannel.Blue) ?? (channels > 2 ? 2u : 0u));
        uint? aChNullable = pixels.GetChannelIndex(PixelChannel.Alpha);
        int aCh = aChNullable.HasValue ? (int)aChNullable.Value : -1;

        float invMax = 1f / Quantum.Max;
        for (int p = 0; p < pixelCount; p++)
        {
            int src = p * channels;
            int dst = p * 4;
            float r = raw[src + rCh] * invMax;
            float g = raw[src + gCh] * invMax;
            float b = raw[src + bCh] * invMax;
            float a = aCh >= 0 ? raw[src + aCh] * invMax : 1f;
            if (decodeSrgbToLinear)
            {
                r = SrgbToLinear(r);
                g = SrgbToLinear(g);
                b = SrgbToLinear(b);
            }
            linear[dst + 0] = r;
            linear[dst + 1] = g;
            linear[dst + 2] = b;
            linear[dst + 3] = a;
        }
        return linear;
    }

    private static float SrgbToLinear(float c)
    {
        if (!float.IsFinite(c) || c <= 0f)
            return 0f;
        return c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
    }
#endif

    /// <summary>What a texture imported from now on starts with: Unity's defaults, a new texture's
    /// longest side included, and its type on record.</summary>
    public override EchoObject? NewAssetSettings()
    {
        var s = DefaultSettings()!;
        s["textureType"] = new EchoObject((int)TextureImportType.Default);
        s["maxTextureSize"] = new EchoObject(DefaultMaxSize);
        try
        {
            var gfx = EditorRegistries.GetSettings<Projects.Settings.GraphicsSettings>();
            if (gfx != null && gfx.ColorSpace == Runtime.Rendering.ColorSpace.Linear && gfx.DefaultHardwareSrgbSampling)
                s["sRGBSampling"] = new EchoObject(true);
        }
        catch
        {
            // EditorRegistries may not be initialized in standalone unit tests.
        }
        return s;
    }

    /// <summary>What a setting that a texture's meta does not carry means. Textures imported before the
    /// settings existed had no size limit, so the fallback keeps their pixels as they are. The type is not
    /// among them: a meta without it is one from before types existed, and <see cref="ResolveImportType"/>
    /// reads a sprite mode there as a sprite.</summary>
    public override EchoObject? DefaultSettings()
    {
        var s = EchoObject.NewCompound();
        s["maxTextureSize"] = new EchoObject(UnlimitedSize);
        s["resizeAlgorithm"] = new EchoObject((int)TextureResizeAlgorithm.Mitchell);
        s["npotScale"] = new EchoObject((int)TextureNPOTScale.None);
        s["alphaIsTransparency"] = new EchoObject(false);
        s["generateMipmaps"] = new EchoObject(true);
        s["sRGB"] = new EchoObject(true);
        // Existing native shaders decode their UNORM inputs explicitly. Unity-compatible shaders
        // instead select an sRGB GPU texture, which decodes RGB before filtering and mip generation.
        s["sRGBSampling"] = new EchoObject(false);
        s["minFilter"] = new EchoObject((int)TextureMin.LinearMipmapLinear);
        s["magFilter"] = new EchoObject((int)TextureMag.Linear);
        s["wrapMode"] = new EchoObject((int)TextureWrap.Repeat);
        // Unity exposes these in Advanced. They are consumed by Texture.SetTextureSamplerParameters
        // during import, so authored values affect every backend rather than being cosmetic fields.
        s["anisoLevel"] = new EchoObject(1);
        s["mipBias"] = new EchoObject(0f);
        s["sprite"] = Serializer.Serialize(typeof(SpriteImportSettings), new SpriteImportSettings());
        return s;
    }

    /// <summary>Returns the authored anisotropic filtering level, clamped to the runtime range.</summary>
    public static int ResolveAnisoLevel(EchoObject? settings)
        => TryGetInt(settings, "anisoLevel", out int value) ? Math.Clamp(value, 1, 16) : 1;

    /// <summary>Returns the authored mip level bias, clamped to the range accepted by the RHI.</summary>
    public static float ResolveMipBias(EchoObject? settings)
    {
        if (settings == null || !settings.TryGet("mipBias", out EchoObject? tag) || tag == null)
            return 0f;
        try
        {
            float value = tag.FloatValue;
            return float.IsFinite(value) ? Math.Clamp(value, -16f, 16f) : 0f;
        }
        catch (Exception)
        {
            return 0f;
        }
    }

    public static TextureNPOTScale ResolveNPOTScale(EchoObject? settings)
        => TryGetInt(settings, "npotScale", out int scale) && Enum.IsDefined(typeof(TextureNPOTScale), scale)
            ? (TextureNPOTScale)scale : TextureNPOTScale.None;

    /// <summary>
    /// True when the importer has to touch the image's pixels before the upload: the max size or NPOT
    /// scaling resizes it, the alpha policy rewrites alpha, or Alpha Is Transparency dilates colour.
    /// Otherwise the source pixels go to the GPU as they are.
    /// </summary>
    internal static bool NeedsPixelPasses(EchoObject? settings, TextureAlphaSource alphaSource)
        => ResolveMaxSize(settings) != UnlimitedSize || ResolveNPOTScale(settings) != TextureNPOTScale.None
            || alphaSource != TextureAlphaSource.FromInput || Dilates(settings, alphaSource);

    private static bool Dilates(EchoObject? settings, TextureAlphaSource alphaSource)
        => alphaSource != TextureAlphaSource.None && IsTrue(settings, "alphaIsTransparency");

    /// <summary>
    /// The CPU side of an import, which the copy pipeline's cache check replays: the image is brought to
    /// RGBA8 and scaled to the max size and to powers of two, its alpha policy is applied, and with Alpha
    /// Is Transparency the colour of visible texels is spread into the fully transparent ones. The dilation
    /// comes last, on the texels that are uploaded: the mip chain starts from them, each level averages
    /// straight RGBA, and the colour under the invisible texels would otherwise end up in the edge of
    /// every smaller level. It cannot come before the scaling, because ImageMagick's scaling drops the
    /// colour a fully transparent texel had.
    /// </summary>
    internal static void ApplyPixelSettings(MagickImage image, EchoObject? settings, TextureAlphaSource alphaSource,
        bool preserveHighDynamicRange = false)
    {
        if (preserveHighDynamicRange)
        {
            // Keep linear EXR/HDR float pixels untouched when ImageMagick's EXR coder tags sRGB.
            if (image.ColorSpace != ImageMagick.ColorSpace.RGB && image.ColorSpace != ImageMagick.ColorSpace.sRGB)
                image.ColorSpace = ImageMagick.ColorSpace.RGB;
        }
        else
        {
            image.ColorSpace = ImageMagick.ColorSpace.sRGB;
        }
        image.ColorType = ColorType.TrueColorAlpha;
        FitSize(image, settings);
        if (alphaSource == TextureAlphaSource.FromInput && !Dilates(settings, alphaSource))
            return;

        if (preserveHighDynamicRange)
        {
            // Alpha-is-transparency is an 8-bit import policy. HDR lightmaps keep the
            // source alpha and linear float channels intact rather than quantizing the
            // image just to run a colour dilation pass.
            return;
        }

        var pixelsView = image.GetPixelsUnsafe();
        byte[] pixelBytes = pixelsView.ToByteArray(PixelMapping.RGBA);
        Span<byte> pixels = pixelBytes;
        Texture2D.ApplyAlphaSourceToPixels(pixels, alphaSource);
        if (Dilates(settings, alphaSource))
            Texture2D.DilateColorIntoTransparentTexels(pixels, image.Width, image.Height, AlphaIsTransparencyPasses);
        pixelsView.SetByteArea(0, 0, image.Width, image.Height, pixelBytes);
    }

    /// <summary>The size the settings scale an image of the given size to: the longest side down to the
    /// max size with the aspect kept, then each side to the power of two the NPOT setting picks.</summary>
    internal static (uint Width, uint Height) FittedSize(uint width, uint height, EchoObject? settings)
    {
        int maxSize = ResolveMaxSize(settings);
        int longest = (int)Math.Max(width, height);
        if (longest > maxSize)
        {
            double scale = (double)maxSize / longest;
            (width, height) = (Math.Max(1u, (uint)Math.Round(width * scale)), Math.Max(1u, (uint)Math.Round(height * scale)));
        }

        TextureNPOTScale npot = ResolveNPOTScale(settings);
        return npot == TextureNPOTScale.None ? (width, height) : (FitPowerOfTwo(width, npot), FitPowerOfTwo(height, npot));
    }

    /// <summary>Scales the image to the size <see cref="FittedSize"/> picks for it.</summary>
    internal static void FitSize(MagickImage image, EchoObject? settings)
    {
        var (width, height) = FittedSize(image.Width, image.Height, settings);
        if (width != image.Width || height != image.Height)
            Resize(image, width, height, settings);
    }


    /// <summary>The power of two the setting picks for a side: the nearest one, the larger or the smaller.</summary>
    internal static uint FitPowerOfTwo(uint value, TextureNPOTScale scale)
    {
        if (value <= 1 || (value & (value - 1)) == 0) return value;
        uint lower = 1u << System.Numerics.BitOperations.Log2(value), upper = lower << 1;
        return scale switch
        {
            TextureNPOTScale.ToLarger => upper,
            TextureNPOTScale.ToSmaller => lower,
            _ => value - lower <= upper - value ? lower : upper,
        };
    }

    private static void Resize(MagickImage image, uint width, uint height, EchoObject? settings)
    {
        FilterType filter = TryGetInt(settings, "resizeAlgorithm", out int algorithm) && Enum.IsDefined(typeof(TextureResizeAlgorithm), algorithm)
            ? (TextureResizeAlgorithm)algorithm switch
            {
                TextureResizeAlgorithm.Bilinear => FilterType.Triangle,
                TextureResizeAlgorithm.Nearest => FilterType.Point,
                _ => FilterType.Mitchell,
            }
            : FilterType.Mitchell;
        image.Resize(new MagickGeometry(width, height) { IgnoreAspectRatio = true }, filter);
    }

    private static bool IsValidAlphaSource(int value)
        => value == (int)TextureAlphaSource.None
            || value == (int)TextureAlphaSource.FromInput
            || value == (int)TextureAlphaSource.FromGrayScale;

    private static bool TryGetInt(EchoObject? settings, string key, out int value)
    {
        value = default;
        if (settings == null || !settings.TryGet(key, out EchoObject? tag) || tag == null)
            return false;

        try
        {
            value = tag.IntValue;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool TryGetFloat(EchoObject? settings, string key, out float value)
    {
        value = default;
        if (settings == null || !settings.TryGet(key, out EchoObject? tag) || tag == null)
            return false;

        try
        {
            value = tag.FloatValue;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool IsTrue(EchoObject? settings, string key)
    {
        if (settings == null || !settings.TryGet(key, out EchoObject? tag) || tag == null)
            return false;

        try
        {
            if (tag.TagType == EchoType.Bool)
                return tag.BoolValue;
            if (tag.TagType is EchoType.String)
                return tag.StringValue is "1" or "true" or "True";
            return tag.IntValue != 0;
        }
        catch (Exception)
        {
            return false;
        }
    }
}

/// <summary>
/// The size of a texture's source image, read from the file header without decoding it: what the
/// Inspector needs to tell a power-of-two image from any other. Null when it cannot be read.
/// </summary>
internal static class TextureSourceSize
{
    private static readonly ConcurrentDictionary<string, Entry> Sizes = new(StringComparer.OrdinalIgnoreCase);

    private readonly record struct Entry(DateTime Stamp, (uint Width, uint Height)? Size);

    /// <summary>Reads the header of the image at <paramref name="path"/>. The Inspector asks every frame
    /// its Advanced foldout is open, so the answer is kept per path and read again only when the file's
    /// write time changes.</summary>
    internal static (uint Width, uint Height)? Read(string path)
    {
        DateTime stamp = File.GetLastWriteTimeUtc(path);
        if (Sizes.TryGetValue(path, out Entry known) && known.Stamp == stamp) return known.Size;

        (uint Width, uint Height)? size = ReadHeader(path);
        Sizes[path] = new Entry(stamp, size);
        return size;
    }

    private static (uint Width, uint Height)? ReadHeader(string path)
    {
        try
        {
            var info = new MagickImageInfo();
            info.Read(path);
            return info.Width > 0 && info.Height > 0 ? (info.Width, info.Height) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>True when both sides of the size are powers of two.</summary>
    internal static bool IsPowerOfTwo(uint width, uint height)
        => width > 0 && height > 0 && (width & (width - 1)) == 0 && (height & (height - 1)) == 0;
}

/// <summary>
/// Defines the subset of texture import fields written by each <see cref="TextureImportType"/> preset.
/// Each type writes only the fields listed here and leaves unrelated fields untouched, covering the
/// settings XEngine's importer consumes.
/// </summary>
internal static class TextureImportDefaults
{
    /// <summary>Makes <paramref name="settings"/> take what <paramref name="type"/> sets, and records
    /// the type.</summary>
    internal static void Apply(EchoObject settings, TextureImportType type)
    {
        Apply(settings, type, hardwareSrgbSampling: null);
    }

    /// <summary>
    /// Makes <paramref name="settings"/> take what <paramref name="type"/> sets, optionally applying
    /// the Unity-parity linear-workflow hardware sRGB sampling preset (<c>sRGBSampling = sRGB</c>).
    /// </summary>
    internal static void Apply(EchoObject settings, TextureImportType type, bool? hardwareSrgbSampling)
    {
        settings["textureType"] = new EchoObject((int)type);
        switch (type)
        {
            case TextureImportType.NormalMap:
                Set(settings, "sRGB", false);
                Set(settings, "alphaIsTransparency", false);
                Set(settings, "generateMipmaps", true);
                break;
            case TextureImportType.Sprite:
            case TextureImportType.Cursor:
                // Shown at its pixels: no mipmaps, nothing to repeat past its edge, no scaling to powers of two.
                Set(settings, "sRGB", true);
                Set(settings, "alphaIsTransparency", true);
                Set(settings, "generateMipmaps", false);
                Set(settings, "npotScale", (int)TextureNPOTScale.None);
                Set(settings, "wrapMode", (int)TextureWrap.ClampToEdge);
                break;
            case TextureImportType.Lightmap:
                Set(settings, "sRGB", true);
                Set(settings, "alphaSource", (int)TextureAlphaSource.None);
                Set(settings, "alphaIsTransparency", false);
                Set(settings, "npotScale", (int)TextureNPOTScale.ToNearest);
                Set(settings, "wrapMode", (int)TextureWrap.ClampToEdge);
                break;
            case TextureImportType.DirectionalLightmap:
                Set(settings, "sRGB", false);
                Set(settings, "alphaSource", (int)TextureAlphaSource.FromInput);
                Set(settings, "alphaIsTransparency", false);
                Set(settings, "wrapMode", (int)TextureWrap.ClampToEdge);
                break;
            case TextureImportType.Shadowmask:
                Set(settings, "sRGB", false);
                Set(settings, "alphaSource", (int)TextureAlphaSource.None);
                Set(settings, "alphaIsTransparency", false);
                Set(settings, "npotScale", (int)TextureNPOTScale.ToNearest);
                Set(settings, "wrapMode", (int)TextureWrap.ClampToEdge);
                break;
            case TextureImportType.SingleChannel:
                Set(settings, "sRGB", false);
                break;
            default:
                // Default.
                Set(settings, "sRGB", true);
                Set(settings, "alphaIsTransparency", false);
                Set(settings, "generateMipmaps", true);
                break;
        }
        if (hardwareSrgbSampling.HasValue)
        {
            bool srgb = settings.TryGet("sRGB", out var srgbTag) != true || srgbTag.BoolValue;
            Set(settings, "sRGBSampling", hardwareSrgbSampling.Value && srgb);
        }
    }

    private static void Set(EchoObject settings, string key, bool value) => settings[key] = new EchoObject(value);

    private static void Set(EchoObject settings, string key, int value) => settings[key] = new EchoObject(value);
}

// Everything below supports the texture's sprite sub-assets (config, slicing tools, sub-asset building, and
// the editor/inspector shared-edit bridge). Kept alongside TextureImporter since that's their only purpose.

#region Sprite settings

/// <summary>Whether a texture produces sprite sub-assets, and how.</summary>
public enum SpriteMode
{
    /// <summary>No sprites (a plain texture).</summary>
    None,
    /// <summary>One sprite covering the whole texture.</summary>
    Single,
    /// <summary>Many sprites, sliced from the texture in the Sprite Editor.</summary>
    Multiple,
}

/// <summary>The auto-slicing tool the Sprite Editor last used.</summary>
public enum SpriteSlicingTool
{
    Automatic,
    GridBySize,
    GridByCount,
    Isometric,
}

/// <summary>How a slice's custom pivot value is interpreted.</summary>
public enum PivotUnitMode
{
    Normalized,
    Pixels,
}

/// <summary>One sprite's authoring record.</summary>
public class SpriteSliceData
{
    /// <summary>Stable ImportContext source key. A legacy key may be the original sprite name.</summary>
    public string SpriteId = "";
    public string Name = "sprite";
    public SpriteRect Rect;
    public SpriteAlignment Alignment = SpriteAlignment.Center;
    public Float2 CustomPivot = new(0.5f, 0.5f);
    public PivotUnitMode PivotUnit = PivotUnitMode.Normalized;

    /// <summary>9-slice border in pixels (Left, Top, Right, Bottom).</summary>
    public Float4 Border = default;

    public static string NewId() => "sprite:" + Guid.NewGuid().ToString("N");

    /// <summary>A distinct slice with the same geometry and authoring settings.</summary>
    public SpriteSliceData Duplicate(string name)
    {
        var copy = (SpriteSliceData)MemberwiseClone();
        copy.SpriteId = NewId();
        copy.Name = name;
        return copy;
    }

    internal SpriteSliceData Snapshot() => (SpriteSliceData)MemberwiseClone();

    // Both previews and the imported sprite use the same bottom-left origin.
    internal Float2 PivotIn(PivotUnitMode unit)
    {
        if (Alignment == SpriteAlignment.Custom && unit == PivotUnit) return CustomPivot;
        Float2 size = new(Math.Max(1, Rect.Width), Math.Max(1, Rect.Height));
        if (Alignment == SpriteAlignment.Custom)
            return unit == PivotUnitMode.Pixels ? CustomPivot * size : CustomPivot / size;

        Float2 preset = Sprite.PivotFromAlignment(Alignment);
        return unit == PivotUnitMode.Pixels ? preset * size : preset;
    }
}

/// <summary>
/// A texture's sprite configuration, serialized into the texture's <c>.meta</c> import settings under the
/// <c>"sprite"</c> key. The <see cref="TextureImporter"/> reads this and emits one <see cref="Sprite"/>
/// sub-asset per slice; the Sprite Editor reads/writes it.
/// </summary>
public class SpriteImportSettings
{
    public SpriteMode Mode = SpriteMode.None;
    public string SingleSpriteId = "";
    public float PixelsPerUnit = 100f;

    // Per-asset tight mesh.
    public bool GenerateTightMesh = false;
    public float TightMeshDetail = 1.5f;
    public byte TightMeshAlphaThreshold = 1;

    /// <summary>Named secondary maps (e.g. "_NormalMap") applied to every sprite in this texture.</summary>
    public Dictionary<string, AssetRef<Texture2D>> SecondaryTextures = new();

    public SpriteSlicingTool SlicingTool = SpriteSlicingTool.GridBySize;
    // Also supplies the single-sprite preset until its first slice exists.
    public SpriteAlignment GeneratedPivot = SpriteAlignment.Center;
    public Int2 GridCellSize = new(16, 16);
    public Int2 GridCellCount = new(4, 4);
    public Int2 GridOffset = default;
    public Int2 GridPadding = default;
    public bool KeepEmptyRects = false;
    public bool IsoIsAlternate = false;

    public List<SpriteSliceData> Slices = new();
}

#endregion

#region Sprite meta (.meta read/write)

/// <summary>
/// Reads and writes a texture's <see cref="SpriteImportSettings"/> inside its <c>.meta</c> import settings
/// (under the <c>"sprite"</c> key). Bridges the Sprite Editor and the <see cref="TextureImporter"/>.
/// </summary>
public static class TextureSpriteMeta
{
    private const string Key = "sprite";

    /// <summary>Deserializes the sprite settings from a texture's <c>.meta</c> settings compound (defaults if absent).</summary>
    public static SpriteImportSettings ReadFrom(EchoObject? settings)
    {
        if (settings != null && settings.TryGet(Key, out EchoObject echo))
        {
            try
            {
                var ctx = ImportHelper.CreateTrackingContext();
                var data = Serializer.Deserialize<SpriteImportSettings>(echo, ctx) ?? new SpriteImportSettings();
                // Migrate in memory before a rename. The next explicit Apply persists the original key,
                // while a plain reimport remains deterministic and never modifies the source metadata.
                foreach (var slice in data.Slices)
                    if (string.IsNullOrWhiteSpace(slice.SpriteId)) slice.SpriteId = slice.Name;
                return data;
            }
            catch { /* fall through to defaults */ }
        }
        return new SpriteImportSettings();
    }

    /// <summary>Serializes the sprite settings into a texture's <c>.meta</c> settings compound.</summary>
    public static void WriteInto(EchoObject settings, SpriteImportSettings s)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var slice in s.Slices)
        {
            if (string.IsNullOrWhiteSpace(slice.SpriteId)) slice.SpriteId = SpriteSliceData.NewId();
            if (!ids.Add(slice.SpriteId))
                throw new InvalidDataException($"Duplicate sprite identity on '{slice.Name}'. Use Duplicate to create a separate sprite.");
        }
        if (s.Mode == SpriteMode.Single && s.Slices.Count == 0 && string.IsNullOrWhiteSpace(s.SingleSpriteId)
            && ReadFrom(settings).Mode != SpriteMode.Single)
            s.SingleSpriteId = SpriteSliceData.NewId();
        settings[Key] = Serializer.Serialize(typeof(SpriteImportSettings), s);
    }

    /// <summary>Loads the sprite settings for a texture by GUID.</summary>
    public static SpriteImportSettings Load(Guid textureGuid)
        => Load(textureGuid, out _);

    internal static SpriteImportSettings Load(Guid textureGuid, out string? source)
    {
        source = null;
        try
        {
            string abs = AbsolutePath(textureGuid);
            string metaPath = MetaFile.GetMetaPath(abs);
            if (!File.Exists(metaPath)) return new SpriteImportSettings();
            var settings = MetaFile.Read(metaPath).Settings;
            source = ComputeSpriteHash(settings);
            var data = ReadFrom(settings);
            if (data.Mode == SpriteMode.Single && data.Slices.Count == 0 && string.IsNullOrWhiteSpace(data.SingleSpriteId))
                data.SingleSpriteId = Path.GetFileNameWithoutExtension(abs);
            return data;
        }
        catch
        {
            return new SpriteImportSettings();
        }
    }

    // Keep the type with the sprite block so a stale window can't undo a change of texture type.
    // Other importer settings may change while the window is open.
    internal static string? ComputeSpriteHash(EchoObject? settings)
    {
        if (settings == null) return null;
        string type = settings.TryGet("textureType", out var value) ? value.WriteToString() : "";
        string data = settings.TryGet(Key, out var sprite) ? sprite.WriteToString() : "";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(type + data)));
    }

    /// <summary>Writes the sprite settings into a texture's <c>.meta</c> and reimports it.</summary>
    public static void Save(Guid textureGuid, SpriteImportSettings s)
    {
        Write(textureGuid, s, MetaFile.GetMetaPath(AbsolutePath(textureGuid)));
        Reimport(textureGuid);
    }

    internal static EchoObject Write(Guid textureGuid, SpriteImportSettings s, string metaPath, SpriteEditTarget? draft = null)
    {
        if (Project.Current == null || !metaPath.StartsWith(Project.Current.AssetsPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Only textures in the project's Assets folder can be edited.");
        var meta = MetaFile.Read(metaPath);
        if (meta.Guid != textureGuid)
            throw new InvalidDataException("Texture metadata no longer matches the selected asset.");
        if (draft != null && draft.SavedSpriteHash != ComputeSpriteHash(meta.Settings))
            throw new InvalidOperationException("Sprite settings changed on disk. Revert to reload them before applying.");

        meta.Settings ??= EchoObject.NewCompound();
        if (s.Mode != SpriteMode.None)
        {
            var type = TextureImporter.ResolveImportType(meta.Settings);
            // First conversion through a script must match Apply in Sprite Editor. Keeping Default's
            // repeat sampler or mip chain changes the image at the edges of a packed sprite.
            if (type == TextureImportType.Default || draft != null && type != TextureImportType.Sprite)
                TextureImportDefaults.Apply(meta.Settings, TextureImportType.Sprite);
        }
        WriteInto(meta.Settings, s);
        MetaFile.Write(metaPath, meta);
        if (draft != null) draft.SavedSpriteHash = ComputeSpriteHash(meta.Settings);
        return meta.Settings;
    }

    internal static void Reimport(Guid textureGuid)
    {
        var result = EditorAssetBackend.Instance!.ReimportWithResult(textureGuid);
        if (result.Status != AssetReimportStatus.Imported)
            throw new InvalidOperationException("Sprite settings saved. Reimport failed: " + (result.Error ?? result.Status.ToString()));
    }

    internal static string AbsolutePath(Guid textureGuid)
    {
        if (EditorAssetBackend.Instance?.TryGetSourcePath(textureGuid, out string path) != true)
            throw new FileNotFoundException("The source texture is missing.");
        return path;
    }
}

#endregion

#region Sprite edit registry (shared inspector / editor instance)

/// <summary>A texture's in-progress sprite settings, shared between the texture inspector and the Sprite Editor.</summary>
public sealed class SpriteEditTarget
{
    public Guid TextureGuid;
    public SpriteImportSettings Settings = new();
    internal string? SavedSpriteHash;
    /// <summary>True when the settings differ from what's on disk (i.e. a Save &amp; Reimport is pending).</summary>
    public bool Dirty;
}

/// <summary>
/// Holds one live <see cref="SpriteEditTarget"/> per texture so the texture inspector and the Sprite Editor
/// window edit the same <see cref="SpriteImportSettings"/> instance. Either can apply the shared edits.
/// </summary>
public static class SpriteEditRegistry
{
    private static readonly Dictionary<Guid, SpriteEditTarget> _targets = new();

    /// <summary>Gets the shared target for a texture, loading its settings from the <c>.meta</c> on first use.</summary>
    public static SpriteEditTarget Get(Guid textureGuid)
    {
        if (!_targets.TryGetValue(textureGuid, out SpriteEditTarget? t))
        {
            t = new SpriteEditTarget { TextureGuid = textureGuid };
            t.Settings = TextureSpriteMeta.Load(textureGuid, out t.SavedSpriteHash);
            _targets[textureGuid] = t;
        }
        return t;
    }

    internal static bool HasUnsavedChanges()
    {
        foreach (var target in _targets.Values)
            if (target.Dirty) return true;
        return false;
    }

    public static bool IsDirty(Guid textureGuid) => _targets.TryGetValue(textureGuid, out SpriteEditTarget? t) && t.Dirty;

    public static void ClearDirty(Guid textureGuid)
    {
        if (_targets.TryGetValue(textureGuid, out SpriteEditTarget? t)) t.Dirty = false;
    }

    /// <summary>Reloads the target's settings from disk, discarding unsaved edits.</summary>
    public static void Reload(Guid textureGuid)
    {
        if (_targets.TryGetValue(textureGuid, out SpriteEditTarget? t))
        {
            t.Settings = TextureSpriteMeta.Load(textureGuid, out t.SavedSpriteHash);
            t.Dirty = false;
        }
    }
}

#endregion

#region Sprite slicing tools

/// <summary>
/// Auto-slicing tools that generate a fresh list of <see cref="SpriteSliceData"/> rects from a texture.
/// Grid parameters use top-left display space; results are <see cref="SpriteRect"/>s in bottom-left / UV
/// space. Tools that skip empty cells (and the Automatic tool) need the texture's alpha, read via
/// <see cref="ReadAlpha"/> (shared with the importer's tight-mesh path).
/// </summary>
public static class SpriteSlicer
{
    private const byte OpaqueThreshold = 1;

    /// <summary>Runs the tool selected in <paramref name="data"/> and returns a fresh slice list.</summary>
    public static List<SpriteSliceData> Slice(SpriteImportSettings data, int textureWidth, int textureHeight, byte[]? alpha, string baseName)
    {
        var generated = Generate(data, textureWidth, textureHeight, alpha, baseName);
        if (data.Slices.Count == 0) return generated;
        // The low-level API returns only the requested grid. A user-facing edit reviews unmatched
        // originals via SpriteReslicePlan before committing any ambiguous replacements.
        var plan = new SpriteReslicePlan(data.Slices, generated);
        for (int i = 0; i < plan.OriginalCount; i++)
            if (plan.Replacement(i) == SpriteReslicePlan.Keep) plan.TryReplace(i, SpriteReslicePlan.Remove);
        return plan.Resolve();
    }

    internal static List<SpriteSliceData> Generate(SpriteImportSettings data, int textureWidth, int textureHeight, byte[]? alpha, string baseName)
    {
        Float2 pivot = Sprite.PivotFromAlignment(data.GeneratedPivot, new Float2(0.5f, 0.5f));

        return data.SlicingTool switch
        {
            SpriteSlicingTool.Automatic => Automatic(alpha, textureWidth, textureHeight, baseName, data.GeneratedPivot, pivot),
            SpriteSlicingTool.GridByCount => GridByCount(data, textureWidth, textureHeight, alpha, baseName, pivot),
            SpriteSlicingTool.Isometric => Isometric(data, textureWidth, textureHeight, alpha, baseName, pivot),
            _ => GridBySize(data, textureWidth, textureHeight, alpha, baseName, pivot),
        };
    }

    private static List<SpriteSliceData> GridBySize(SpriteImportSettings d, int texW, int texH, byte[]? alpha, string baseName, Float2 pivot)
    {
        int cellW = Math.Max(1, d.GridCellSize.X), cellH = Math.Max(1, d.GridCellSize.Y);
        return GridCells(texW, texH, cellW, cellH, d.GridOffset, d.GridPadding, d.KeepEmptyRects, alpha, baseName, d.GeneratedPivot, pivot);
    }

    private static List<SpriteSliceData> GridByCount(SpriteImportSettings d, int texW, int texH, byte[]? alpha, string baseName, Float2 pivot)
    {
        int cols = Math.Max(1, d.GridCellCount.X), rows = Math.Max(1, d.GridCellCount.Y);
        int cellW = (texW - d.GridOffset.X - (cols - 1) * d.GridPadding.X) / cols;
        int cellH = (texH - d.GridOffset.Y - (rows - 1) * d.GridPadding.Y) / rows;
        if (cellW <= 0 || cellH <= 0) return new List<SpriteSliceData>();
        return GridCells(texW, texH, cellW, cellH, d.GridOffset, d.GridPadding, d.KeepEmptyRects, alpha, baseName, d.GeneratedPivot, pivot);
    }

    private static List<SpriteSliceData> GridCells(int texW, int texH, int cellW, int cellH, Int2 offset, Int2 padding,
        bool keepEmpty, byte[]? alpha, string baseName, SpriteAlignment align, Float2 pivot)
    {
        var result = new List<SpriteSliceData>();
        for (int yTL = offset.Y; yTL + 1 <= texH; yTL += cellH + padding.Y)
        {
            int h = Math.Min(cellH, texH - yTL);
            if (h <= 0) break;
            for (int xTL = offset.X; xTL + 1 <= texW; xTL += cellW + padding.X)
            {
                int w = Math.Min(cellW, texW - xTL);
                if (w <= 0) break;
                var rect = new SpriteRect(xTL, texH - yTL - h, w, h);
                if (!keepEmpty && alpha != null && !AnyOpaque(alpha, texW, texH, rect)) continue;
                AddSlice(result, rect, baseName, align, pivot);
            }
        }
        return result;
    }

    private static List<SpriteSliceData> Isometric(SpriteImportSettings d, int texW, int texH, byte[]? alpha, string baseName, Float2 pivot)
    {
        // Staggered grid: alternate rows shift horizontally by half a cell. This is an approximation of an
        // isometric layout (no vertical diamond overlap); good enough as a starting point.
        var result = new List<SpriteSliceData>();
        int cellW = Math.Max(1, d.GridCellSize.X), cellH = Math.Max(1, d.GridCellSize.Y);
        int half = cellW / 2;

        int row = 0;
        for (int yTL = d.GridOffset.Y; yTL + 1 <= texH; yTL += cellH, row++)
        {
            int h = Math.Min(cellH, texH - yTL);
            if (h <= 0) break;
            bool shift = (row % 2 == 1) != d.IsoIsAlternate;
            int startX = d.GridOffset.X + (shift ? half : 0);
            for (int xTL = startX; xTL + 1 <= texW; xTL += cellW)
            {
                int w = Math.Min(cellW, texW - xTL);
                if (w <= 0) break;
                var rect = new SpriteRect(xTL, texH - yTL - h, w, h);
                if (!d.KeepEmptyRects && alpha != null && !AnyOpaque(alpha, texW, texH, rect)) continue;
                AddSlice(result, rect, baseName, d.GeneratedPivot, pivot);
            }
        }
        return result;
    }

    private static List<SpriteSliceData> Automatic(byte[]? alpha, int texW, int texH, string baseName, SpriteAlignment align, Float2 pivot)
    {
        var result = new List<SpriteSliceData>();
        if (alpha == null) return result;

        var visited = new bool[texW * texH];
        var stack = new Stack<int>();

        for (int start = 0; start < visited.Length; start++)
        {
            if (visited[start] || alpha[start] < OpaqueThreshold) continue;

            int minX = texW, minY = texH, maxX = 0, maxY = 0;
            stack.Push(start);
            visited[start] = true;

            while (stack.Count > 0)
            {
                int idx = stack.Pop();
                int x = idx % texW, y = idx / texW;
                if (x < minX) minX = x; if (x > maxX) maxX = x;
                if (y < minY) minY = y; if (y > maxY) maxY = y;

                for (int dy = -1; dy <= 1; dy++)
                {
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dy == 0) continue;
                        int nx = x + dx, ny = y + dy;
                        if (nx < 0 || ny < 0 || nx >= texW || ny >= texH) continue;
                        int nIdx = ny * texW + nx;
                        if (visited[nIdx] || alpha[nIdx] < OpaqueThreshold) continue;
                        visited[nIdx] = true;
                        stack.Push(nIdx);
                    }
                }
            }

            AddSlice(result, new SpriteRect(minX, minY, maxX - minX + 1, maxY - minY + 1), baseName, align, pivot);
        }

        return result;
    }

    private static void AddSlice(List<SpriteSliceData> list, SpriteRect rect, string baseName, SpriteAlignment align, Float2 pivot)
    {
        list.Add(new SpriteSliceData
        {
            SpriteId = SpriteSliceData.NewId(),
            Name = $"{baseName}_{list.Count}",
            Rect = rect,
            Alignment = align,
            CustomPivot = pivot,
            PivotUnit = PivotUnitMode.Normalized,
        });
    }

    private static bool AnyOpaque(byte[] alpha, int texW, int texH, SpriteRect rect)
    {
        int x0 = Math.Max(0, rect.X), y0 = Math.Max(0, rect.Y);
        int x1 = Math.Min(texW, rect.MaxX), y1 = Math.Min(texH, rect.MaxY);
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
                if (alpha[y * texW + x] >= OpaqueThreshold) return true;
        return false;
    }

    /// <summary>
    /// Reads a texture's alpha channel into an 8-bit, bottom-left-origin grid (length <c>w*h</c>), or null
    /// if readback fails / the format is unsupported. Shared by the slicing tools and the importer's
    /// tight-mesh pass. Requires a GL context (returns null off the render thread).
    /// </summary>
    public static byte[]? ReadAlpha(Texture2D tex)
    {
        try
        {
            int w = (int)tex.Width, h = (int)tex.Height;
            int count = w * h;
            var alpha = new byte[count];

            if (tex.ImageFormat == TextureImageFormat.Color4b)
            {
                var rgba = new byte[count * 4];
                tex.GetData<byte>(rgba.AsMemory());
                for (int i = 0; i < count; i++) alpha[i] = rgba[i * 4 + 3];
            }
            else if (tex.ImageFormat == TextureImageFormat.UnsignedShort4)
            {
                var rgba = new ushort[count * 4];
                tex.GetData<ushort>(rgba.AsMemory());
                for (int i = 0; i < count; i++) alpha[i] = (byte)(rgba[i * 4 + 3] >> 8);
            }
            else
            {
                return null;
            }

            return alpha;
        }
        catch (Exception ex)
        {
            XEngine.Runtime.Debug.LogWarning($"[SpriteSlicer] Could not read texture alpha: {ex.Message}");
            return null;
        }
    }
}

#endregion

#region Sprite building (settings -> Sprite sub-assets)

/// <summary>
/// Builds a texture's <see cref="Sprite"/> sub-assets from its <see cref="SpriteImportSettings"/>. Single
/// mode yields one full-texture sprite; Multiple yields one per slice. Handles pivot-unit conversion,
/// per-sprite border, secondary maps, and optional tight-mesh tracing.
/// </summary>
public static class SpriteBuilder
{
    public static List<(string name, Sprite sprite)> Build(Texture2D tex, SpriteImportSettings s)
    {
        var result = new List<(string, Sprite)>();
        int texW = (int)tex.Width, texH = (int)tex.Height;
        if (texW <= 0 || texH <= 0) return result;

        List<SpriteSliceData> slices = ResolveSlices(s, texW, texH, tex.Name);
        byte[]? alpha = s.GenerateTightMesh ? SpriteSlicer.ReadAlpha(tex) : null;

        foreach (SpriteSliceData slice in slices)
            result.Add((slice.Name, BuildOne(tex, s, slice, texW, texH, alpha)));

        return result;
    }

    private static List<SpriteSliceData> ResolveSlices(SpriteImportSettings s, int texW, int texH, string baseName)
    {
        if (s.Mode == SpriteMode.Single)
        {
            if (s.Slices.Count > 0) return new List<SpriteSliceData> { s.Slices[0] };
            return new List<SpriteSliceData>
            {
                new() { Name = baseName, Rect = new SpriteRect(0, 0, texW, texH), Alignment = s.GeneratedPivot }
            };
        }
        return s.Slices;
    }

    private static Sprite BuildOne(Texture2D tex, SpriteImportSettings s, SpriteSliceData slice, int texW, int texH, byte[]? alpha)
    {
        var sprite = new Sprite
        {
            Name = slice.Name,
            Texture = tex, // implicit AssetRef<Texture2D>; carries the texture's AssetID
            Rect = slice.Rect,
            Pivot = slice.PivotIn(PivotUnitMode.Normalized),
            PixelsPerUnit = s.PixelsPerUnit,
            Border = slice.Border,
            SecondaryTextures = new Dictionary<string, AssetRef<Texture2D>>(s.SecondaryTextures),
        };

        if (s.GenerateTightMesh && alpha != null)
        {
            byte[] rectAlpha = ExtractRectAlpha(alpha, texW, texH, slice.Rect);
            var traced = SpriteMeshTracer.Generate(rectAlpha, slice.Rect.Width, slice.Rect.Height,
                s.TightMeshAlphaThreshold, s.TightMeshDetail);
            sprite.BuildTightGeometry(traced, texW, texH);
        }
        else
        {
            sprite.BuildQuadGeometry(texW, texH);
        }

        return sprite;
    }

    private static byte[] ExtractRectAlpha(byte[] fullAlpha, int texW, int texH, SpriteRect rect)
    {
        int rw = rect.Width, rh = rect.Height;
        var a = new byte[rw * rh];
        for (int ly = 0; ly < rh; ly++)
        {
            int sy = rect.Y + ly;
            if (sy < 0 || sy >= texH) continue;
            for (int lx = 0; lx < rw; lx++)
            {
                int sx = rect.X + lx;
                if (sx < 0 || sx >= texW) continue;
                a[ly * rw + lx] = fullAlpha[sy * texW + sx];
            }
        }
        return a;
    }
}

#endregion
