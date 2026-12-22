// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

namespace XEngine.Runtime.Rendering;

/// <summary>
/// Packs the integers that travel to shaders inside the RGBA32F light textures: BVH node links,
/// light type/flags, shadow slots and the cluster light list's offsets, counts and entries.
/// </summary>
/// <remarks>
/// A value is stored as <c>(value + <see cref="Bias"/>)</c> in the mantissa of a normal float, not
/// as its raw bit pattern. The raw pattern of a small integer is a denormal, and a GPU that
/// flushes denormals to zero on load (Mali-G610 on HarmonyOS) reads every small integer as 0:
/// there the per-fragment light BVH walk never followed a link and ran to its visit budget on every
/// fragment (2.1 s of GPU time per frame), and point lights read as unshadowed directional lights.
/// The shaders decode with <c>LBVH_DecodeInt</c> / <c>StandardDecodeInt</c>.
/// </remarks>
public static class LightDataEncoding
{
    /// <summary>Representable range is -<see cref="Bias"/> .. <see cref="Bias"/> - 1.</summary>
    public const int Bias = 1 << 22;

    // Exponent 127 gives 1.0 <= value < 2.0: never a denormal, NaN or infinity, and all 23
    // mantissa bits are kept exactly.
    private const int NormalExponent = 0x3F800000;
    private const int MantissaMask = 0x007FFFFF;

    public static float Encode(int value) =>
        BitConverter.Int32BitsToSingle(((value + Bias) & MantissaMask) | NormalExponent);

    public static int Decode(float stored) =>
        (BitConverter.SingleToInt32Bits(stored) & MantissaMask) - Bias;
}
