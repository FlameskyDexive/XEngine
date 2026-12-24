// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;

using ImageMagick;

using XEngine.Runtime.Resources;

namespace XEngine.Editor.Importers;

/// <summary>
/// Editor-only ImageMagick texture decoder supporting offline authoring formats (EXR, TIFF, WebP,
/// PSD, SVG, HDR) without dragging ImageMagick's native payload into shipped Players.
/// </summary>
public static class MagickTextureLoader
{
    private const float MagickQuantumRange = 65535f;

    public static Texture2D FromImage(
        MagickImage image,
        bool generateMipmaps = false,
        bool srgbSampling = false,
        TextureAlphaSource alphaSource = TextureAlphaSource.FromInput,
        bool preserveHighDynamicRange = false)
    {
        ArgumentNullException.ThrowIfNull(image);

        image.Flip();

        if (preserveHighDynamicRange)
        {
            // OpenEXR pixels are already scene-referred linear, but ImageMagick's EXR coder
            // defaults image.ColorSpace to sRGB; assigning ColorSpace.RGB invokes
            // TransformImageColorspace and applies a destructive sRGB->Linear (^2.4) curve to
            // linear HDR values (crushing shadows and blowing out >1.0 lightmap texels).
            if (image.ColorSpace != ColorSpace.RGB && image.ColorSpace != ColorSpace.sRGB)
                image.ColorSpace = ColorSpace.RGB;
        }
        else
        {
            image.ColorSpace = ColorSpace.sRGB;
        }
        image.ColorType = ColorType.TrueColorAlpha;

        int pixelCount = checked((int)(image.Width * image.Height));
        int channelCount = checked(pixelCount * 4);

        if (preserveHighDynamicRange)
        {
            float[] normalizedPixels = new float[channelCount];
            using var pixels = image.GetPixels();
            var raw = pixels.ToArray();
            if (raw is float[] floatQuanta && image.ChannelCount == 4 && floatQuanta.Length == channelCount)
            {
                const float invQuantum = 1f / MagickQuantumRange;
                for (int i = 0; i < channelCount; i++)
                    normalizedPixels[i] = floatQuanta[i] * invQuantum;
            }
            else
            {
                ushort[] quantumPixels = pixels.ToShortArray(PixelMapping.RGBA);
                for (int i = 0; i < quantumPixels.Length; i++)
                    normalizedPixels[i] = quantumPixels[i] / MagickQuantumRange;
            }

            return Texture2D.FromHdrFloatPixels(normalizedPixels, image.Width, image.Height, generateMipmaps, flipY: false);
        }

        ushort[] rgbaQuanta = image.GetPixels().ToShortArray(PixelMapping.RGBA);
        byte[] importedPixels = new byte[channelCount];
        for (int i = 0; i < channelCount; i++)
            importedPixels[i] = (byte)Math.Clamp(MathF.Round(rgbaQuanta[i] / MagickQuantumRange * 255f), 0f, 255f);

        return Texture2D.FromRgbaPixels(
            importedPixels,
            image.Width,
            image.Height,
            generateMipmaps,
            srgbSampling,
            alphaSource,
            flipY: false);
    }

    public static Texture2D FromFile(
        string file,
        bool generateMipmaps = false,
        bool srgbSampling = false,
        TextureAlphaSource alphaSource = TextureAlphaSource.FromInput)
    {
        using var image = new MagickImage(file);
        bool preserveHighDynamicRange = Path.GetExtension(file).Equals(".exr", StringComparison.OrdinalIgnoreCase)
            || Path.GetExtension(file).Equals(".hdr", StringComparison.OrdinalIgnoreCase);
        return FromImage(image, generateMipmaps, srgbSampling, alphaSource, preserveHighDynamicRange);
    }
}
