using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;
using XEngine.Collections;
using XEngine.Vector;

namespace XEngine.Mathematics;

/// <summary>SIMD capability reported by the active XEngine vector backend.</summary>
public enum SimdBackend : byte
{
    Scalar,
    Sse,
    Avx2,
    AdvSimd,
}

/// <summary>Portable platform labels used by the DOTS SIMD validation matrix.</summary>
public enum SimdPlatformBackend : byte
{
    Scalar,
    Sse,
    Avx2,
    AdvSimd,
    WasmSimd,
}

public readonly record struct SimdPlatformStatus(
    SimdPlatformBackend Backend,
    bool IsSupported,
    int FloatLaneWidth,
    bool IsActive);

/// <summary>Reports the same kernel capability matrix on desktop, ARM, and browser targets.</summary>
public static class SimdPlatformMatrix
{
    public static SimdPlatformBackend ActiveBackend
    {
        get
        {
            if (OperatingSystem.IsBrowser() && Vector128.IsHardwareAccelerated)
                return SimdPlatformBackend.WasmSimd;
            return SimdMath.ActiveBackend switch
            {
                SimdBackend.Avx2 => SimdPlatformBackend.Avx2,
                SimdBackend.Sse => SimdPlatformBackend.Sse,
                SimdBackend.AdvSimd => SimdPlatformBackend.AdvSimd,
                _ => SimdPlatformBackend.Scalar,
            };
        }
    }

    public static SimdPlatformStatus[] Describe()
    {
        SimdPlatformBackend active = ActiveBackend;
        return
        [
            new(SimdPlatformBackend.Scalar, true, 1, active == SimdPlatformBackend.Scalar),
            new(SimdPlatformBackend.Sse, SimdMath.ActiveBackend is SimdBackend.Sse or SimdBackend.Avx2, 4,
                active == SimdPlatformBackend.Sse),
            new(SimdPlatformBackend.Avx2, SimdMath.ActiveBackend == SimdBackend.Avx2, 8,
                active == SimdPlatformBackend.Avx2),
            new(SimdPlatformBackend.AdvSimd, SimdMath.ActiveBackend == SimdBackend.AdvSimd, 4,
                active == SimdPlatformBackend.AdvSimd),
            new(SimdPlatformBackend.WasmSimd, OperatingSystem.IsBrowser() && Vector128.IsHardwareAccelerated, 4,
                active == SimdPlatformBackend.WasmSimd),
        ];
    }
}

/// <summary>
/// Allocation-free SIMD batch kernels for DOTS simulation, transforms, frustum culling, and skinning.
/// All kernels target portable Vector256/Vector128 + FMA (SSE / AVX2 / AdvSimd / Wasm SIMD) with 0 B allocation.
/// </summary>
public static unsafe class SimdMath
{
    public static SimdBackend ActiveBackend => (SimdBackend)BatchMath.ActiveBackend;
    public const int SimdThreshold = BatchMath.SimdThreshold;

    public static int FloatLaneWidth => ActiveBackend switch
    {
        SimdBackend.Avx2 => 8,
        SimdBackend.Sse or SimdBackend.AdvSimd => 4,
        _ => 1,
    };

    // --- Core BatchMath forwards (all 10 kernels vectorized) ---
    public static void Add(ReadOnlySpan<Float3> left, ReadOnlySpan<Float3> right, Span<Float3> destination)
        => BatchMath.Add(left, right, destination);
    public static void Multiply(ReadOnlySpan<Float3> left, ReadOnlySpan<Float3> right, Span<Float3> destination)
        => BatchMath.Multiply(left, right, destination);
    public static void Normalize(ReadOnlySpan<Float3> source, Span<Float3> destination)
        => BatchMath.Normalize(source, destination);
    public static void NormalizeSafe(ReadOnlySpan<Float3> source, Float3 defaultValue, Span<Float3> destination)
        => BatchMath.NormalizeSafe(source, defaultValue, destination);
    public static void Dot(ReadOnlySpan<Float3> left, ReadOnlySpan<Float3> right, Span<float> destination)
        => BatchMath.Dot(left, right, destination);
    public static void Clamp(ReadOnlySpan<Float3> source, float min, float max, Span<Float3> destination)
        => BatchMath.Clamp(source, min, max, destination);
    public static void Saturate(ReadOnlySpan<Float3> source, Span<Float3> destination)
        => BatchMath.Saturate(source, destination);
    public static void TransformPoints(ReadOnlySpan<Float3> source, in Float4x4 matrix, Span<Float3> destination)
        => BatchMath.TransformPoints(source, matrix, destination);
    public static void TransformVectors(ReadOnlySpan<Float3> source, in Float4x4 matrix, Span<Float3> destination)
        => BatchMath.TransformVectors(source, matrix, destination);
    public static bool TryReduceAabb(ReadOnlySpan<Float3> points, out AABB bounds)
        => BatchMath.TryReduceAabb(points, out bounds);
    public static AABB ReduceAabb(ReadOnlySpan<Float3> points)
        => BatchMath.ReduceAabb(points);
    public static void SkinPositions(ReadOnlySpan<Float3> positions, ReadOnlySpan<Float4> weights,
        ReadOnlySpan<UInt4> boneIndices, ReadOnlySpan<Float4x4> boneMatrices, Span<Float3> destination)
        => BatchMath.SkinPositions(positions, weights, boneIndices, boneMatrices, destination);

    // =========================================================================
    // DOTS-Specific SIMD Kernels: Integration, Quaternion Rotate, Frustum Cull, SoA/AoSoA
    // =========================================================================

    /// <summary>In-place SIMD FMA integration: <c>positions[i] += velocities[i] * dt</c>.</summary>
    public static void IntegratePositionVelocity(Span<Float3> positions, ReadOnlySpan<Float3> velocities, float dt)
    {
        if (positions.Length != velocities.Length)
            throw new ArgumentException("Positions and velocities lengths must match.");
        Span<float> pf = MemoryMarshal.Cast<Float3, float>(positions);
        ReadOnlySpan<float> vf = MemoryMarshal.Cast<Float3, float>(velocities);
        int len = pf.Length;
        int i = 0;

        fixed (float* p = pf)
        fixed (float* v = vf)
        {
            if (Vector256.IsHardwareAccelerated)
            {
                Vector256<float> dtVec = Vector256.Create(dt);
                int limit = len - 8;
                for (; i <= limit; i += 8)
                {
                    Vector256<float> res = FmaMulAdd(Vector256.Load(v + i), dtVec, Vector256.Load(p + i));
                    res.Store(p + i);
                }
            }
            else if (Vector128.IsHardwareAccelerated)
            {
                Vector128<float> dtVec = Vector128.Create(dt);
                int limit = len - 4;
                for (; i <= limit; i += 4)
                {
                    Vector128<float> res = FmaMulAdd(Vector128.Load(v + i), dtVec, Vector128.Load(p + i));
                    res.Store(p + i);
                }
            }
            for (; i < len; i++) p[i] += v[i] * dt;
        }
    }

    /// <summary>Zero-shuffle 64B-aligned SoA SIMD FMA integration over <see cref="NativeSoA3"/>.</summary>
    public static void IntegratePositionVelocitySoA(NativeSoA3 positions, NativeSoA3 velocities, float dt)
    {
        if (positions.Length != velocities.Length)
            throw new ArgumentException("SoA lengths must match.");
        int padded = positions.PaddedLength;
        IntegrateFloatPlane(positions.PaddedX, velocities.PaddedX, padded, dt);
        IntegrateFloatPlane(positions.PaddedY, velocities.PaddedY, padded, dt);
        IntegrateFloatPlane(positions.PaddedZ, velocities.PaddedZ, padded, dt);
    }

    /// <summary>Zero-shuffle 8-lane AoSoA SIMD FMA integration over <see cref="Float3x8"/> blocks.</summary>
    public static void IntegratePositionVelocityAoSoA(Span<Float3x8> positions, ReadOnlySpan<Float3x8> velocities, float dt)
    {
        if (positions.Length != velocities.Length)
            throw new ArgumentException("AoSoA block counts must match.");
        if (Vector256.IsHardwareAccelerated)
        {
            Vector256<float> dtVec = Vector256.Create(dt);
            for (int b = 0; b < positions.Length; b++)
            {
                ref Float3x8 pb = ref positions[b];
                Float3x8 vb = velocities[b];
                pb.StoreX(FmaMulAdd(vb.LoadX(), dtVec, pb.LoadX()));
                pb.StoreY(FmaMulAdd(vb.LoadY(), dtVec, pb.LoadY()));
                pb.StoreZ(FmaMulAdd(vb.LoadZ(), dtVec, pb.LoadZ()));
            }
            return;
        }
        for (int b = 0; b < positions.Length; b++)
        {
            ref Float3x8 pb = ref positions[b];
            Float3x8 vb = velocities[b];
            for (int lane = 0; lane < 8; lane++)
            {
                pb.X[lane] += vb.X[lane] * dt;
                pb.Y[lane] += vb.Y[lane] * dt;
                pb.Z[lane] += vb.Z[lane] * dt;
            }
        }
    }

    /// <summary>Zero-shuffle SoA dot product over <see cref="NativeSoA3"/> streams.</summary>
    public static void DotSoA(NativeSoA3 left, NativeSoA3 right, Span<float> destination)
    {
        if (left.Length != right.Length || destination.Length < left.Length)
            throw new ArgumentException("SoA lengths must match.");
        int len = left.Length;
        int i = 0;
        fixed (float* lx = left.X)
        fixed (float* ly = left.Y)
        fixed (float* lz = left.Z)
        fixed (float* rx = right.X)
        fixed (float* ry = right.Y)
        fixed (float* rz = right.Z)
        fixed (float* dst = destination)
        {
            if (Vector256.IsHardwareAccelerated)
            {
                int limit = len - 8;
                for (; i <= limit; i += 8)
                {
                    Vector256<float> d = FmaMulAdd(Vector256.Load(lx + i), Vector256.Load(rx + i),
                        FmaMulAdd(Vector256.Load(ly + i), Vector256.Load(ry + i),
                        Vector256.Multiply(Vector256.Load(lz + i), Vector256.Load(rz + i))));
                    d.Store(dst + i);
                }
            }
            for (; i < len; i++)
                dst[i] = lx[i] * rx[i] + ly[i] * ry[i] + lz[i] * rz[i];
        }
    }

    /// <summary>
    /// SIMD batch quaternion rotation: <c>dst[i] = rotate(rotations[i], vectors[i])</c>,
    /// where quaternion layout is <c>(X, Y, Z, W)</c>.
    /// </summary>
    public static void QuaternionRotate(ReadOnlySpan<Float4> rotations, ReadOnlySpan<Float3> vectors, Span<Float3> destination)
    {
        if (rotations.Length != vectors.Length || destination.Length != vectors.Length)
            throw new ArgumentException("QuaternionRotate spans must have matching lengths.");

        int i = 0;
        fixed (Float4* rp = rotations)
        fixed (Float3* vp = vectors)
        fixed (Float3* dp = destination)
        {
            if (vectors.Length >= 16 && Vector256.IsHardwareAccelerated)
            {
                Vector256<float> two = Vector256.Create(2f);
                int limit = vectors.Length - 8;
                for (; i <= limit; i += 8)
                {
                    Vector256<float> qx = Vector256.Create(rp[i+0].X, rp[i+1].X, rp[i+2].X, rp[i+3].X, rp[i+4].X, rp[i+5].X, rp[i+6].X, rp[i+7].X);
                    Vector256<float> qy = Vector256.Create(rp[i+0].Y, rp[i+1].Y, rp[i+2].Y, rp[i+3].Y, rp[i+4].Y, rp[i+5].Y, rp[i+6].Y, rp[i+7].Y);
                    Vector256<float> qz = Vector256.Create(rp[i+0].Z, rp[i+1].Z, rp[i+2].Z, rp[i+3].Z, rp[i+4].Z, rp[i+5].Z, rp[i+6].Z, rp[i+7].Z);
                    Vector256<float> qw = Vector256.Create(rp[i+0].W, rp[i+1].W, rp[i+2].W, rp[i+3].W, rp[i+4].W, rp[i+5].W, rp[i+6].W, rp[i+7].W);

                    Vector256<float> vx = Vector256.Create(vp[i+0].X, vp[i+1].X, vp[i+2].X, vp[i+3].X, vp[i+4].X, vp[i+5].X, vp[i+6].X, vp[i+7].X);
                    Vector256<float> vy = Vector256.Create(vp[i+0].Y, vp[i+1].Y, vp[i+2].Y, vp[i+3].Y, vp[i+4].Y, vp[i+5].Y, vp[i+6].Y, vp[i+7].Y);
                    Vector256<float> vz = Vector256.Create(vp[i+0].Z, vp[i+1].Z, vp[i+2].Z, vp[i+3].Z, vp[i+4].Z, vp[i+5].Z, vp[i+6].Z, vp[i+7].Z);

                    // t = 2 * cross(q.xyz, v)
                    Vector256<float> tx = Vector256.Multiply(two, Vector256.Subtract(Vector256.Multiply(qy, vz), Vector256.Multiply(qz, vy)));
                    Vector256<float> ty = Vector256.Multiply(two, Vector256.Subtract(Vector256.Multiply(qz, vx), Vector256.Multiply(qx, vz)));
                    Vector256<float> tz = Vector256.Multiply(two, Vector256.Subtract(Vector256.Multiply(qx, vy), Vector256.Multiply(qy, vx)));

                    // v' = v + q.w * t + cross(q.xyz, t)
                    Vector256<float> ox = Vector256.Add(FmaMulAdd(qw, tx, vx), Vector256.Subtract(Vector256.Multiply(qy, tz), Vector256.Multiply(qz, ty)));
                    Vector256<float> oy = Vector256.Add(FmaMulAdd(qw, ty, vy), Vector256.Subtract(Vector256.Multiply(qz, tx), Vector256.Multiply(qx, tz)));
                    Vector256<float> oz = Vector256.Add(FmaMulAdd(qw, tz, vz), Vector256.Subtract(Vector256.Multiply(qx, ty), Vector256.Multiply(qy, tx)));

                    for (int lane = 0; lane < 8; lane++)
                        dp[i + lane] = new Float3(ox.GetElement(lane), oy.GetElement(lane), oz.GetElement(lane));
                }
            }

            for (; i < vectors.Length; i++)
            {
                Float4 q = rp[i];
                Float3 v = vp[i];
                float tx = 2f * (q.Y * v.Z - q.Z * v.Y);
                float ty = 2f * (q.Z * v.X - q.X * v.Z);
                float tz = 2f * (q.X * v.Y - q.Y * v.X);
                dp[i] = new Float3(
                    v.X + q.W * tx + (q.Y * tz - q.Z * ty),
                    v.Y + q.W * ty + (q.Z * tx - q.X * tz),
                    v.Z + q.W * tz + (q.X * ty - q.Y * tx));
            }
        }
    }

    /// <summary>
    /// 8-wide AVX2 / 4-wide SSE/NEON/Wasm SIMD frustum culling over center/extents AABBs against
    /// 6 half-space planes <c>(nx, ny, nz, d)</c>. Writes 1 (visible) or 0 (culled) into
    /// <paramref name="visibleFlags"/> and returns the total visible count.
    /// </summary>
    public static int CullAabbBatch(
        ReadOnlySpan<Float3> centers,
        ReadOnlySpan<Float3> extents,
        ReadOnlySpan<Float4> planes6,
        Span<byte> visibleFlags)
    {
        if (centers.Length != extents.Length || visibleFlags.Length < centers.Length)
            throw new ArgumentException("CullAabbBatch spans must have matching lengths.");
        if (planes6.Length != 6)
            throw new ArgumentException("Exactly 6 frustum planes are required.", nameof(planes6));

        int visibleCount = 0;
        int i = 0;

        fixed (Float3* cp = centers)
        fixed (Float3* ep = extents)
        fixed (byte* fp = visibleFlags)
        {
            if (centers.Length >= 8 && Vector256.IsHardwareAccelerated)
            {
                Vector256<float> zero = Vector256<float>.Zero;
                // Broadcast all 6 plane normals, abs normals, and distances once outside the loop.
                Float4 p0 = planes6[0], p1 = planes6[1], p2 = planes6[2], p3 = planes6[3], p4 = planes6[4], p5 = planes6[5];
                Vector256<float> n0x = Vector256.Create(p0.X), n0y = Vector256.Create(p0.Y), n0z = Vector256.Create(p0.Z), d0 = Vector256.Create(p0.W);
                Vector256<float> a0x = Vector256.Create(MathF.Abs(p0.X)), a0y = Vector256.Create(MathF.Abs(p0.Y)), a0z = Vector256.Create(MathF.Abs(p0.Z));
                Vector256<float> n1x = Vector256.Create(p1.X), n1y = Vector256.Create(p1.Y), n1z = Vector256.Create(p1.Z), d1 = Vector256.Create(p1.W);
                Vector256<float> a1x = Vector256.Create(MathF.Abs(p1.X)), a1y = Vector256.Create(MathF.Abs(p1.Y)), a1z = Vector256.Create(MathF.Abs(p1.Z));
                Vector256<float> n2x = Vector256.Create(p2.X), n2y = Vector256.Create(p2.Y), n2z = Vector256.Create(p2.Z), d2 = Vector256.Create(p2.W);
                Vector256<float> a2x = Vector256.Create(MathF.Abs(p2.X)), a2y = Vector256.Create(MathF.Abs(p2.Y)), a2z = Vector256.Create(MathF.Abs(p2.Z));
                Vector256<float> n3x = Vector256.Create(p3.X), n3y = Vector256.Create(p3.Y), n3z = Vector256.Create(p3.Z), d3 = Vector256.Create(p3.W);
                Vector256<float> a3x = Vector256.Create(MathF.Abs(p3.X)), a3y = Vector256.Create(MathF.Abs(p3.Y)), a3z = Vector256.Create(MathF.Abs(p3.Z));
                Vector256<float> n4x = Vector256.Create(p4.X), n4y = Vector256.Create(p4.Y), n4z = Vector256.Create(p4.Z), d4 = Vector256.Create(p4.W);
                Vector256<float> a4x = Vector256.Create(MathF.Abs(p4.X)), a4y = Vector256.Create(MathF.Abs(p4.Y)), a4z = Vector256.Create(MathF.Abs(p4.Z));
                Vector256<float> n5x = Vector256.Create(p5.X), n5y = Vector256.Create(p5.Y), n5z = Vector256.Create(p5.Z), d5 = Vector256.Create(p5.W);
                Vector256<float> a5x = Vector256.Create(MathF.Abs(p5.X)), a5y = Vector256.Create(MathF.Abs(p5.Y)), a5z = Vector256.Create(MathF.Abs(p5.Z));

                int limit = centers.Length - 8;
                for (; i <= limit; i += 8)
                {
                    Vector256<float> cx = Vector256.Create(cp[i+0].X, cp[i+1].X, cp[i+2].X, cp[i+3].X, cp[i+4].X, cp[i+5].X, cp[i+6].X, cp[i+7].X);
                    Vector256<float> cy = Vector256.Create(cp[i+0].Y, cp[i+1].Y, cp[i+2].Y, cp[i+3].Y, cp[i+4].Y, cp[i+5].Y, cp[i+6].Y, cp[i+7].Y);
                    Vector256<float> cz = Vector256.Create(cp[i+0].Z, cp[i+1].Z, cp[i+2].Z, cp[i+3].Z, cp[i+4].Z, cp[i+5].Z, cp[i+6].Z, cp[i+7].Z);
                    Vector256<float> ex = Vector256.Create(ep[i+0].X, ep[i+1].X, ep[i+2].X, ep[i+3].X, ep[i+4].X, ep[i+5].X, ep[i+6].X, ep[i+7].X);
                    Vector256<float> ey = Vector256.Create(ep[i+0].Y, ep[i+1].Y, ep[i+2].Y, ep[i+3].Y, ep[i+4].Y, ep[i+5].Y, ep[i+6].Y, ep[i+7].Y);
                    Vector256<float> ez = Vector256.Create(ep[i+0].Z, ep[i+1].Z, ep[i+2].Z, ep[i+3].Z, ep[i+4].Z, ep[i+5].Z, ep[i+6].Z, ep[i+7].Z);

                    Vector256<float> mask = Vector256.GreaterThanOrEqual(PlaneEval8(cx, cy, cz, ex, ey, ez, n0x, n0y, n0z, d0, a0x, a0y, a0z), zero);
                    mask = Vector256.BitwiseAnd(mask, Vector256.GreaterThanOrEqual(PlaneEval8(cx, cy, cz, ex, ey, ez, n1x, n1y, n1z, d1, a1x, a1y, a1z), zero));
                    mask = Vector256.BitwiseAnd(mask, Vector256.GreaterThanOrEqual(PlaneEval8(cx, cy, cz, ex, ey, ez, n2x, n2y, n2z, d2, a2x, a2y, a2z), zero));
                    mask = Vector256.BitwiseAnd(mask, Vector256.GreaterThanOrEqual(PlaneEval8(cx, cy, cz, ex, ey, ez, n3x, n3y, n3z, d3, a3x, a3y, a3z), zero));
                    mask = Vector256.BitwiseAnd(mask, Vector256.GreaterThanOrEqual(PlaneEval8(cx, cy, cz, ex, ey, ez, n4x, n4y, n4z, d4, a4x, a4y, a4z), zero));
                    mask = Vector256.BitwiseAnd(mask, Vector256.GreaterThanOrEqual(PlaneEval8(cx, cy, cz, ex, ey, ez, n5x, n5y, n5z, d5, a5x, a5y, a5z), zero));

                    uint bits = mask.ExtractMostSignificantBits();
                    for (int lane = 0; lane < 8; lane++)
                    {
                        byte vis = (byte)((bits >> lane) & 1u);
                        fp[i + lane] = vis;
                        visibleCount += vis;
                    }
                }
            }

            for (; i < centers.Length; i++)
            {
                Float3 c = cp[i];
                Float3 e = ep[i];
                bool vis = true;
                for (int p = 0; p < 6; p++)
                {
                    Float4 pl = planes6[p];
                    float r = MathF.Abs(pl.X) * e.X + MathF.Abs(pl.Y) * e.Y + MathF.Abs(pl.Z) * e.Z;
                    float s = pl.X * c.X + pl.Y * c.Y + pl.Z * c.Z + pl.W;
                    if (s + r < 0f) { vis = false; break; }
                }
                fp[i] = vis ? (byte)1 : (byte)0;
                if (vis) visibleCount++;
            }
        }
        return visibleCount;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> PlaneEval8(
        Vector256<float> cx, Vector256<float> cy, Vector256<float> cz,
        Vector256<float> ex, Vector256<float> ey, Vector256<float> ez,
        Vector256<float> nx, Vector256<float> ny, Vector256<float> nz, Vector256<float> d,
        Vector256<float> ax, Vector256<float> ay, Vector256<float> az)
    {
        Vector256<float> dist = FmaMulAdd(nx, cx, FmaMulAdd(ny, cy, FmaMulAdd(nz, cz, d)));
        Vector256<float> rad = FmaMulAdd(ax, ex, FmaMulAdd(ay, ey, Vector256.Multiply(az, ez)));
        return Vector256.Add(dist, rad);
    }

    private static void IntegrateFloatPlane(Span<float> pos, ReadOnlySpan<float> vel, int len, float dt)
    {
        int i = 0;
        fixed (float* p = pos)
        fixed (float* v = vel)
        {
            if (Vector256.IsHardwareAccelerated)
            {
                Vector256<float> dtVec = Vector256.Create(dt);
                int limit = len - 8;
                for (; i <= limit; i += 8)
                    FmaMulAdd(Vector256.Load(v + i), dtVec, Vector256.Load(p + i)).Store(p + i);
            }
            else if (Vector128.IsHardwareAccelerated)
            {
                Vector128<float> dtVec = Vector128.Create(dt);
                int limit = len - 4;
                for (; i <= limit; i += 4)
                    FmaMulAdd(Vector128.Load(v + i), dtVec, Vector128.Load(p + i)).Store(p + i);
            }
            for (; i < len; i++) p[i] += v[i] * dt;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> FmaMulAdd(Vector256<float> a, Vector256<float> b, Vector256<float> c)
        => Fma.IsSupported ? Fma.MultiplyAdd(a, b, c) : Vector256.Add(Vector256.Multiply(a, b), c);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> FmaMulAdd(Vector128<float> a, Vector128<float> b, Vector128<float> c)
        => Fma.IsSupported ? Fma.MultiplyAdd(a, b, c)
         : AdvSimd.IsSupported ? AdvSimd.FusedMultiplyAdd(c, a, b)
         : Vector128.Add(Vector128.Multiply(a, b), c);
}
