using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using XEngine.Ecs;
using XEngine.Vector;

namespace XEngine.Ecs.Graphics;

/// <summary>Normalized half-space used by the ECS render culling contract.</summary>
public readonly struct RenderPlane
{
    public RenderPlane(Float3 normal, float distance)
    {
        Normal = normal;
        Distance = distance;
    }

    public Float3 Normal { get; }
    public float Distance { get; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Intersects(in RenderBounds bounds)
    {
        float projectedRadius = MathF.Abs(Normal.X) * bounds.Extents.X
            + MathF.Abs(Normal.Y) * bounds.Extents.Y
            + MathF.Abs(Normal.Z) * bounds.Extents.Z;
        float signedDistance = Normal.X * bounds.Center.X
            + Normal.Y * bounds.Center.Y
            + Normal.Z * bounds.Center.Z
            + Distance;
        return signedDistance + projectedRadius >= 0;
    }

    /// <summary>Returns true if the entire AABB lies strictly on the positive (inside) side of this plane.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool CompletelyInside(in RenderBounds bounds)
    {
        float projectedRadius = MathF.Abs(Normal.X) * bounds.Extents.X
            + MathF.Abs(Normal.Y) * bounds.Extents.Y
            + MathF.Abs(Normal.Z) * bounds.Extents.Z;
        float signedDistance = Normal.X * bounds.Center.X
            + Normal.Y * bounds.Center.Y
            + Normal.Z * bounds.Center.Z
            + Distance;
        return signedDistance - projectedRadius >= 0;
    }
}

/// <summary>Tristate result for 2-level chunk frustum culling.</summary>
public enum FrustumContainment : byte
{
    Outside = 0,
    Intersecting = 1,
    Inside = 2,
}

/// <summary>Six half-spaces describing a render visibility volume.</summary>
public readonly struct RenderCullingVolume
{
    public RenderCullingVolume(RenderPlane left, RenderPlane right, RenderPlane bottom,
        RenderPlane top, RenderPlane near, RenderPlane far)
    {
        Left = left;
        Right = right;
        Bottom = bottom;
        Top = top;
        Near = near;
        Far = far;
    }

    public RenderPlane Left { get; }
    public RenderPlane Right { get; }
    public RenderPlane Bottom { get; }
    public RenderPlane Top { get; }
    public RenderPlane Near { get; }
    public RenderPlane Far { get; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsVisible(in RenderBounds bounds)
        => Left.Intersects(bounds) && Right.Intersects(bounds)
        && Bottom.Intersects(bounds) && Top.Intersects(bounds)
        && Near.Intersects(bounds) && Far.Intersects(bounds);

    /// <summary>Tests an AABB against all 6 planes for 2-level chunk rejection or trivial acceptance.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public FrustumContainment TestBounds(in RenderBounds bounds)
    {
        if (!IsVisible(in bounds)) return FrustumContainment.Outside;
        if (Left.CompletelyInside(in bounds) && Right.CompletelyInside(in bounds) &&
            Bottom.CompletelyInside(in bounds) && Top.CompletelyInside(in bounds) &&
            Near.CompletelyInside(in bounds) && Far.CompletelyInside(in bounds))
            return FrustumContainment.Inside;
        return FrustumContainment.Intersecting;
    }
}

/// <summary>
/// Per-chunk aggregated world AABB stored once per 16 KiB ECS chunk (<see cref="IChunkComponentData"/>).
/// Enables 2-level hierarchical frustum culling: a single plane test rejects or trivially accepts ~180 entities.
/// </summary>
public struct ChunkWorldRenderBounds : IChunkComponentData
{
    public RenderBounds Value;
    public byte IsValid;
}

/// <summary>
/// Allocation-free SIMD frustum culling utilities operating directly on chunk <see cref="RenderBounds"/>
/// columns using 8-wide AVX2 / 4-wide SSE2/AdvSimd instructions.
/// </summary>
public static unsafe class RenderCulling
{
    /// <summary>Computes a merged <see cref="RenderBounds"/> enclosing all entity bounds in a chunk.</summary>
    public static RenderBounds ComputeMergedBounds(ReadOnlySpan<RenderBounds> bounds)
    {
        if (bounds.Length == 0) return default;
        Float3 min = bounds[0].Center - bounds[0].Extents;
        Float3 max = bounds[0].Center + bounds[0].Extents;
        for (int i = 1; i < bounds.Length; i++)
        {
            Float3 bMin = bounds[i].Center - bounds[i].Extents;
            Float3 bMax = bounds[i].Center + bounds[i].Extents;
            if (bMin.X < min.X) min.X = bMin.X;
            if (bMin.Y < min.Y) min.Y = bMin.Y;
            if (bMin.Z < min.Z) min.Z = bMin.Z;
            if (bMax.X > max.X) max.X = bMax.X;
            if (bMax.Y > max.Y) max.Y = bMax.Y;
            if (bMax.Z > max.Z) max.Z = bMax.Z;
        }
        return new RenderBounds
        {
            Center = (min + max) * 0.5f,
            Extents = (max - min) * 0.5f,
        };
    }

    /// <summary>Updates <see cref="ChunkWorldRenderBounds"/> for all dirty chunks in a query.</summary>
    public static void UpdateChunkWorldBounds(EntityManager em, EntityQuery query, uint lastSystemVersion = 0, bool force = true)
    {
        var boundsHandle = em.GetComponentTypeHandle<RenderBounds>(isReadOnly: true);
        uint ver = em.GlobalSystemVersion;
        foreach (Chunk chunk in query.Chunks)
        {
            if (!chunk.Has<ChunkWorldRenderBounds>() || !chunk.Has<RenderBounds>()) continue;
            if (!force && !chunk.DidChange(ref boundsHandle, lastSystemVersion)) continue;
            Span<RenderBounds> cols = chunk.GetComponentData(ref boundsHandle);
            chunk.SetChunkComponentData(new ChunkWorldRenderBounds
            {
                Value = ComputeMergedBounds(cols),
                IsValid = 1,
            }, ver);
        }
    }

    /// <summary>
    /// 8-wide AVX2 / scalar-tail frustum culling directly on a contiguous <see cref="RenderBounds"/> chunk column.
    /// Writes a compact bitset into <paramref name="visibleBitset"/> (1 bit per entity) and returns visible count.
    /// </summary>
    public static int CullBoundsToBitset(
        ReadOnlySpan<RenderBounds> bounds,
        in RenderCullingVolume volume,
        ulong* visibleBitset,
        int bitsetWords)
    {
        for (int w = 0; w < bitsetWords; w++) visibleBitset[w] = 0;
        int len = bounds.Length;
        if (len == 0) return 0;

        int visible = 0;
        int i = 0;
        fixed (RenderBounds* bp = bounds)
        {
            if (len >= 8 && Vector256.IsHardwareAccelerated)
            {
                Vector256<float> zero = Vector256<float>.Zero;
                RenderPlane p0 = volume.Left, p1 = volume.Right, p2 = volume.Bottom;
                RenderPlane p3 = volume.Top, p4 = volume.Near, p5 = volume.Far;

                Vector256<float> n0x = Vector256.Create(p0.Normal.X), n0y = Vector256.Create(p0.Normal.Y), n0z = Vector256.Create(p0.Normal.Z), d0 = Vector256.Create(p0.Distance);
                Vector256<float> a0x = Vector256.Create(MathF.Abs(p0.Normal.X)), a0y = Vector256.Create(MathF.Abs(p0.Normal.Y)), a0z = Vector256.Create(MathF.Abs(p0.Normal.Z));
                Vector256<float> n1x = Vector256.Create(p1.Normal.X), n1y = Vector256.Create(p1.Normal.Y), n1z = Vector256.Create(p1.Normal.Z), d1 = Vector256.Create(p1.Distance);
                Vector256<float> a1x = Vector256.Create(MathF.Abs(p1.Normal.X)), a1y = Vector256.Create(MathF.Abs(p1.Normal.Y)), a1z = Vector256.Create(MathF.Abs(p1.Normal.Z));
                Vector256<float> n2x = Vector256.Create(p2.Normal.X), n2y = Vector256.Create(p2.Normal.Y), n2z = Vector256.Create(p2.Normal.Z), d2 = Vector256.Create(p2.Distance);
                Vector256<float> a2x = Vector256.Create(MathF.Abs(p2.Normal.X)), a2y = Vector256.Create(MathF.Abs(p2.Normal.Y)), a2z = Vector256.Create(MathF.Abs(p2.Normal.Z));
                Vector256<float> n3x = Vector256.Create(p3.Normal.X), n3y = Vector256.Create(p3.Normal.Y), n3z = Vector256.Create(p3.Normal.Z), d3 = Vector256.Create(p3.Distance);
                Vector256<float> a3x = Vector256.Create(MathF.Abs(p3.Normal.X)), a3y = Vector256.Create(MathF.Abs(p3.Normal.Y)), a3z = Vector256.Create(MathF.Abs(p3.Normal.Z));
                Vector256<float> n4x = Vector256.Create(p4.Normal.X), n4y = Vector256.Create(p4.Normal.Y), n4z = Vector256.Create(p4.Normal.Z), d4 = Vector256.Create(p4.Distance);
                Vector256<float> a4x = Vector256.Create(MathF.Abs(p4.Normal.X)), a4y = Vector256.Create(MathF.Abs(p4.Normal.Y)), a4z = Vector256.Create(MathF.Abs(p4.Normal.Z));
                Vector256<float> n5x = Vector256.Create(p5.Normal.X), n5y = Vector256.Create(p5.Normal.Y), n5z = Vector256.Create(p5.Normal.Z), d5 = Vector256.Create(p5.Distance);
                Vector256<float> a5x = Vector256.Create(MathF.Abs(p5.Normal.X)), a5y = Vector256.Create(MathF.Abs(p5.Normal.Y)), a5z = Vector256.Create(MathF.Abs(p5.Normal.Z));

                int limit = len - 8;
                for (; i <= limit; i += 8)
                {
                    Vector256<float> cx = Vector256.Create(bp[i+0].Center.X, bp[i+1].Center.X, bp[i+2].Center.X, bp[i+3].Center.X, bp[i+4].Center.X, bp[i+5].Center.X, bp[i+6].Center.X, bp[i+7].Center.X);
                    Vector256<float> cy = Vector256.Create(bp[i+0].Center.Y, bp[i+1].Center.Y, bp[i+2].Center.Y, bp[i+3].Center.Y, bp[i+4].Center.Y, bp[i+5].Center.Y, bp[i+6].Center.Y, bp[i+7].Center.Y);
                    Vector256<float> cz = Vector256.Create(bp[i+0].Center.Z, bp[i+1].Center.Z, bp[i+2].Center.Z, bp[i+3].Center.Z, bp[i+4].Center.Z, bp[i+5].Center.Z, bp[i+6].Center.Z, bp[i+7].Center.Z);
                    Vector256<float> ex = Vector256.Create(bp[i+0].Extents.X, bp[i+1].Extents.X, bp[i+2].Extents.X, bp[i+3].Extents.X, bp[i+4].Extents.X, bp[i+5].Extents.X, bp[i+6].Extents.X, bp[i+7].Extents.X);
                    Vector256<float> ey = Vector256.Create(bp[i+0].Extents.Y, bp[i+1].Extents.Y, bp[i+2].Extents.Y, bp[i+3].Extents.Y, bp[i+4].Extents.Y, bp[i+5].Extents.Y, bp[i+6].Extents.Y, bp[i+7].Extents.Y);
                    Vector256<float> ez = Vector256.Create(bp[i+0].Extents.Z, bp[i+1].Extents.Z, bp[i+2].Extents.Z, bp[i+3].Extents.Z, bp[i+4].Extents.Z, bp[i+5].Extents.Z, bp[i+6].Extents.Z, bp[i+7].Extents.Z);

                    Vector256<float> m = Vector256.GreaterThanOrEqual(PlaneEval8(cx, cy, cz, ex, ey, ez, n0x, n0y, n0z, d0, a0x, a0y, a0z), zero);
                    m = Vector256.BitwiseAnd(m, Vector256.GreaterThanOrEqual(PlaneEval8(cx, cy, cz, ex, ey, ez, n1x, n1y, n1z, d1, a1x, a1y, a1z), zero));
                    m = Vector256.BitwiseAnd(m, Vector256.GreaterThanOrEqual(PlaneEval8(cx, cy, cz, ex, ey, ez, n2x, n2y, n2z, d2, a2x, a2y, a2z), zero));
                    m = Vector256.BitwiseAnd(m, Vector256.GreaterThanOrEqual(PlaneEval8(cx, cy, cz, ex, ey, ez, n3x, n3y, n3z, d3, a3x, a3y, a3z), zero));
                    m = Vector256.BitwiseAnd(m, Vector256.GreaterThanOrEqual(PlaneEval8(cx, cy, cz, ex, ey, ez, n4x, n4y, n4z, d4, a4x, a4y, a4z), zero));
                    m = Vector256.BitwiseAnd(m, Vector256.GreaterThanOrEqual(PlaneEval8(cx, cy, cz, ex, ey, ez, n5x, n5y, n5z, d5, a5x, a5y, a5z), zero));

                    uint bits = m.ExtractMostSignificantBits();
                    if (bits != 0)
                    {
                        visibleBitset[i >> 6] |= (ulong)bits << (i & 63);
                        visible += BitOperations.PopCount(bits);
                    }
                }
            }

            for (; i < len; i++)
            {
                if (volume.IsVisible(in bp[i]))
                {
                    visibleBitset[i >> 6] |= 1UL << (i & 63);
                    visible++;
                }
            }
        }
        return visible;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> PlaneEval8(
        Vector256<float> cx, Vector256<float> cy, Vector256<float> cz,
        Vector256<float> ex, Vector256<float> ey, Vector256<float> ez,
        Vector256<float> nx, Vector256<float> ny, Vector256<float> nz, Vector256<float> d,
        Vector256<float> ax, Vector256<float> ay, Vector256<float> az)
    {
        if (Fma.IsSupported)
        {
            Vector256<float> sd = Fma.MultiplyAdd(cx, nx, Fma.MultiplyAdd(cy, ny, Fma.MultiplyAdd(cz, nz, d)));
            Vector256<float> pr = Fma.MultiplyAdd(ex, ax, Fma.MultiplyAdd(ey, ay, Vector256.Multiply(ez, az)));
            return Vector256.Add(sd, pr);
        }
        Vector256<float> s = Vector256.Add(
            Vector256.Add(Vector256.Multiply(cx, nx), Vector256.Multiply(cy, ny)),
            Vector256.Add(Vector256.Multiply(cz, nz), d));
        Vector256<float> r = Vector256.Add(
            Vector256.Add(Vector256.Multiply(ex, ax), Vector256.Multiply(ey, ay)),
            Vector256.Multiply(ez, az));
        return Vector256.Add(s, r);
    }

    /// <summary>Allocation-free culling pass over a submitted instance span.</summary>
    public static int CopyVisible(ReadOnlySpan<RenderInstance> source,
        in RenderCullingVolume volume, Span<RenderInstance> destination)
    {
        if (destination.Length < source.Length)
            throw new ArgumentException("Destination must hold the source instance count.", nameof(destination));
        int visible = 0;
        for (int i = 0; i < source.Length; i++)
        {
            RenderInstance instance = source[i];
            if (volume.IsVisible(instance.Bounds)) destination[visible++] = instance;
        }
        return visible;
    }
}
