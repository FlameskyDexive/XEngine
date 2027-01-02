using System;

namespace XEngine.Runtime.Capture;

internal static class CaptureColorSpace
{
    // Fixed-step movie exports hash the original pixels, independent of PNG filters.
    // Use Windows system acceleration without introducing a native crypto dependency on mobile.
    internal static string PixelDigest(ReadOnlySpan<byte> rgba)
    {
        Span<byte> digest = stackalloc byte[PortableSha256.DigestLength];
        if (OperatingSystem.IsWindows())
            System.Security.Cryptography.SHA256.HashData(rgba, digest);
        else
            PortableSha256.HashData(rgba, digest);
        return Convert.ToHexStringLower(digest);
    }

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

}
