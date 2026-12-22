// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering;

/// <summary>Source 2D image layout converted into a 6-face <see cref="Cubemap"/>.</summary>
public enum CubemapSourceLayout
{
    Auto = 0,
    Equirectangular = 1,
    HorizontalStrip = 2,
    VerticalStrip = 3,
    HorizontalCross = 4,
    VerticalCross = 5,
}

/// <summary>Mip-chain convolution mode used when generating cubemap mips.</summary>
public enum CubemapConvolutionMode
{
    None = 0,
    Specular = 1,
    Diffuse = 2,
}

/// <summary>
/// Converts 2D panoramic / 6-face images (or captured scene faces) into mipmapped HDR
/// <see cref="Cubemap"/> assets with GGX importance-sampled specular prefiltering.
/// </summary>
public static class CubemapPrefilter
{
    private const float MaxHalfRadiant = 65000f;

    /// <summary>
    /// Direction vector on cubemap face <paramref name="face"/> (0=+X, 1=-X, 2=+Y, 3=-Y, 4=+Z, 5=-Z)
    /// for normalized face coordinates <paramref name="u"/> and <paramref name="v"/> in [-1, 1].
    /// Matches OpenGL / Vulkan / D3D12 / Unity cubemap orientation and <see cref="ReflectionProbe"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Float3 FaceDirection(int face, float u, float v)
    {
        Float3 dir = face switch
        {
            0 => new Float3(1f, -v, -u),   // +X
            1 => new Float3(-1f, -v, u),   // -X
            2 => new Float3(u, 1f, v),     // +Y
            3 => new Float3(u, -1f, -v),   // -Y
            4 => new Float3(u, -v, 1f),    // +Z
            _ => new Float3(-u, -v, -1f),  // -Z
        };
        return Float3.Normalize(dir);
    }

    /// <summary>Rotate a direction around the world Y axis by <paramref name="radians"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Float3 RotateAroundY(Float3 dir, float radians)
    {
        if (MathF.Abs(radians) <= 1e-6f)
            return dir;
        float c = MathF.Cos(radians);
        float s = MathF.Sin(radians);
        return new Float3(dir.X * c - dir.Z * s, dir.Y, dir.X * s + dir.Z * c);
    }

    /// <summary>Infer cubemap source layout from 2D image dimensions.</summary>
    public static CubemapSourceLayout DetectLayout(int width, int height)
    {
        if (width <= 0 || height <= 0)
            return CubemapSourceLayout.Equirectangular;
        if (width == height * 6)
            return CubemapSourceLayout.HorizontalStrip;
        if (height == width * 6)
            return CubemapSourceLayout.VerticalStrip;
        if (width * 3 == height * 4)
            return CubemapSourceLayout.HorizontalCross;
        if (width * 4 == height * 3)
            return CubemapSourceLayout.VerticalCross;
        return CubemapSourceLayout.Equirectangular;
    }

    /// <summary>
    /// Build a <see cref="Cubemap"/> from a linear RGBA32F 2D image (equirectangular, cross, or strip).
    /// </summary>
    public static Cubemap BuildFromLinearImage(
        float[] rgbaLinear,
        int srcWidth,
        int srcHeight,
        uint faceSize,
        CubemapSourceLayout layout = CubemapSourceLayout.Auto,
        CubemapConvolutionMode convolution = CubemapConvolutionMode.Specular,
        bool mipChain = true,
        float hdrMultiplier = 1f,
        float rotationDegreesY = 0f,
        int sampleCount = 64)
    {
        ArgumentNullException.ThrowIfNull(rgbaLinear);
        if (srcWidth <= 0 || srcHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(srcWidth), "Source dimensions must be positive.");
        if (rgbaLinear.Length < checked(srcWidth * srcHeight * 4))
            throw new ArgumentException("Linear RGBA buffer is smaller than srcWidth * srcHeight * 4.", nameof(rgbaLinear));

        CubemapSourceLayout resolved = layout == CubemapSourceLayout.Auto ? DetectLayout(srcWidth, srcHeight) : layout;
        Float3[][] mip0Faces = ExtractMip0Faces(rgbaLinear, srcWidth, srcHeight, faceSize, resolved, hdrMultiplier, rotationDegreesY);
        return BuildFromFaces(mip0Faces, faceSize, convolution, mipChain, sampleCount);
    }

    /// <summary>
    /// Build a <see cref="Cubemap"/> from 6 already-extracted linear RGB face arrays (each of length faceSize * faceSize).
    /// </summary>
    public static Cubemap BuildFromFaces(
        Float3[][] mip0Faces,
        uint faceSize,
        CubemapConvolutionMode convolution = CubemapConvolutionMode.Specular,
        bool mipChain = true,
        int sampleCount = 64)
    {
        ArgumentNullException.ThrowIfNull(mip0Faces);
        if (mip0Faces.Length != 6)
            throw new ArgumentException("Expected exactly 6 cubemap faces.", nameof(mip0Faces));

        var cube = new Cubemap(faceSize, mipChain, TextureImageFormat.Short4);
        PopulateCubemapFromFaces(cube, mip0Faces, convolution, sampleCount);
        return cube;
    }

    /// <summary>
    /// Populate an existing <see cref="Cubemap"/> with mip 0 faces and optional GGX / diffuse / box-filtered mip chain.
    /// </summary>
    public static void PopulateCubemapFromFaces(
        Cubemap target,
        Float3[][] mip0Faces,
        CubemapConvolutionMode convolution = CubemapConvolutionMode.Specular,
        int sampleCount = 64)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(mip0Faces);
        if (mip0Faces.Length != 6)
            throw new ArgumentException("Expected exactly 6 cubemap faces.", nameof(mip0Faces));

        uint baseSize = target.Size;
        int mipLevels = target.MipLevels;
        int clampedSamples = Math.Clamp(sampleCount, 8, 256);

        // Build a fast box-filtered mip pyramid of the source environment first.
        // Used both when convolution == None and for filtered solid-angle lookup during GGX prefiltering.
        Float3[][][] pyramid = BuildBoxMipPyramid(mip0Faces, baseSize, mipLevels);

        for (int mip = 0; mip < mipLevels; mip++)
        {
            int size = (int)target.MipSize(mip);
            Float3[][] mipFaces;
            if (mip == 0 || convolution == CubemapConvolutionMode.None)
            {
                mipFaces = pyramid[mip];
            }
            else if (convolution == CubemapConvolutionMode.Diffuse)
            {
                mipFaces = ConvolveDiffuseMip(pyramid, (int)baseSize, mipLevels, size, Math.Min(clampedSamples, 64));
            }
            else
            {
                float roughness = mipLevels > 1 ? mip / (float)(mipLevels - 1) : 0f;
                mipFaces = ConvolveGgXMip(pyramid, (int)baseSize, mipLevels, size, roughness, clampedSamples);
            }

            UploadMipLevel(target, mip, size, mipFaces);
        }
    }

    private static Float3[][] ExtractMip0Faces(
        float[] rgba,
        int srcWidth,
        int srcHeight,
        uint faceSize,
        CubemapSourceLayout layout,
        float hdrMultiplier,
        float rotationDegreesY)
    {
        int s = (int)faceSize;
        var faces = new Float3[6][];
        float rotRad = rotationDegreesY * (MathF.PI / 180f);
        float mult = float.IsFinite(hdrMultiplier) && hdrMultiplier >= 0f ? hdrMultiplier : 1f;

        if (layout == CubemapSourceLayout.Equirectangular)
        {
            Parallel.For(0, 6, face =>
            {
                var dst = new Float3[s * s];
                float invS = 1f / s;
                for (int y = 0; y < s; y++)
                {
                    float v = ((y + 0.5f) * invS) * 2f - 1f;
                    int rowOffset = y * s;
                    for (int x = 0; x < s; x++)
                    {
                        float u = ((x + 0.5f) * invS) * 2f - 1f;
                        Float3 dir = FaceDirection(face, u, v);
                        if (MathF.Abs(rotRad) > 1e-6f)
                            dir = RotateAroundY(dir, rotRad);
                        dst[rowOffset + x] = SampleEquirectangular(rgba, srcWidth, srcHeight, dir) * mult;
                    }
                }
                faces[face] = dst;
            });
            return faces;
        }

        // Cross / strip extraction: locate each face's tile rectangle (tx, ty) in tile grid.
        int gridCols, gridRows;
        (int col, int row)[] tiles;
        switch (layout)
        {
            case CubemapSourceLayout.HorizontalStrip:
                gridCols = 6; gridRows = 1;
                tiles = [(0, 0), (1, 0), (2, 0), (3, 0), (4, 0), (5, 0)];
                break;
            case CubemapSourceLayout.VerticalStrip:
                gridCols = 1; gridRows = 6;
                tiles = [(0, 0), (0, 1), (0, 2), (0, 3), (0, 4), (0, 5)];
                break;
            case CubemapSourceLayout.HorizontalCross:
                // Standard horizontal cross:
                //      [+Y]
                // [-X] [+Z] [+X] [-Z]
                //      [-Y]
                gridCols = 4; gridRows = 3;
                tiles = [(2, 1), (0, 1), (1, 0), (1, 2), (1, 1), (3, 1)];
                break;
            default: // VerticalCross
                // Standard vertical cross:
                //      [+Y]
                // [-X] [+Z] [+X]
                //      [-Y]
                //      [-Z]
                gridCols = 3; gridRows = 4;
                tiles = [(2, 1), (0, 1), (1, 0), (1, 2), (1, 1), (1, 3)];
                break;
        }

        int tileW = Math.Max(1, srcWidth / gridCols);
        int tileH = Math.Max(1, srcHeight / gridRows);

        // Extract raw faces directly at faceSize, then apply optional Y rotation by resampling cubemap if requested.
        var extracted = new Float3[6][];
        Parallel.For(0, 6, face =>
        {
            var dst = new Float3[s * s];
            int baseX = tiles[face].col * tileW;
            int baseY = tiles[face].row * tileH;
            float invS = 1f / s;
            for (int y = 0; y < s; y++)
            {
                float fy = (y + 0.5f) * invS * tileH - 0.5f;
                int y0 = Math.Clamp((int)MathF.Floor(fy), 0, tileH - 1);
                int y1 = Math.Clamp(y0 + 1, 0, tileH - 1);
                float ty = Math.Clamp(fy - y0, 0f, 1f);
                int rowOffset = y * s;

                for (int x = 0; x < s; x++)
                {
                    float fx = (x + 0.5f) * invS * tileW - 0.5f;
                    int x0 = Math.Clamp((int)MathF.Floor(fx), 0, tileW - 1);
                    int x1 = Math.Clamp(x0 + 1, 0, tileW - 1);
                    float tx = Math.Clamp(fx - x0, 0f, 1f);

                    Float3 c00 = ReadRgb(rgba, srcWidth, baseX + x0, baseY + y0);
                    Float3 c10 = ReadRgb(rgba, srcWidth, baseX + x1, baseY + y0);
                    Float3 c01 = ReadRgb(rgba, srcWidth, baseX + x0, baseY + y1);
                    Float3 c11 = ReadRgb(rgba, srcWidth, baseX + x1, baseY + y1);
                    Float3 top = c00 * (1f - tx) + c10 * tx;
                    Float3 bot = c01 * (1f - tx) + c11 * tx;
                    dst[rowOffset + x] = (top * (1f - ty) + bot * ty) * mult;
                }
            }
            extracted[face] = dst;
        });

        if (MathF.Abs(rotRad) <= 1e-6f)
            return extracted;

        Parallel.For(0, 6, face =>
        {
            var dst = new Float3[s * s];
            float invS = 1f / s;
            for (int y = 0; y < s; y++)
            {
                float v = ((y + 0.5f) * invS) * 2f - 1f;
                int rowOffset = y * s;
                for (int x = 0; x < s; x++)
                {
                    float u = ((x + 0.5f) * invS) * 2f - 1f;
                    Float3 dir = RotateAroundY(FaceDirection(face, u, v), rotRad);
                    dst[rowOffset + x] = SampleCubemapFaceBilinear(extracted, s, dir);
                }
            }
            faces[face] = dst;
        });
        return faces;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Float3 ReadRgb(float[] rgba, int width, int x, int y)
    {
        int idx = (y * width + x) * 4;
        return new Float3(
            SanitizeChannel(rgba[idx + 0]),
            SanitizeChannel(rgba[idx + 1]),
            SanitizeChannel(rgba[idx + 2]));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float SanitizeChannel(float value)
        => float.IsFinite(value) ? Math.Clamp(value, 0f, MaxHalfRadiant) : 0f;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Float3 SampleEquirectangular(float[] rgba, int width, int height, Float3 dir)
    {
        float u = MathF.Atan2(dir.X, dir.Z) / (2f * MathF.PI) + 0.5f;
        float v = MathF.Acos(Math.Clamp(dir.Y, -1f, 1f)) / MathF.PI;

        float fx = u * width - 0.5f;
        float fy = v * height - 0.5f;

        int x0 = (int)MathF.Floor(fx);
        int y0 = (int)MathF.Floor(fy);
        float tx = fx - x0;
        float ty = fy - y0;

        int ix0 = ((x0 % width) + width) % width;
        int ix1 = (ix0 + 1) % width;
        int iy0 = Math.Clamp(y0, 0, height - 1);
        int iy1 = Math.Clamp(y0 + 1, 0, height - 1);

        Float3 c00 = ReadRgb(rgba, width, ix0, iy0);
        Float3 c10 = ReadRgb(rgba, width, ix1, iy0);
        Float3 c01 = ReadRgb(rgba, width, ix0, iy1);
        Float3 c11 = ReadRgb(rgba, width, ix1, iy1);

        Float3 top = c00 * (1f - tx) + c10 * tx;
        Float3 bot = c01 * (1f - tx) + c11 * tx;
        return top * (1f - ty) + bot * ty;
    }

    private static Float3[][][] BuildBoxMipPyramid(Float3[][] mip0Faces, uint baseSize, int mipLevels)
    {
        var pyramid = new Float3[mipLevels][][];
        pyramid[0] = mip0Faces;

        int prevSize = (int)baseSize;
        for (int mip = 1; mip < mipLevels; mip++)
        {
            int curSize = Math.Max(1, prevSize >> 1);
            var level = new Float3[6][];
            Float3[][] prev = pyramid[mip - 1];
            int pSize = prevSize;

            for (int face = 0; face < 6; face++)
            {
                var dst = new Float3[curSize * curSize];
                Float3[] src = prev[face];
                for (int y = 0; y < curSize; y++)
                {
                    int sy0 = Math.Min(y * 2, pSize - 1);
                    int sy1 = Math.Min(sy0 + 1, pSize - 1);
                    int rowDst = y * curSize;
                    for (int x = 0; x < curSize; x++)
                    {
                        int sx0 = Math.Min(x * 2, pSize - 1);
                        int sx1 = Math.Min(sx0 + 1, pSize - 1);
                        Float3 sum = src[sy0 * pSize + sx0]
                                   + src[sy0 * pSize + sx1]
                                   + src[sy1 * pSize + sx0]
                                   + src[sy1 * pSize + sx1];
                        dst[rowDst + x] = sum * 0.25f;
                    }
                }
                level[face] = dst;
            }
            pyramid[mip] = level;
            prevSize = curSize;
        }
        return pyramid;
    }

    private static Float3[][] ConvolveGgXMip(
        Float3[][][] pyramid,
        int baseSize,
        int mipLevels,
        int size,
        float roughness,
        int sampleCount)
    {
        var result = new Float3[6][];
        float alpha = MathF.Max(roughness * roughness, 0.001f);
        float a2 = alpha * alpha;
        float saTexel = 4f * MathF.PI / (6f * baseSize * baseSize);

        Parallel.For(0, 6, face =>
        {
            var dst = new Float3[size * size];
            float invSize = 1f / size;

            for (int y = 0; y < size; y++)
            {
                float v = ((y + 0.5f) * invSize) * 2f - 1f;
                int rowOffset = y * size;
                for (int x = 0; x < size; x++)
                {
                    float u = ((x + 0.5f) * invSize) * 2f - 1f;
                    Float3 N = FaceDirection(face, u, v);
                    Float3 up = MathF.Abs(N.Z) < 0.999f ? new Float3(0f, 0f, 1f) : new Float3(1f, 0f, 0f);
                    Float3 tangent = Float3.Normalize(Float3.Cross(up, N));
                    Float3 bitangent = Float3.Cross(N, tangent);

                    Float3 accum = Float3.Zero;
                    float totalWeight = 0f;

                    for (int i = 0; i < sampleCount; i++)
                    {
                        Float2 xi = Hammersley(i, sampleCount);
                        float phi = 2f * MathF.PI * xi.X;
                        float cosTheta = MathF.Sqrt((1f - xi.Y) / (1f + (a2 - 1f) * xi.Y));
                        float sinTheta = MathF.Sqrt(MathF.Max(0f, 1f - cosTheta * cosTheta));

                        Float3 H = tangent * (MathF.Cos(phi) * sinTheta)
                                 + bitangent * (MathF.Sin(phi) * sinTheta)
                                 + N * cosTheta;
                        H = Float3.Normalize(H);

                        float NdotH = MathF.Max(Float3.Dot(N, H), 0f);
                        Float3 L = Float3.Normalize(H * (2f * NdotH) - N);
                        float NdotL = Float3.Dot(N, L);
                        if (NdotL <= 0f)
                            continue;

                        // Filtered importance sampling mip bias eliminates bright HDR sun aliasing.
                        float denom = NdotH * NdotH * (a2 - 1f) + 1f;
                        float D = a2 / (MathF.PI * denom * denom + 1e-6f);
                        float pdf = (D * NdotH) / (4f * MathF.Max(NdotH, 1e-4f)) + 1e-4f;
                        float saSample = 1f / (sampleCount * pdf + 1e-6f);
                        float mipF = roughness <= 0.001f ? 0f : 0.5f * MathF.Log2(MathF.Max(saSample / saTexel, 1f));
                        int sampleMip = Math.Clamp((int)MathF.Round(mipF), 0, mipLevels - 1);
                        int sampleSize = Math.Max(1, baseSize >> sampleMip);

                        accum += SampleCubemapFaceBilinear(pyramid[sampleMip], sampleSize, L) * NdotL;
                        totalWeight += NdotL;
                    }

                    dst[rowOffset + x] = totalWeight > 1e-6f
                        ? accum * (1f / totalWeight)
                        : SampleCubemapFaceBilinear(pyramid[0], baseSize, N);
                }
            }
            result[face] = dst;
        });

        return result;
    }

    private static Float3[][] ConvolveDiffuseMip(
        Float3[][][] pyramid,
        int baseSize,
        int mipLevels,
        int size,
        int sampleCount)
    {
        var result = new Float3[6][];
        int srcMip = Math.Clamp(mipLevels - 3, 0, mipLevels - 1);
        int srcSize = Math.Max(1, baseSize >> srcMip);
        Float3[][] srcFaces = pyramid[srcMip];

        Parallel.For(0, 6, face =>
        {
            var dst = new Float3[size * size];
            float invSize = 1f / size;

            for (int y = 0; y < size; y++)
            {
                float v = ((y + 0.5f) * invSize) * 2f - 1f;
                int rowOffset = y * size;
                for (int x = 0; x < size; x++)
                {
                    float u = ((x + 0.5f) * invSize) * 2f - 1f;
                    Float3 N = FaceDirection(face, u, v);
                    Float3 up = MathF.Abs(N.Z) < 0.999f ? new Float3(0f, 0f, 1f) : new Float3(1f, 0f, 0f);
                    Float3 tangent = Float3.Normalize(Float3.Cross(up, N));
                    Float3 bitangent = Float3.Cross(N, tangent);

                    Float3 accum = Float3.Zero;
                    for (int i = 0; i < sampleCount; i++)
                    {
                        Float2 xi = Hammersley(i, sampleCount);
                        float phi = 2f * MathF.PI * xi.X;
                        float cosTheta = MathF.Sqrt(1f - xi.Y);
                        float sinTheta = MathF.Sqrt(xi.Y);
                        Float3 L = tangent * (MathF.Cos(phi) * sinTheta)
                                 + bitangent * (MathF.Sin(phi) * sinTheta)
                                 + N * cosTheta;
                        accum += SampleCubemapFaceBilinear(srcFaces, srcSize, L);
                    }
                    dst[rowOffset + x] = accum * (1f / sampleCount);
                }
            }
            result[face] = dst;
        });

        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Float3 SampleCubemapFaceBilinear(Float3[][] faces, int size, Float3 dir)
    {
        float ax = MathF.Abs(dir.X);
        float ay = MathF.Abs(dir.Y);
        float az = MathF.Abs(dir.Z);

        int face;
        float sc, tc, ma;
        if (ax >= ay && ax >= az)
        {
            ma = ax;
            if (dir.X > 0f) { face = 0; sc = -dir.Z; tc = -dir.Y; }
            else { face = 1; sc = dir.Z; tc = -dir.Y; }
        }
        else if (ay >= ax && ay >= az)
        {
            ma = ay;
            if (dir.Y > 0f) { face = 2; sc = dir.X; tc = dir.Z; }
            else { face = 3; sc = dir.X; tc = -dir.Z; }
        }
        else
        {
            ma = az;
            if (dir.Z > 0f) { face = 4; sc = dir.X; tc = -dir.Y; }
            else { face = 5; sc = -dir.X; tc = -dir.Y; }
        }

        float invMa = ma > 1e-8f ? 0.5f / ma : 0f;
        float u = sc * invMa + 0.5f;
        float v = tc * invMa + 0.5f;

        float fx = u * size - 0.5f;
        float fy = v * size - 0.5f;
        int x0 = Math.Clamp((int)MathF.Floor(fx), 0, size - 1);
        int y0 = Math.Clamp((int)MathF.Floor(fy), 0, size - 1);
        int x1 = Math.Clamp(x0 + 1, 0, size - 1);
        int y1 = Math.Clamp(y0 + 1, 0, size - 1);
        float tx = Math.Clamp(fx - x0, 0f, 1f);
        float ty = Math.Clamp(fy - y0, 0f, 1f);

        Float3[] data = faces[face];
        Float3 c00 = data[y0 * size + x0];
        Float3 c10 = data[y0 * size + x1];
        Float3 c01 = data[y1 * size + x0];
        Float3 c11 = data[y1 * size + x1];
        Float3 top = c00 * (1f - tx) + c10 * tx;
        Float3 bot = c01 * (1f - tx) + c11 * tx;
        return top * (1f - ty) + bot * ty;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Float2 Hammersley(int i, int n)
    {
        uint bits = (uint)i;
        bits = (bits << 16) | (bits >> 16);
        bits = ((bits & 0x55555555u) << 1) | ((bits & 0xAAAAAAAAu) >> 1);
        bits = ((bits & 0x33333333u) << 2) | ((bits & 0xCCCCCCCCu) >> 2);
        bits = ((bits & 0x0F0F0F0Fu) << 4) | ((bits & 0xF0F0F0F0u) >> 4);
        bits = ((bits & 0x00FF00FFu) << 8) | ((bits & 0xFF00FF00u) >> 8);
        return new Float2((float)i / n, bits * 2.3283064365386963e-10f);
    }

    private static void UploadMipLevel(Cubemap target, int mip, int size, Float3[][] mipFaces)
    {
        int texelCount = size * size;
        Half one = (Half)1f;
        for (int face = 0; face < 6; face++)
        {
            Float3[] src = mipFaces[face];
            var halfData = new Half[texelCount * 4];
            for (int i = 0; i < texelCount; i++)
            {
                Float3 c = src[i];
                int o = i * 4;
                halfData[o + 0] = (Half)SanitizeChannel(c.X);
                halfData[o + 1] = (Half)SanitizeChannel(c.Y);
                halfData[o + 2] = (Half)SanitizeChannel(c.Z);
                halfData[o + 3] = one;
            }
            target.SetFaceData(face, halfData.AsMemory(), mip);
            byte[] rawBytes = MemoryMarshal.AsBytes(halfData.AsSpan()).ToArray();
            target.CacheImportedFaceBytes(face, mip, rawBytes);
        }
    }
}
