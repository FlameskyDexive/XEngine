using System;

namespace XEngine.Editor.Core;

internal static class GameViewScreenshotColorSpace
{
    private static readonly byte[] LinearToDisplay = CreateLinearToDisplayTable();

    /// <summary>Camera readback is raw UNORM. PNG consumers need display RGB, regardless of
    /// whether a tonemapper already encoded the camera output. Alpha is handled downstream.</summary>
    internal static void PrepareCapturedRgbInPlace(byte[] rgba, bool srgb)
    {
        ArgumentNullException.ThrowIfNull(rgba);
        if ((rgba.Length & 3) != 0)
            throw new ArgumentException("RGBA data length must be a multiple of four.", nameof(rgba));
        if (srgb) return;
        for (int i = 0; i < rgba.Length; i += 4)
        {
            rgba[i] = LinearToDisplay[rgba[i]];
            rgba[i + 1] = LinearToDisplay[rgba[i + 1]];
            rgba[i + 2] = LinearToDisplay[rgba[i + 2]];
        }
    }

    private static byte[] CreateLinearToDisplayTable()
    {
        var table = new byte[256];
        for (int i = 0; i < table.Length; i++)
        {
            double linear = i / 255d;
            double display = linear <= .0031308 ? linear * 12.92 : 1.055 * Math.Pow(linear, 1 / 2.4) - .055;
            table[i] = (byte)Math.Round(display * 255);
        }
        return table;
    }

    internal static void PreserveDisplayReferredRgbAndMakeOpaqueInPlace(byte[] rgba)
    {
        ArgumentNullException.ThrowIfNull(rgba);
        if ((rgba.Length & 3) != 0)
            throw new ArgumentException("RGBA data length must be a multiple of four.", nameof(rgba));

        for (int i = 0; i < rgba.Length; i += 4)
            rgba[i + 3] = 255;
    }
}
