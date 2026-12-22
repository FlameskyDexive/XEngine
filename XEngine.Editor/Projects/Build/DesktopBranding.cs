// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using ImageMagick;
using XEngine.Runtime.Capture;

namespace XEngine.Editor.Build;

/// <summary>
/// The desktop player's icon payloads: the executable icon (<c>xengine.ico</c>, embedded by
/// <c>&lt;ApplicationIcon&gt;</c>) and the window icon pack (<c>xengine-icon.rgba</c>, the layout
/// <c>Window.LoadEditorIcons</c> hands to GLFW). Both either copy the engine defaults or are baked
/// from the project's application icon.
/// </summary>
internal static class DesktopBranding
{
    /// <summary>Icon edge lengths in pixels, smallest first — the set the default branding ships.</summary>
    internal static readonly int[] IconSizes = [16, 32, 48, 64, 128, 256];

    /// <summary>Larger sizes than the source would only upscale it, but a tiny icon still needs 16 and 32 px.</summary>
    private const int MinimumSourceSize = 32;

    internal const string ExecutableIconFileName = "xengine.ico";
    internal const string WindowIconFileName = "xengine-icon.rgba";

    private const string DefaultExecutableIconResource = "XEngine.Editor.Resources.xengine.ico";
    private const string DefaultWindowIconResource = "XEngine.Editor.Resources.xengine-icon.rgba";

    /// <summary>One baked icon size: its square edge length and top-down RGBA8 pixels.</summary>
    internal readonly record struct IconImage(int Size, byte[] Rgba);

    /// <summary>Copies the engine's own icon payloads into the player build directory.</summary>
    internal static void WriteDefault(string outputDirectory)
    {
        Assembly assembly = typeof(DesktopBranding).Assembly;
        CopyEmbeddedBrandingFile(assembly, DefaultExecutableIconResource, Path.Combine(outputDirectory, ExecutableIconFileName));
        CopyEmbeddedBrandingFile(assembly, DefaultWindowIconResource, Path.Combine(outputDirectory, WindowIconFileName));
    }

    /// <summary>Bakes both payloads from the project's application icon PNG.</summary>
    internal static void WriteFromPng(string pngPath, string outputDirectory)
    {
        byte[] rgba;
        int width;
        int height;
        try
        {
            using var image = new MagickImage(pngPath);
            image.ColorType = ColorType.TrueColorAlpha;
            width = checked((int)image.Width);
            height = checked((int)image.Height);
            using var pixels = image.GetPixels();
            rgba = pixels.ToByteArray(PixelMapping.RGBA)
                ?? throw new InvalidOperationException("The image exposes no pixels.");
        }
        catch (MagickException ex)
        {
            throw new InvalidOperationException(
                $"The application icon '{pngPath}' could not be decoded. General settings → Application Icon " +
                "must point to a readable image file inside the project.", ex);
        }

        Write(rgba, width, height, outputDirectory);
    }

    /// <summary>Bakes both payloads from straight-alpha RGBA8 pixels, rows top-down.</summary>
    internal static void Write(ReadOnlySpan<byte> rgba, int width, int height, string outputDirectory)
    {
        List<IconImage> images = Bake(rgba, width, height);
        File.WriteAllBytes(Path.Combine(outputDirectory, ExecutableIconFileName), BuildExecutableIcon(images));
        File.WriteAllBytes(Path.Combine(outputDirectory, WindowIconFileName), BuildWindowIconPack(images));
    }

    /// <summary>Resamples the icon to every standard size the source fills without upscaling (at least 16 and 32 px).</summary>
    internal static List<IconImage> Bake(ReadOnlySpan<byte> rgba, int width, int height)
    {
        int largest = Math.Max(MinimumSourceSize, Math.Min(width, height));
        var images = new List<IconImage>(IconSizes.Length);
        foreach (int size in IconSizes)
        {
            if (size > largest) break;
            images.Add(new IconImage(size, Resample(rgba, width, height, size)));
        }
        return images;
    }

    /// <summary>
    /// Area-average resample onto a square canvas. The source keeps its aspect ratio and is centered,
    /// so a non-square icon is letterboxed rather than stretched. Averaging happens in premultiplied
    /// space: the RGB hidden under fully transparent pixels cannot bleed into the edges, and pixels
    /// straddling the source border fade out instead of inheriting the border color.
    /// </summary>
    internal static byte[] Resample(ReadOnlySpan<byte> source, int sourceWidth, int sourceHeight, int size)
    {
        if (sourceWidth <= 0 || sourceHeight <= 0 || size <= 0)
            throw new ArgumentException("Source and canvas sizes must be positive.");
        if (source.Length < sourceWidth * sourceHeight * 4)
            throw new ArgumentException("RGBA buffer does not match width/height.");

        double scale = Math.Min((double)size / sourceWidth, (double)size / sourceHeight);
        // Top-left of the fitted source, in canvas pixels. One canvas pixel covers
        // footprint × footprint source pixels.
        double offsetX = (size - sourceWidth * scale) * 0.5;
        double offsetY = (size - sourceHeight * scale) * 0.5;
        double footprint = 1.0 / scale;
        double footprintArea = footprint * footprint;

        byte[] canvas = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
        {
            double sy0 = (y - offsetY) * footprint;
            double sy1 = sy0 + footprint;
            int iy0 = Math.Max(0, (int)Math.Floor(sy0));
            int iy1 = Math.Min(sourceHeight, (int)Math.Ceiling(sy1));
            for (int x = 0; x < size; x++)
            {
                double sx0 = (x - offsetX) * footprint;
                double sx1 = sx0 + footprint;
                int ix0 = Math.Max(0, (int)Math.Floor(sx0));
                int ix1 = Math.Min(sourceWidth, (int)Math.Ceiling(sx1));

                // Every pixel is normalized by the full footprint: the part outside the source
                // contributes nothing, which is what fades the border and fills the letterbox.
                double r = 0, g = 0, b = 0, a = 0;
                for (int iy = iy0; iy < iy1; iy++)
                {
                    double wy = Math.Min(sy1, iy + 1) - Math.Max(sy0, iy);
                    int row = iy * sourceWidth * 4;
                    for (int ix = ix0; ix < ix1; ix++)
                    {
                        double weight = (Math.Min(sx1, ix + 1) - Math.Max(sx0, ix)) * wy;
                        int i = row + ix * 4;
                        double alpha = source[i + 3] / 255.0;
                        r += source[i] * alpha * weight;
                        g += source[i + 1] * alpha * weight;
                        b += source[i + 2] * alpha * weight;
                        a += source[i + 3] * weight;
                    }
                }

                a /= footprintArea;
                int alpha8 = (int)Math.Round(a, MidpointRounding.AwayFromZero);
                if (alpha8 == 0) continue; // the canvas starts transparent

                int o = (y * size + x) * 4;
                double unpremultiply = 255.0 / a;
                canvas[o] = ToByte(r / footprintArea * unpremultiply);
                canvas[o + 1] = ToByte(g / footprintArea * unpremultiply);
                canvas[o + 2] = ToByte(b / footprintArea * unpremultiply);
                canvas[o + 3] = (byte)Math.Min(255, alpha8);
            }
        }
        return canvas;
    }

    private static byte ToByte(double value)
    {
        return (byte)Math.Clamp((int)Math.Round(value, MidpointRounding.AwayFromZero), 0, 255);
    }

    /// <summary>Windows icon: a directory of PNG-compressed 32-bit entries, the layout the engine default uses.</summary>
    internal static byte[] BuildExecutableIcon(IReadOnlyList<IconImage> images)
    {
        var pngs = new byte[images.Count][];
        for (int i = 0; i < images.Count; i++)
            pngs[i] = PngEncoder.Encode(images[i].Rgba, images[i].Size, images[i].Size);

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        // ICONDIR: reserved, type (1 = icon), entry count.
        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)images.Count);
        int offset = 6 + 16 * images.Count;
        for (int i = 0; i < images.Count; i++)
        {
            // ICONDIRENTRY: edge (0 means 256), palette size, reserved, planes, bit depth, bytes, offset.
            writer.Write((byte)(images[i].Size == 256 ? 0 : images[i].Size));
            writer.Write((byte)(images[i].Size == 256 ? 0 : images[i].Size));
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write(pngs[i].Length);
            writer.Write(offset);
            offset += pngs[i].Length;
        }
        foreach (byte[] png in pngs)
            writer.Write(png);
        return stream.ToArray();
    }

    /// <summary>Window icon pack: the count, then the edge and RGBA8 pixels per size, as Window.LoadEditorIcons reads it.</summary>
    internal static byte[] BuildWindowIconPack(IReadOnlyList<IconImage> images)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(images.Count);
        foreach (IconImage image in images)
        {
            writer.Write(image.Size);
            writer.Write(image.Size);
            writer.Write(image.Rgba);
        }
        return stream.ToArray();
    }

    private static void CopyEmbeddedBrandingFile(Assembly assembly, string resourceName, string destination)
    {
        using Stream? source = assembly.GetManifestResourceStream(resourceName);
        if (source == null)
            throw new InvalidOperationException($"Missing embedded branding resource '{resourceName}'.");
        using FileStream output = new(destination, FileMode.Create, FileAccess.Write, FileShare.None);
        source.CopyTo(output);
    }
}
