// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
#if NET8_0_OR_GREATER
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;
#endif

namespace XEngine.Vector;

/// <summary>Hardware backend selected for component-wise batch operations.</summary>
public enum BatchMathBackend
{
    Scalar,
    Sse,
    Avx2,
    AdvSimd,
}

/// <summary>
/// Allocation-free SIMD-accelerated operations over tightly packed vector spans.
/// Uses portable .NET <see cref="Vector128{T}"/> / <see cref="Vector256{T}"/> with FMA fast paths
/// so SSE, AVX2, AdvSimd (ARM NEON), and Wasm SIMD all execute vectorized code with 0 B allocation.
/// </summary>
public static unsafe class BatchMath
{
    /// <summary>Default element count threshold for broad AVX2 component streams.</summary>
    public const int SimdThreshold = 256;

    /// <summary>Internal threshold for low-setup Vector128/Vector256 kernels (no small-N regression).</summary>
    private const int FastSimdThreshold = 16;

    public static BatchMathBackend ActiveBackend
    {
        get
        {
#if NET8_0_OR_GREATER
            if (Avx2.IsSupported)
                return BatchMathBackend.Avx2;
            if (Sse.IsSupported)
                return BatchMathBackend.Sse;
            if (AdvSimd.IsSupported)
                return BatchMathBackend.AdvSimd;
#endif
            return BatchMathBackend.Scalar;
        }
    }

    public static void Add(ReadOnlySpan<float> left, ReadOnlySpan<float> right, Span<float> destination)
    {
        ValidateBinary(left, right, destination);
        AddComponents(left, right, destination, left.Length);
    }

    public static void Add(ReadOnlySpan<Float2> left, ReadOnlySpan<Float2> right, Span<Float2> destination)
    {
        ValidateBinary(left, right, destination);
        AddComponents(AsFloats(left), AsFloats(right), AsFloats(destination), left.Length);
    }

    public static void Add(ReadOnlySpan<Float3> left, ReadOnlySpan<Float3> right, Span<Float3> destination)
    {
        ValidateBinary(left, right, destination);
        AddComponents(AsFloats(left), AsFloats(right), AsFloats(destination), left.Length);
    }

    public static void Add(ReadOnlySpan<Float4> left, ReadOnlySpan<Float4> right, Span<Float4> destination)
    {
        ValidateBinary(left, right, destination);
        AddComponents(AsFloats(left), AsFloats(right), AsFloats(destination), left.Length);
    }

    public static void Multiply(ReadOnlySpan<float> left, ReadOnlySpan<float> right, Span<float> destination)
    {
        ValidateBinary(left, right, destination);
        MultiplyComponents(left, right, destination, left.Length);
    }

    public static void Multiply(ReadOnlySpan<Float2> left, ReadOnlySpan<Float2> right, Span<Float2> destination)
    {
        ValidateBinary(left, right, destination);
        MultiplyComponents(AsFloats(left), AsFloats(right), AsFloats(destination), left.Length);
    }

    public static void Multiply(ReadOnlySpan<Float3> left, ReadOnlySpan<Float3> right, Span<Float3> destination)
    {
        ValidateBinary(left, right, destination);
        MultiplyComponents(AsFloats(left), AsFloats(right), AsFloats(destination), left.Length);
    }

    public static void Multiply(ReadOnlySpan<Float4> left, ReadOnlySpan<Float4> right, Span<Float4> destination)
    {
        ValidateBinary(left, right, destination);
        MultiplyComponents(AsFloats(left), AsFloats(right), AsFloats(destination), left.Length);
    }

    public static void Dot(ReadOnlySpan<Float2> left, ReadOnlySpan<Float2> right, Span<float> destination)
    {
        ValidateDot(left, right, destination);
        int i = 0;
#if NET8_0_OR_GREATER
        if (left.Length >= FastSimdThreshold && Vector256.IsHardwareAccelerated)
        {
            fixed (Float2* lp = left)
            fixed (Float2* rp = right)
            fixed (float* dp = destination)
            {
                float* lf = (float*)lp;
                float* rf = (float*)rp;
                int limit = left.Length - 4;
                for (; i <= limit; i += 4)
                {
                    Vector256<float> prod = Vector256.Multiply(
                        Vector256.Load(lf + i * 2),
                        Vector256.Load(rf + i * 2));
                    // Sum pairs (x0+y0, x1+y1, x2+y2, x3+y3).
                    dp[i] = prod.GetElement(0) + prod.GetElement(1);
                    dp[i + 1] = prod.GetElement(2) + prod.GetElement(3);
                    dp[i + 2] = prod.GetElement(4) + prod.GetElement(5);
                    dp[i + 3] = prod.GetElement(6) + prod.GetElement(7);
                }
            }
        }
#endif
        for (; i < left.Length; i++)
            destination[i] = Float2.Dot(left[i], right[i]);
    }

    public static void Dot(ReadOnlySpan<Float3> left, ReadOnlySpan<Float3> right, Span<float> destination)
    {
        ValidateDot(left, right, destination);
        int i = 0;
#if NET8_0_OR_GREATER
        if (left.Length >= FastSimdThreshold && Vector256.IsHardwareAccelerated)
        {
            fixed (Float3* lp = left)
            fixed (Float3* rp = right)
            fixed (float* dp = destination)
            {
                int limit = left.Length - 8;
                for (; i <= limit; i += 8)
                {
                    LoadAoSFloat3x8(lp + i, out Vector256<float> lx, out Vector256<float> ly, out Vector256<float> lz);
                    LoadAoSFloat3x8(rp + i, out Vector256<float> rx, out Vector256<float> ry, out Vector256<float> rz);
                    Vector256<float> dot = FusedMulAdd(lx, rx, FusedMulAdd(ly, ry, Vector256.Multiply(lz, rz)));
                    dot.Store(dp + i);
                }
            }
        }
        else if (left.Length >= FastSimdThreshold && Vector128.IsHardwareAccelerated)
        {
            fixed (Float3* lp = left)
            fixed (Float3* rp = right)
            fixed (float* dp = destination)
            {
                int limit = left.Length - 4;
                for (; i <= limit; i += 4)
                {
                    LoadAoSFloat3x4(lp + i, out Vector128<float> lx, out Vector128<float> ly, out Vector128<float> lz);
                    LoadAoSFloat3x4(rp + i, out Vector128<float> rx, out Vector128<float> ry, out Vector128<float> rz);
                    Vector128<float> dot = FusedMulAdd(lx, rx, FusedMulAdd(ly, ry, Vector128.Multiply(lz, rz)));
                    dot.Store(dp + i);
                }
            }
        }
#endif
        for (; i < left.Length; i++)
            destination[i] = Float3.Dot(left[i], right[i]);
    }

    public static void Dot(ReadOnlySpan<Float4> left, ReadOnlySpan<Float4> right, Span<float> destination)
    {
        ValidateDot(left, right, destination);
        int i = 0;
#if NET8_0_OR_GREATER
        if (left.Length >= FastSimdThreshold && Vector128.IsHardwareAccelerated)
        {
            fixed (Float4* lp = left)
            fixed (Float4* rp = right)
            fixed (float* dp = destination)
            {
                float* lf = (float*)lp;
                float* rf = (float*)rp;
                int limit = left.Length - 4;
                for (; i <= limit; i += 4)
                {
                    Vector128<float> p0 = Vector128.Multiply(Vector128.Load(lf + (i + 0) * 4), Vector128.Load(rf + (i + 0) * 4));
                    Vector128<float> p1 = Vector128.Multiply(Vector128.Load(lf + (i + 1) * 4), Vector128.Load(rf + (i + 1) * 4));
                    Vector128<float> p2 = Vector128.Multiply(Vector128.Load(lf + (i + 2) * 4), Vector128.Load(rf + (i + 2) * 4));
                    Vector128<float> p3 = Vector128.Multiply(Vector128.Load(lf + (i + 3) * 4), Vector128.Load(rf + (i + 3) * 4));
                    dp[i + 0] = Vector128.Sum(p0);
                    dp[i + 1] = Vector128.Sum(p1);
                    dp[i + 2] = Vector128.Sum(p2);
                    dp[i + 3] = Vector128.Sum(p3);
                }
            }
        }
#endif
        for (; i < left.Length; i++)
            destination[i] = Float4.Dot(left[i], right[i]);
    }

    public static void Normalize(ReadOnlySpan<Float2> source, Span<Float2> destination)
    {
        ValidateUnary(source, destination);
        for (int i = 0; i < source.Length; i++)
            destination[i] = Float2.Normalize(source[i]);
    }

    public static void Normalize(ReadOnlySpan<Float3> source, Span<Float3> destination)
    {
        ValidateUnary(source, destination);
        int i = 0;
#if NET8_0_OR_GREATER
        if (source.Length >= FastSimdThreshold && Vector256.IsHardwareAccelerated)
        {
            fixed (Float3* sp = source)
            fixed (Float3* dp = destination)
            {
                Vector256<float> one = Vector256.Create(1f);
                int limit = source.Length - 8;
                for (; i <= limit; i += 8)
                {
                    LoadAoSFloat3x8(sp + i, out Vector256<float> x, out Vector256<float> y, out Vector256<float> z);
                    Vector256<float> lenSq = FusedMulAdd(x, x, FusedMulAdd(y, y, Vector256.Multiply(z, z)));
                    Vector256<float> invLen = Vector256.Divide(one, Vector256.Sqrt(lenSq));
                    StoreAoSFloat3x8(dp + i, Vector256.Multiply(x, invLen), Vector256.Multiply(y, invLen), Vector256.Multiply(z, invLen));
                }
            }
        }
        else if (source.Length >= FastSimdThreshold && Vector128.IsHardwareAccelerated)
        {
            fixed (Float3* sp = source)
            fixed (Float3* dp = destination)
            {
                Vector128<float> one = Vector128.Create(1f);
                int limit = source.Length - 4;
                for (; i <= limit; i += 4)
                {
                    LoadAoSFloat3x4(sp + i, out Vector128<float> x, out Vector128<float> y, out Vector128<float> z);
                    Vector128<float> lenSq = FusedMulAdd(x, x, FusedMulAdd(y, y, Vector128.Multiply(z, z)));
                    Vector128<float> invLen = Vector128.Divide(one, Vector128.Sqrt(lenSq));
                    StoreAoSFloat3x4(dp + i, Vector128.Multiply(x, invLen), Vector128.Multiply(y, invLen), Vector128.Multiply(z, invLen));
                }
            }
        }
#endif
        for (; i < source.Length; i++)
            destination[i] = Float3.Normalize(source[i]);
    }

    public static void Normalize(ReadOnlySpan<Float4> source, Span<Float4> destination)
    {
        ValidateUnary(source, destination);
        int i = 0;
#if NET8_0_OR_GREATER
        if (source.Length >= FastSimdThreshold && Vector128.IsHardwareAccelerated)
        {
            fixed (Float4* sp = source)
            fixed (Float4* dp = destination)
            {
                float* sf = (float*)sp;
                float* df = (float*)dp;
                for (; i < source.Length; i++)
                {
                    Vector128<float> v = Vector128.Load(sf + i * 4);
                    float lenSq = Vector128.Sum(Vector128.Multiply(v, v));
                    Vector128<float> inv = Vector128.Create(1f / MathF.Sqrt(lenSq));
                    Vector128.Multiply(v, inv).Store(df + i * 4);
                }
            }
            return;
        }
#endif
        for (; i < source.Length; i++)
            destination[i] = Float4.Normalize(source[i]);
    }

    public static void NormalizeSafe(ReadOnlySpan<Float2> source, Float2 defaultValue, Span<Float2> destination)
    {
        ValidateUnary(source, destination);
        for (int i = 0; i < source.Length; i++)
            destination[i] = Float2.NormalizeSafe(source[i], defaultValue);
    }

    public static void NormalizeSafe(ReadOnlySpan<Float3> source, Float3 defaultValue, Span<Float3> destination)
    {
        ValidateUnary(source, destination);
        int i = 0;
#if NET8_0_OR_GREATER
        if (source.Length >= FastSimdThreshold && Vector256.IsHardwareAccelerated)
        {
            fixed (Float3* sp = source)
            fixed (Float3* dp = destination)
            {
                Vector256<float> eps = Vector256.Create(1e-12f);
                Vector256<float> one = Vector256.Create(1f);
                Vector256<float> defX = Vector256.Create(defaultValue.X);
                Vector256<float> defY = Vector256.Create(defaultValue.Y);
                Vector256<float> defZ = Vector256.Create(defaultValue.Z);
                int limit = source.Length - 8;
                for (; i <= limit; i += 8)
                {
                    LoadAoSFloat3x8(sp + i, out Vector256<float> x, out Vector256<float> y, out Vector256<float> z);
                    Vector256<float> lenSq = FusedMulAdd(x, x, FusedMulAdd(y, y, Vector256.Multiply(z, z)));
                    Vector256<float> valid = Vector256.GreaterThan(lenSq, eps);
                    Vector256<float> safeLenSq = Vector256.ConditionalSelect(valid, lenSq, one);
                    Vector256<float> invLen = Vector256.Divide(one, Vector256.Sqrt(safeLenSq));
                    Vector256<float> ox = Vector256.ConditionalSelect(valid, Vector256.Multiply(x, invLen), defX);
                    Vector256<float> oy = Vector256.ConditionalSelect(valid, Vector256.Multiply(y, invLen), defY);
                    Vector256<float> oz = Vector256.ConditionalSelect(valid, Vector256.Multiply(z, invLen), defZ);
                    StoreAoSFloat3x8(dp + i, ox, oy, oz);
                }
            }
        }
#endif
        for (; i < source.Length; i++)
            destination[i] = Float3.NormalizeSafe(source[i], defaultValue);
    }

    public static void NormalizeSafe(ReadOnlySpan<Float4> source, Float4 defaultValue, Span<Float4> destination)
    {
        ValidateUnary(source, destination);
        for (int i = 0; i < source.Length; i++)
            destination[i] = Float4.NormalizeSafe(source[i], defaultValue);
    }

    public static void Clamp(ReadOnlySpan<float> source, float min, float max, Span<float> destination)
    {
        ValidateUnary(source, destination);
        ClampComponents(source, min, max, destination, source.Length);
    }

    public static void Clamp(ReadOnlySpan<Float2> source, float min, float max, Span<Float2> destination)
    {
        ValidateUnary(source, destination);
        ClampComponents(AsFloats(source), min, max, AsFloats(destination), source.Length);
    }

    public static void Clamp(ReadOnlySpan<Float3> source, float min, float max, Span<Float3> destination)
    {
        ValidateUnary(source, destination);
        ClampComponents(AsFloats(source), min, max, AsFloats(destination), source.Length);
    }

    public static void Clamp(ReadOnlySpan<Float4> source, float min, float max, Span<Float4> destination)
    {
        ValidateUnary(source, destination);
        ClampComponents(AsFloats(source), min, max, AsFloats(destination), source.Length);
    }

    public static void Clamp(ReadOnlySpan<Float3> source, Float3 min, Float3 max, Span<Float3> destination)
    {
        ValidateUnary(source, destination);
        int i = 0;
#if NET8_0_OR_GREATER
        if (source.Length >= FastSimdThreshold && Vector256.IsHardwareAccelerated)
        {
            fixed (Float3* sp = source)
            fixed (Float3* dp = destination)
            {
                Vector256<float> minX = Vector256.Create(min.X), maxX = Vector256.Create(max.X);
                Vector256<float> minY = Vector256.Create(min.Y), maxY = Vector256.Create(max.Y);
                Vector256<float> minZ = Vector256.Create(min.Z), maxZ = Vector256.Create(max.Z);
                int limit = source.Length - 8;
                for (; i <= limit; i += 8)
                {
                    LoadAoSFloat3x8(sp + i, out Vector256<float> x, out Vector256<float> y, out Vector256<float> z);
                    x = Vector256.Min(maxX, Vector256.Max(minX, x));
                    y = Vector256.Min(maxY, Vector256.Max(minY, y));
                    z = Vector256.Min(maxZ, Vector256.Max(minZ, z));
                    StoreAoSFloat3x8(dp + i, x, y, z);
                }
            }
        }
#endif
        for (; i < source.Length; i++)
            destination[i] = Maths.Clamp(source[i], min, max);
    }

    public static void Saturate(ReadOnlySpan<float> source, Span<float> destination)
        => Clamp(source, 0f, 1f, destination);

    public static void Saturate(ReadOnlySpan<Float2> source, Span<Float2> destination)
        => Clamp(source, 0f, 1f, destination);

    public static void Saturate(ReadOnlySpan<Float3> source, Span<Float3> destination)
        => Clamp(source, 0f, 1f, destination);

    public static void Saturate(ReadOnlySpan<Float4> source, Span<Float4> destination)
        => Clamp(source, 0f, 1f, destination);

    public static void TransformPoints(ReadOnlySpan<Float3> source, in Float4x4 matrix, Span<Float3> destination)
    {
        ValidateUnary(source, destination);
        int i = 0;
#if NET8_0_OR_GREATER
        if (source.Length >= FastSimdThreshold && Vector256.IsHardwareAccelerated)
        {
            fixed (Float3* sp = source)
            fixed (Float3* dp = destination)
            {
                Vector256<float> m00 = Vector256.Create(matrix.c0.X), m01 = Vector256.Create(matrix.c0.Y), m02 = Vector256.Create(matrix.c0.Z);
                Vector256<float> m10 = Vector256.Create(matrix.c1.X), m11 = Vector256.Create(matrix.c1.Y), m12 = Vector256.Create(matrix.c1.Z);
                Vector256<float> m20 = Vector256.Create(matrix.c2.X), m21 = Vector256.Create(matrix.c2.Y), m22 = Vector256.Create(matrix.c2.Z);
                Vector256<float> m30 = Vector256.Create(matrix.c3.X), m31 = Vector256.Create(matrix.c3.Y), m32 = Vector256.Create(matrix.c3.Z);
                int limit = source.Length - 8;
                for (; i <= limit; i += 8)
                {
                    LoadAoSFloat3x8(sp + i, out Vector256<float> x, out Vector256<float> y, out Vector256<float> z);
                    Vector256<float> ox = FusedMulAdd(m00, x, FusedMulAdd(m10, y, FusedMulAdd(m20, z, m30)));
                    Vector256<float> oy = FusedMulAdd(m01, x, FusedMulAdd(m11, y, FusedMulAdd(m21, z, m31)));
                    Vector256<float> oz = FusedMulAdd(m02, x, FusedMulAdd(m12, y, FusedMulAdd(m22, z, m32)));
                    StoreAoSFloat3x8(dp + i, ox, oy, oz);
                }
            }
        }
        else if (source.Length >= FastSimdThreshold && Vector128.IsHardwareAccelerated)
        {
            fixed (Float3* sp = source)
            fixed (Float3* dp = destination)
            {
                Vector128<float> c0 = Vector128.Create(matrix.c0.X, matrix.c0.Y, matrix.c0.Z, 0f);
                Vector128<float> c1 = Vector128.Create(matrix.c1.X, matrix.c1.Y, matrix.c1.Z, 0f);
                Vector128<float> c2 = Vector128.Create(matrix.c2.X, matrix.c2.Y, matrix.c2.Z, 0f);
                Vector128<float> c3 = Vector128.Create(matrix.c3.X, matrix.c3.Y, matrix.c3.Z, 0f);
                for (; i < source.Length; i++)
                {
                    Float3 v = sp[i];
                    Vector128<float> res = FusedMulAdd(c0, Vector128.Create(v.X),
                        FusedMulAdd(c1, Vector128.Create(v.Y),
                        FusedMulAdd(c2, Vector128.Create(v.Z), c3)));
                    dp[i] = new Float3(res.GetElement(0), res.GetElement(1), res.GetElement(2));
                }
            }
            return;
        }
#endif
        for (; i < source.Length; i++)
            destination[i] = Float4x4.TransformPoint(source[i], matrix);
    }

    public static void TransformVectors(ReadOnlySpan<Float3> source, in Float4x4 matrix, Span<Float3> destination)
    {
        ValidateUnary(source, destination);
        int i = 0;
#if NET8_0_OR_GREATER
        if (source.Length >= FastSimdThreshold && Vector256.IsHardwareAccelerated)
        {
            fixed (Float3* sp = source)
            fixed (Float3* dp = destination)
            {
                Vector256<float> m00 = Vector256.Create(matrix.c0.X), m01 = Vector256.Create(matrix.c0.Y), m02 = Vector256.Create(matrix.c0.Z);
                Vector256<float> m10 = Vector256.Create(matrix.c1.X), m11 = Vector256.Create(matrix.c1.Y), m12 = Vector256.Create(matrix.c1.Z);
                Vector256<float> m20 = Vector256.Create(matrix.c2.X), m21 = Vector256.Create(matrix.c2.Y), m22 = Vector256.Create(matrix.c2.Z);
                int limit = source.Length - 8;
                for (; i <= limit; i += 8)
                {
                    LoadAoSFloat3x8(sp + i, out Vector256<float> x, out Vector256<float> y, out Vector256<float> z);
                    Vector256<float> ox = FusedMulAdd(m00, x, FusedMulAdd(m10, y, Vector256.Multiply(m20, z)));
                    Vector256<float> oy = FusedMulAdd(m01, x, FusedMulAdd(m11, y, Vector256.Multiply(m21, z)));
                    Vector256<float> oz = FusedMulAdd(m02, x, FusedMulAdd(m12, y, Vector256.Multiply(m22, z)));
                    StoreAoSFloat3x8(dp + i, ox, oy, oz);
                }
            }
        }
#endif
        for (; i < source.Length; i++)
        {
            Float3 value = source[i];
            destination[i] = matrix.c0.XYZ * value.X + matrix.c1.XYZ * value.Y + matrix.c2.XYZ * value.Z;
        }
    }

    /// <summary>Applies SIMD-accelerated four-matrix linear blend skinning to a position stream.</summary>
    public static void SkinPositions(
        ReadOnlySpan<Float3> positions,
        ReadOnlySpan<Float4> weights,
        ReadOnlySpan<UInt4> boneIndices,
        ReadOnlySpan<Float4x4> boneMatrices,
        Span<Float3> destination)
    {
        if (weights.Length != positions.Length || boneIndices.Length != positions.Length || destination.Length != positions.Length)
            ThrowLengthMismatch();
        ValidateOverlap(positions, destination);
        RejectAnyByteOverlap(weights, destination);
        RejectAnyByteOverlap(boneIndices, destination);
        RejectAnyByteOverlap(boneMatrices, destination);

        int boneCount = boneMatrices.Length;
#if NET8_0_OR_GREATER
        if (positions.Length >= FastSimdThreshold && Vector128.IsHardwareAccelerated)
        {
            fixed (Float3* posPtr = positions)
            fixed (Float4* wPtr = weights)
            fixed (UInt4* biPtr = boneIndices)
            fixed (Float4x4* bmPtr = boneMatrices)
            fixed (Float3* dstPtr = destination)
            {
                for (int i = 0; i < positions.Length; i++)
                {
                    UInt4 idx = biPtr[i];
                    ValidateBoneIndex(idx.X, boneCount);
                    ValidateBoneIndex(idx.Y, boneCount);
                    ValidateBoneIndex(idx.Z, boneCount);
                    ValidateBoneIndex(idx.W, boneCount);

                    Float3 p = posPtr[i];
                    Float4 w = wPtr[i];
                    Vector128<float> px = Vector128.Create(p.X);
                    Vector128<float> py = Vector128.Create(p.Y);
                    Vector128<float> pz = Vector128.Create(p.Z);

                    Vector128<float> acc = Vector128.Multiply(TransformPointVec128(bmPtr + idx.X, px, py, pz), Vector128.Create(w.X));
                    if (w.Y != 0f) acc = FusedMulAdd(TransformPointVec128(bmPtr + idx.Y, px, py, pz), Vector128.Create(w.Y), acc);
                    if (w.Z != 0f) acc = FusedMulAdd(TransformPointVec128(bmPtr + idx.Z, px, py, pz), Vector128.Create(w.Z), acc);
                    if (w.W != 0f) acc = FusedMulAdd(TransformPointVec128(bmPtr + idx.W, px, py, pz), Vector128.Create(w.W), acc);

                    dstPtr[i] = new Float3(acc.GetElement(0), acc.GetElement(1), acc.GetElement(2));
                }
            }
            return;
        }
#endif
        for (int i = 0; i < positions.Length; i++)
        {
            Float3 position = positions[i];
            Float4 weight = weights[i];
            UInt4 indices = boneIndices[i];
            ValidateBoneIndex(indices.X, boneCount);
            ValidateBoneIndex(indices.Y, boneCount);
            ValidateBoneIndex(indices.Z, boneCount);
            ValidateBoneIndex(indices.W, boneCount);

            Float3 skinned = Float4x4.TransformPoint(position, boneMatrices[(int)indices.X]) * weight.X;
            skinned += Float4x4.TransformPoint(position, boneMatrices[(int)indices.Y]) * weight.Y;
            skinned += Float4x4.TransformPoint(position, boneMatrices[(int)indices.Z]) * weight.Z;
            skinned += Float4x4.TransformPoint(position, boneMatrices[(int)indices.W]) * weight.W;
            destination[i] = skinned;
        }
    }

    public static bool TryReduceAabb(ReadOnlySpan<Float3> points, out AABB bounds)
    {
        if (points.IsEmpty)
        {
            bounds = default;
            return false;
        }

        Float3 min = points[0];
        Float3 max = min;
        int i = 1;
#if NET8_0_OR_GREATER
        if (points.Length >= FastSimdThreshold && Vector256.IsHardwareAccelerated)
        {
            fixed (Float3* pp = points)
            {
                Vector256<float> minX = Vector256.Create(min.X), maxX = minX;
                Vector256<float> minY = Vector256.Create(min.Y), maxY = minY;
                Vector256<float> minZ = Vector256.Create(min.Z), maxZ = minZ;
                i = 0;
                int limit = points.Length - 8;
                for (; i <= limit; i += 8)
                {
                    LoadAoSFloat3x8(pp + i, out Vector256<float> x, out Vector256<float> y, out Vector256<float> z);
                    minX = Vector256.Min(minX, x); maxX = Vector256.Max(maxX, x);
                    minY = Vector256.Min(minY, y); maxY = Vector256.Max(maxY, y);
                    minZ = Vector256.Min(minZ, z); maxZ = Vector256.Max(maxZ, z);
                }
                min = new Float3(HorizontalMin(minX), HorizontalMin(minY), HorizontalMin(minZ));
                max = new Float3(HorizontalMax(maxX), HorizontalMax(maxY), HorizontalMax(maxZ));
            }
        }
#endif
        for (; i < points.Length; i++)
        {
            Float3 point = points[i];
            min.X = Maths.Min(min.X, point.X);
            min.Y = Maths.Min(min.Y, point.Y);
            min.Z = Maths.Min(min.Z, point.Z);
            max.X = Maths.Max(max.X, point.X);
            max.Y = Maths.Max(max.Y, point.Y);
            max.Z = Maths.Max(max.Z, point.Z);
        }

        bounds = new AABB(min, max);
        return true;
    }

    public static AABB ReduceAabb(ReadOnlySpan<Float3> points)
    {
        if (!TryReduceAabb(points, out AABB bounds))
            ThrowEmptyPoints();
        return bounds;
    }

#if NET8_0_OR_GREATER
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> FusedMulAdd(Vector256<float> a, Vector256<float> b, Vector256<float> c)
        => Fma.IsSupported ? Fma.MultiplyAdd(a, b, c) : Vector256.Add(Vector256.Multiply(a, b), c);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> FusedMulAdd(Vector128<float> a, Vector128<float> b, Vector128<float> c)
        => Fma.IsSupported ? Fma.MultiplyAdd(a, b, c)
         : AdvSimd.IsSupported ? AdvSimd.FusedMultiplyAdd(c, a, b)
         : Vector128.Add(Vector128.Multiply(a, b), c);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> TransformPointVec128(Float4x4* m, Vector128<float> px, Vector128<float> py, Vector128<float> pz)
    {
        float* f = (float*)m;
        Vector128<float> c0 = Vector128.Load(f);
        Vector128<float> c1 = Vector128.Load(f + 4);
        Vector128<float> c2 = Vector128.Load(f + 8);
        Vector128<float> c3 = Vector128.Load(f + 12);
        return FusedMulAdd(c0, px, FusedMulAdd(c1, py, FusedMulAdd(c2, pz, c3)));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void LoadAoSFloat3x8(Float3* p, out Vector256<float> x, out Vector256<float> y, out Vector256<float> z)
    {
        x = Vector256.Create(p[0].X, p[1].X, p[2].X, p[3].X, p[4].X, p[5].X, p[6].X, p[7].X);
        y = Vector256.Create(p[0].Y, p[1].Y, p[2].Y, p[3].Y, p[4].Y, p[5].Y, p[6].Y, p[7].Y);
        z = Vector256.Create(p[0].Z, p[1].Z, p[2].Z, p[3].Z, p[4].Z, p[5].Z, p[6].Z, p[7].Z);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreAoSFloat3x8(Float3* p, Vector256<float> x, Vector256<float> y, Vector256<float> z)
    {
        p[0] = new Float3(x.GetElement(0), y.GetElement(0), z.GetElement(0));
        p[1] = new Float3(x.GetElement(1), y.GetElement(1), z.GetElement(1));
        p[2] = new Float3(x.GetElement(2), y.GetElement(2), z.GetElement(2));
        p[3] = new Float3(x.GetElement(3), y.GetElement(3), z.GetElement(3));
        p[4] = new Float3(x.GetElement(4), y.GetElement(4), z.GetElement(4));
        p[5] = new Float3(x.GetElement(5), y.GetElement(5), z.GetElement(5));
        p[6] = new Float3(x.GetElement(6), y.GetElement(6), z.GetElement(6));
        p[7] = new Float3(x.GetElement(7), y.GetElement(7), z.GetElement(7));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void LoadAoSFloat3x4(Float3* p, out Vector128<float> x, out Vector128<float> y, out Vector128<float> z)
    {
        x = Vector128.Create(p[0].X, p[1].X, p[2].X, p[3].X);
        y = Vector128.Create(p[0].Y, p[1].Y, p[2].Y, p[3].Y);
        z = Vector128.Create(p[0].Z, p[1].Z, p[2].Z, p[3].Z);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreAoSFloat3x4(Float3* p, Vector128<float> x, Vector128<float> y, Vector128<float> z)
    {
        p[0] = new Float3(x.GetElement(0), y.GetElement(0), z.GetElement(0));
        p[1] = new Float3(x.GetElement(1), y.GetElement(1), z.GetElement(1));
        p[2] = new Float3(x.GetElement(2), y.GetElement(2), z.GetElement(2));
        p[3] = new Float3(x.GetElement(3), y.GetElement(3), z.GetElement(3));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float HorizontalMin(Vector256<float> v)
    {
        Vector128<float> lo = Vector128.Min(v.GetLower(), v.GetUpper());
        return MathF.Min(MathF.Min(lo.GetElement(0), lo.GetElement(1)), MathF.Min(lo.GetElement(2), lo.GetElement(3)));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float HorizontalMax(Vector256<float> v)
    {
        Vector128<float> hi = Vector128.Max(v.GetLower(), v.GetUpper());
        return MathF.Max(MathF.Max(hi.GetElement(0), hi.GetElement(1)), MathF.Max(hi.GetElement(2), hi.GetElement(3)));
    }
#endif

    private static ReadOnlySpan<float> AsFloats<T>(ReadOnlySpan<T> values) where T : struct
        => MemoryMarshal.Cast<T, float>(values);

    private static Span<float> AsFloats<T>(Span<T> values) where T : struct
        => MemoryMarshal.Cast<T, float>(values);

    private static void AddComponents(ReadOnlySpan<float> left, ReadOnlySpan<float> right, Span<float> destination, int elementCount)
    {
        int i = 0;
#if NET8_0_OR_GREATER
        if (elementCount >= FastSimdThreshold)
            i = AddIntrinsic(left, right, destination);
#endif
        for (; i < left.Length; i++)
            destination[i] = left[i] + right[i];
    }

    private static void MultiplyComponents(ReadOnlySpan<float> left, ReadOnlySpan<float> right, Span<float> destination, int elementCount)
    {
        int i = 0;
#if NET8_0_OR_GREATER
        if (elementCount >= FastSimdThreshold)
            i = MultiplyIntrinsic(left, right, destination);
#endif
        for (; i < left.Length; i++)
            destination[i] = left[i] * right[i];
    }

    private static void ClampComponents(ReadOnlySpan<float> source, float min, float max, Span<float> destination, int elementCount)
    {
        int i = 0;
#if NET8_0_OR_GREATER
        if (elementCount >= FastSimdThreshold)
            i = ClampIntrinsic(source, min, max, destination);
#endif
        for (; i < source.Length; i++)
            destination[i] = Maths.Clamp(source[i], min, max);
    }

#if NET8_0_OR_GREATER
    private static int AddIntrinsic(ReadOnlySpan<float> left, ReadOnlySpan<float> right, Span<float> destination)
    {
        ref float leftRef = ref MemoryMarshal.GetReference(left);
        ref float rightRef = ref MemoryMarshal.GetReference(right);
        ref float destinationRef = ref MemoryMarshal.GetReference(destination);
        int i = 0;

        if (Vector256.IsHardwareAccelerated)
        {
            for (; i <= left.Length - Vector256<float>.Count; i += Vector256<float>.Count)
            {
                Vector256<float> result = Vector256.Add(
                    Vector256.LoadUnsafe(ref leftRef, (nuint)i),
                    Vector256.LoadUnsafe(ref rightRef, (nuint)i));
                result.StoreUnsafe(ref destinationRef, (nuint)i);
            }
            return i;
        }

        if (Vector128.IsHardwareAccelerated)
        {
            for (; i <= left.Length - Vector128<float>.Count; i += Vector128<float>.Count)
            {
                Vector128<float> result = Vector128.Add(
                    Vector128.LoadUnsafe(ref leftRef, (nuint)i),
                    Vector128.LoadUnsafe(ref rightRef, (nuint)i));
                result.StoreUnsafe(ref destinationRef, (nuint)i);
            }
        }
        return i;
    }

    private static int MultiplyIntrinsic(ReadOnlySpan<float> left, ReadOnlySpan<float> right, Span<float> destination)
    {
        ref float leftRef = ref MemoryMarshal.GetReference(left);
        ref float rightRef = ref MemoryMarshal.GetReference(right);
        ref float destinationRef = ref MemoryMarshal.GetReference(destination);
        int i = 0;

        if (Vector256.IsHardwareAccelerated)
        {
            for (; i <= left.Length - Vector256<float>.Count; i += Vector256<float>.Count)
            {
                Vector256<float> result = Vector256.Multiply(
                    Vector256.LoadUnsafe(ref leftRef, (nuint)i),
                    Vector256.LoadUnsafe(ref rightRef, (nuint)i));
                result.StoreUnsafe(ref destinationRef, (nuint)i);
            }
            return i;
        }

        if (Vector128.IsHardwareAccelerated)
        {
            for (; i <= left.Length - Vector128<float>.Count; i += Vector128<float>.Count)
            {
                Vector128<float> result = Vector128.Multiply(
                    Vector128.LoadUnsafe(ref leftRef, (nuint)i),
                    Vector128.LoadUnsafe(ref rightRef, (nuint)i));
                result.StoreUnsafe(ref destinationRef, (nuint)i);
            }
        }
        return i;
    }

    private static int ClampIntrinsic(ReadOnlySpan<float> source, float min, float max, Span<float> destination)
    {
        ref float sourceRef = ref MemoryMarshal.GetReference(source);
        ref float destinationRef = ref MemoryMarshal.GetReference(destination);
        int i = 0;

        if (Vector256.IsHardwareAccelerated)
        {
            Vector256<float> minVec = Vector256.Create(min);
            Vector256<float> maxVec = Vector256.Create(max);
            for (; i <= source.Length - Vector256<float>.Count; i += Vector256<float>.Count)
            {
                Vector256<float> value = Vector256.LoadUnsafe(ref sourceRef, (nuint)i);
                Vector256.Min(maxVec, Vector256.Max(minVec, value)).StoreUnsafe(ref destinationRef, (nuint)i);
            }
            return i;
        }

        if (Vector128.IsHardwareAccelerated)
        {
            Vector128<float> minVec = Vector128.Create(min);
            Vector128<float> maxVec = Vector128.Create(max);
            for (; i <= source.Length - Vector128<float>.Count; i += Vector128<float>.Count)
            {
                Vector128<float> value = Vector128.LoadUnsafe(ref sourceRef, (nuint)i);
                Vector128.Min(maxVec, Vector128.Max(minVec, value)).StoreUnsafe(ref destinationRef, (nuint)i);
            }
        }
        return i;
    }
#endif

    private static void ValidateBinary<T>(ReadOnlySpan<T> left, ReadOnlySpan<T> right, Span<T> destination)
    {
        if (left.Length != right.Length || destination.Length != left.Length)
            ThrowLengthMismatch();
        ValidateOverlap(left, destination);
        ValidateOverlap(right, destination);
    }

    private static void ValidateUnary<T>(ReadOnlySpan<T> source, Span<T> destination)
    {
        if (source.Length != destination.Length)
            ThrowLengthMismatch();
        ValidateOverlap(source, destination);
    }

    private static void ValidateDot<T>(ReadOnlySpan<T> left, ReadOnlySpan<T> right, Span<float> destination)
        where T : struct
    {
        if (left.Length != right.Length || destination.Length != left.Length)
            ThrowLengthMismatch();
        RejectAnyByteOverlap(left, destination);
        RejectAnyByteOverlap(right, destination);
    }

    private static void ValidateOverlap<T>(ReadOnlySpan<T> source, Span<T> destination)
    {
        if (source.Overlaps(destination, out int elementOffset) &&
            (elementOffset != 0 || source.Length != destination.Length))
        {
            ThrowPartialOverlap();
        }
    }

    private static void RejectAnyByteOverlap<TSource, TDestination>(ReadOnlySpan<TSource> source, Span<TDestination> destination)
        where TSource : struct
        where TDestination : struct
    {
        if (MemoryMarshal.AsBytes(source).Overlaps(MemoryMarshal.AsBytes(destination)))
            ThrowPartialOverlap();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ValidateBoneIndex(uint index, int boneCount)
    {
        if (index >= (uint)boneCount)
            ThrowBoneIndex(index, boneCount);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowLengthMismatch()
        => throw new ArgumentException("Source and destination spans must have matching lengths.");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowPartialOverlap()
        => throw new ArgumentException("Spans may be identical or disjoint, but may not partially overlap.");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowEmptyPoints()
        => throw new ArgumentException("At least one point is required.", "points");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowBoneIndex(uint index, int boneCount)
        => throw new ArgumentOutOfRangeException("boneIndices", index, $"Bone index must be less than {boneCount}.");
}
