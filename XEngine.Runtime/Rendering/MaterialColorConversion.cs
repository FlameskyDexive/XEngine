// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Runtime.CompilerServices;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering;

internal static class MaterialColorConversion
{
    /// <summary>Unity7's observed ordinary Color curve, including values above one.
    /// Alpha is linear and passes through unchanged.</summary>
    [HotPath]
    internal static Color DecodeSrgb(Color value) => new(
        DecodeChannel(value.R), DecodeChannel(value.G), DecodeChannel(value.B), value.A);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float DecodeChannel(float value)
    {
        if (value <= .04045f) return value / 12.92f;
        if (value < 1f) return MathF.Pow((value + .055f) / 1.055f, 2.4f);
        return MathF.Pow(value, 2.2f);
    }
}
