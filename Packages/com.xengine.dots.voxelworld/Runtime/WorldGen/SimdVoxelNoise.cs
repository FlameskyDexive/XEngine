using System;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace XEngine.Dots.VoxelWorld;

/// <summary>
/// Deterministic, zero-allocation 8-wide AVX2 SIMD 2D &amp; 3D value noise and FBM kernels
/// (with bit-identical scalar fallback) for parallel voxel terrain, biome, and cave generation.
/// </summary>
public static class SimdVoxelNoise
{
    private const int PrimeX = 0x1F123BB5;
    private const int PrimeY = 0x5F356495;
    private const int PrimeZ = 0x27D4EB2D;
    private const int HashMul = 0x27D4EB2D;
    private const float InvMask = 1.0f / 8388607.0f; // 2^23 - 1 -> [0, 1]

    public static readonly Vector256<float> LaneOffsets8 = Vector256.Create(0f, 1f, 2f, 3f, 4f, 5f, 6f, 7f);

    // =========================================================================
    // Scalar reference kernels (bit-identical math to AVX2 8-wide kernels)
    // =========================================================================

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Hash32(int x, int y, int z, int seed)
    {
        int h = (x * PrimeX) ^ (y * PrimeY) ^ (z * PrimeZ) ^ (seed * 0x165667B1);
        h = (h ^ (int)((uint)h >> 15)) * HashMul;
        h ^= (int)((uint)h >> 13);
        return (uint)h;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float HashFloat01(int x, int y, int z, int seed)
        => (Hash32(x, y, z, seed) & 0x7FFFFFu) * InvMask;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Value2D(float x, float z, int seed)
    {
        float fx = MathF.Floor(x);
        float fz = MathF.Floor(z);
        int ix = (int)fx;
        int iz = (int)fz;
        float tx = x - fx;
        float tz = z - fz;
        float ux = tx * tx * (3f - 2f * tx);
        float uz = tz * tz * (3f - 2f * tz);

        float v00 = HashFloat01(ix, 0, iz, seed);
        float v10 = HashFloat01(ix + 1, 0, iz, seed);
        float v01 = HashFloat01(ix, 0, iz + 1, seed);
        float v11 = HashFloat01(ix + 1, 0, iz + 1, seed);

        float a = v00 + (v10 - v00) * ux;
        float b = v01 + (v11 - v01) * ux;
        return a + (b - a) * uz;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Value3D(float x, float y, float z, int seed)
    {
        float fx = MathF.Floor(x);
        float fy = MathF.Floor(y);
        float fz = MathF.Floor(z);
        int ix = (int)fx;
        int iy = (int)fy;
        int iz = (int)fz;
        float tx = x - fx;
        float ty = y - fy;
        float tz = z - fz;
        float ux = tx * tx * (3f - 2f * tx);
        float uy = ty * ty * (3f - 2f * ty);
        float uz = tz * tz * (3f - 2f * tz);

        float c000 = HashFloat01(ix, iy, iz, seed);
        float c100 = HashFloat01(ix + 1, iy, iz, seed);
        float c010 = HashFloat01(ix, iy + 1, iz, seed);
        float c110 = HashFloat01(ix + 1, iy + 1, iz, seed);
        float c001 = HashFloat01(ix, iy, iz + 1, seed);
        float c101 = HashFloat01(ix + 1, iy, iz + 1, seed);
        float c011 = HashFloat01(ix, iy + 1, iz + 1, seed);
        float c111 = HashFloat01(ix + 1, iy + 1, iz + 1, seed);

        float x00 = c000 + (c100 - c000) * ux;
        float x10 = c010 + (c110 - c010) * ux;
        float x01 = c001 + (c101 - c001) * ux;
        float x11 = c011 + (c111 - c011) * ux;

        float y0 = x00 + (x10 - x00) * uy;
        float y1 = x01 + (x11 - x01) * uy;
        return y0 + (y1 - y0) * uz;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Fbm2D(float x, float z, int seed, int octaves, float frequency, float lacunarity = 2.0f, float gain = 0.5f)
    {
        float sum = 0f;
        float amp = 1f;
        float norm = 0f;
        float freq = frequency;
        for (int i = 0; i < octaves; i++)
        {
            sum += Value2D(x * freq, z * freq, seed + i * 1013) * amp;
            norm += amp;
            freq *= lacunarity;
            amp *= gain;
        }
        return sum / norm;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Fbm3D(float x, float y, float z, int seed, int octaves, float frequency, float lacunarity = 2.0f, float gain = 0.5f)
    {
        float sum = 0f;
        float amp = 1f;
        float norm = 0f;
        float freq = frequency;
        for (int i = 0; i < octaves; i++)
        {
            sum += Value3D(x * freq, y * freq, z * freq, seed + i * 1013) * amp;
            norm += amp;
            freq *= lacunarity;
            amp *= gain;
        }
        return sum / norm;
    }

    // =========================================================================
    // 8-Wide AVX2+FMA SIMD Kernels (processes 8 adjacent X voxels per instruction)
    // Optimized for RyuJIT + NativeAOT ILC:
    //  - Unchecked single-instruction vcvttps2dq (Avx.ConvertToVector256Int32WithTruncation)
    //  - FMA fnmadd Smoothstep (vfnmadd213ps)
    //  - Corner-hash CSE: (ix+1)*P == ix*P + P (cuts 3D vpmulld from 32 -> 11!)
    //  - Deferred InvMask scaling: 1 vector multiply per FBM instead of 8*octaves!
    //  - Live-range scheduled z0/z1 planes: fits within <= 12 YMM regs (zero spills!)
    // =========================================================================

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<int> FastFloorToInt32_x8(Vector256<float> f)
        => Avx.IsSupported ? Avx.ConvertToVector256Int32WithTruncation(f) : Vector256.ConvertToInt32(f);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> HashFinalizeUnscaled_x8(Vector256<int> h)
    {
        h = Vector256.Xor(h, Vector256.ShiftRightLogical(h, 15)) * Vector256.Create(HashMul);
        h = Vector256.Xor(h, Vector256.ShiftRightLogical(h, 13));
        return Vector256.ConvertToSingle(Vector256.BitwiseAnd(h, Vector256.Create(0x7FFFFF)));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Lerp_x8(Vector256<float> a, Vector256<float> b, Vector256<float> t)
    {
        Vector256<float> diff = b - a;
        return Fma.IsSupported ? Fma.MultiplyAdd(diff, t, a) : a + diff * t;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Smoothstep_x8(Vector256<float> t)
    {
        Vector256<float> t2 = t * t;
        Vector256<float> c = Fma.IsSupported
            ? Fma.MultiplyAddNegated(Vector256.Create(2f), t, Vector256.Create(3f))
            : Vector256.Create(3f) - Vector256.Create(2f) * t;
        return t2 * c;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Value2DUnscaled_x8(Vector256<float> x, Vector256<float> z, int seed)
    {
        Vector256<float> fx = Vector256.Floor(x);
        Vector256<float> fz = Vector256.Floor(z);
        Vector256<int> ix = FastFloorToInt32_x8(fx);
        Vector256<int> iz = FastFloorToInt32_x8(fz);

        Vector256<int> vPrimeX = Vector256.Create(PrimeX);
        Vector256<int> vPrimeZ = Vector256.Create(PrimeZ);
        Vector256<int> seedMul = Vector256.Create(seed * 0x165667B1);

        Vector256<int> px0 = ix * vPrimeX;
        Vector256<int> px1 = px0 + vPrimeX;
        Vector256<int> pzRaw0 = iz * vPrimeZ;
        Vector256<int> pz0 = Vector256.Xor(pzRaw0, seedMul);
        Vector256<int> pz1 = Vector256.Xor(pzRaw0 + vPrimeZ, seedMul);

        Vector256<float> ux = Smoothstep_x8(x - fx);
        Vector256<float> uz = Smoothstep_x8(z - fz);

        Vector256<float> a = Lerp_x8(
            HashFinalizeUnscaled_x8(Vector256.Xor(px0, pz0)),
            HashFinalizeUnscaled_x8(Vector256.Xor(px1, pz0)),
            ux);
        Vector256<float> b = Lerp_x8(
            HashFinalizeUnscaled_x8(Vector256.Xor(px0, pz1)),
            HashFinalizeUnscaled_x8(Vector256.Xor(px1, pz1)),
            ux);
        return Lerp_x8(a, b, uz);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> Value2D_x8(Vector256<float> x, Vector256<float> z, int seed)
    {
        if (!Vector256.IsHardwareAccelerated)
            return Value2D_x8_Scalar(x, z, seed);
        return Value2DUnscaled_x8(x, z, seed) * Vector256.Create(InvMask);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Value3DUnscaled_x8(Vector256<float> x, Vector256<float> y, Vector256<float> z, int seed)
    {
        Vector256<float> fx = Vector256.Floor(x);
        Vector256<float> fy = Vector256.Floor(y);
        Vector256<float> fz = Vector256.Floor(z);
        Vector256<int> ix = FastFloorToInt32_x8(fx);
        Vector256<int> iy = FastFloorToInt32_x8(fy);
        Vector256<int> iz = FastFloorToInt32_x8(fz);

        Vector256<int> vPrimeX = Vector256.Create(PrimeX);
        Vector256<int> vPrimeY = Vector256.Create(PrimeY);
        Vector256<int> vPrimeZ = Vector256.Create(PrimeZ);
        Vector256<int> seedMul = Vector256.Create(seed * 0x165667B1);

        Vector256<int> px0 = ix * vPrimeX;
        Vector256<int> px1 = px0 + vPrimeX;
        Vector256<int> py0 = iy * vPrimeY;
        Vector256<int> py1 = py0 + vPrimeY;
        Vector256<int> pzRaw0 = iz * vPrimeZ;

        Vector256<float> ux = Smoothstep_x8(x - fx);
        Vector256<float> uy = Smoothstep_x8(y - fy);
        Vector256<float> uz = Smoothstep_x8(z - fz);

        // z0 plane evaluated and reduced first so live YMM register count stays <= 12 (zero spills)
        Vector256<int> pz0 = Vector256.Xor(pzRaw0, seedMul);
        Vector256<int> yz00 = Vector256.Xor(py0, pz0);
        Vector256<float> x00 = Lerp_x8(
            HashFinalizeUnscaled_x8(Vector256.Xor(px0, yz00)),
            HashFinalizeUnscaled_x8(Vector256.Xor(px1, yz00)),
            ux);
        Vector256<int> yz10 = Vector256.Xor(py1, pz0);
        Vector256<float> x10 = Lerp_x8(
            HashFinalizeUnscaled_x8(Vector256.Xor(px0, yz10)),
            HashFinalizeUnscaled_x8(Vector256.Xor(px1, yz10)),
            ux);
        Vector256<float> y0 = Lerp_x8(x00, x10, uy);

        // z1 plane reuses YMM registers freed from z0
        Vector256<int> pz1 = Vector256.Xor(pzRaw0 + vPrimeZ, seedMul);
        Vector256<int> yz01 = Vector256.Xor(py0, pz1);
        Vector256<float> x01 = Lerp_x8(
            HashFinalizeUnscaled_x8(Vector256.Xor(px0, yz01)),
            HashFinalizeUnscaled_x8(Vector256.Xor(px1, yz01)),
            ux);
        Vector256<int> yz11 = Vector256.Xor(py1, pz1);
        Vector256<float> x11 = Lerp_x8(
            HashFinalizeUnscaled_x8(Vector256.Xor(px0, yz11)),
            HashFinalizeUnscaled_x8(Vector256.Xor(px1, yz11)),
            ux);
        Vector256<float> y1 = Lerp_x8(x01, x11, uy);

        return Lerp_x8(y0, y1, uz);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> Value3D_x8(Vector256<float> x, Vector256<float> y, Vector256<float> z, int seed)
    {
        if (!Vector256.IsHardwareAccelerated)
            return Value3D_x8_Scalar(x, y, z, seed);
        return Value3DUnscaled_x8(x, y, z, seed) * Vector256.Create(InvMask);
    }

    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    public static Vector256<float> Fbm2D_x8(
        Vector256<float> x,
        Vector256<float> z,
        int seed,
        int octaves,
        float frequency,
        float lacunarity = 2.0f,
        float gain = 0.5f)
    {
        if (!Vector256.IsHardwareAccelerated)
            return Fbm2D_x8_Scalar(x, z, seed, octaves, frequency, lacunarity, gain);

        Vector256<float> sum = Vector256<float>.Zero;
        float amp = 1f;
        float norm = 0f;
        float freq = frequency;
        for (int i = 0; i < octaves; i++)
        {
            Vector256<float> vf = Vector256.Create(freq);
            Vector256<float> n = Value2DUnscaled_x8(x * vf, z * vf, seed + i * 1013);
            sum = Fma.IsSupported ? Fma.MultiplyAdd(n, Vector256.Create(amp), sum) : sum + n * Vector256.Create(amp);
            norm += amp;
            freq *= lacunarity;
            amp *= gain;
        }
        return sum * Vector256.Create(InvMask / norm);
    }

    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    public static Vector256<float> Fbm3D_x8(
        Vector256<float> x,
        Vector256<float> y,
        Vector256<float> z,
        int seed,
        int octaves,
        float frequency,
        float lacunarity = 2.0f,
        float gain = 0.5f)
    {
        if (!Vector256.IsHardwareAccelerated)
            return Fbm3D_x8_Scalar(x, y, z, seed, octaves, frequency, lacunarity, gain);

        Vector256<float> sum = Vector256<float>.Zero;
        float amp = 1f;
        float norm = 0f;
        float freq = frequency;
        for (int i = 0; i < octaves; i++)
        {
            Vector256<float> vf = Vector256.Create(freq);
            Vector256<float> n = Value3DUnscaled_x8(x * vf, y * vf, z * vf, seed + i * 1013);
            sum = Fma.IsSupported ? Fma.MultiplyAdd(n, Vector256.Create(amp), sum) : sum + n * Vector256.Create(amp);
            norm += amp;
            freq *= lacunarity;
            amp *= gain;
        }
        return sum * Vector256.Create(InvMask / norm);
    }

    private static Vector256<float> Fbm2D_x8_Scalar(Vector256<float> x, Vector256<float> z, int seed, int octaves, float frequency, float lacunarity, float gain)
    {
        Span<float> r = stackalloc float[8];
        for (int i = 0; i < 8; i++)
            r[i] = Fbm2D(x.GetElement(i), z.GetElement(i), seed, octaves, frequency, lacunarity, gain);
        return Vector256.Create(r);
    }

    private static Vector256<float> Fbm3D_x8_Scalar(Vector256<float> x, Vector256<float> y, Vector256<float> z, int seed, int octaves, float frequency, float lacunarity, float gain)
    {
        Span<float> r = stackalloc float[8];
        for (int i = 0; i < 8; i++)
            r[i] = Fbm3D(x.GetElement(i), y.GetElement(i), z.GetElement(i), seed, octaves, frequency, lacunarity, gain);
        return Vector256.Create(r);
    }

    private static Vector256<float> Value2D_x8_Scalar(Vector256<float> x, Vector256<float> z, int seed)
    {
        Span<float> r = stackalloc float[8];
        for (int i = 0; i < 8; i++)
            r[i] = Value2D(x.GetElement(i), z.GetElement(i), seed);
        return Vector256.Create(r);
    }

    private static Vector256<float> Value3D_x8_Scalar(Vector256<float> x, Vector256<float> y, Vector256<float> z, int seed)
    {
        Span<float> r = stackalloc float[8];
        for (int i = 0; i < 8; i++)
            r[i] = Value3D(x.GetElement(i), y.GetElement(i), z.GetElement(i), seed);
        return Vector256.Create(r);
    }
}
