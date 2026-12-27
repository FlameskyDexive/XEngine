// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Runtime.CompilerServices;

namespace XEngine.Vector;

public static partial class Maths
{
    /// <summary>Unit up direction <c>(0, 1, 0)</c>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Float3 Up() => new(0f, 1f, 0f);

    /// <summary>Unit down direction <c>(0, -1, 0)</c>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Float3 Down() => new(0f, -1f, 0f);

    /// <summary>Unit forward direction <c>(0, 0, 1)</c>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Float3 Forward() => new(0f, 0f, 1f);

    /// <summary>Unit back direction <c>(0, 0, -1)</c>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Float3 Back() => new(0f, 0f, -1f);

    /// <summary>Unit right direction <c>(1, 0, 0)</c>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Float3 Right() => new(1f, 0f, 0f);

    /// <summary>Unit left direction <c>(-1, 0, 0)</c>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Float3 Left() => new(-1f, 0f, 0f);

    /// <summary>Converts degrees to radians.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Radians(float degrees) => degrees * (float)Deg2Rad;

    /// <summary>Converts degrees to radians.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Radians(double degrees) => degrees * (System.Math.PI / 180.0);

    /// <summary>Converts component-wise degrees to radians.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Float2 Radians(Float2 degrees) => new(Radians(degrees.X), Radians(degrees.Y));

    /// <summary>Converts component-wise degrees to radians.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Float3 Radians(Float3 degrees) => new(Radians(degrees.X), Radians(degrees.Y), Radians(degrees.Z));

    /// <summary>Converts component-wise degrees to radians.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Float4 Radians(Float4 degrees) => new(Radians(degrees.X), Radians(degrees.Y), Radians(degrees.Z), Radians(degrees.W));

    /// <summary>Converts radians to degrees.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Degrees(float radians) => radians * (float)Rad2Deg;

    /// <summary>Converts radians to degrees.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Degrees(double radians) => radians * (180.0 / System.Math.PI);

    /// <summary>Converts component-wise radians to degrees.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Float2 Degrees(Float2 radians) => new(Degrees(radians.X), Degrees(radians.Y));

    /// <summary>Converts component-wise radians to degrees.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Float3 Degrees(Float3 radians) => new(Degrees(radians.X), Degrees(radians.Y), Degrees(radians.Z));

    /// <summary>Converts component-wise radians to degrees.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Float4 Degrees(Float4 radians) => new(Degrees(radians.X), Degrees(radians.Y), Degrees(radians.Z), Degrees(radians.W));

    /// <summary>Euclidean distance between two 2D vectors.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Distance(Float2 a, Float2 b) => Float2.Distance(a, b);

    /// <summary>Euclidean distance between two 3D vectors.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Distance(Float3 a, Float3 b) => Float3.Distance(a, b);

    /// <summary>Euclidean distance between two 4D vectors.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Distance(Float4 a, Float4 b) => Float4.Distance(a, b);

    /// <summary>Squared Euclidean distance between two 2D vectors.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float DistanceSq(Float2 a, Float2 b) => Float2.DistanceSquared(a, b);

    /// <summary>Squared Euclidean distance between two 3D vectors.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float DistanceSq(Float3 a, Float3 b) => Float3.DistanceSquared(a, b);

    /// <summary>Squared Euclidean distance between two 4D vectors.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float DistanceSq(Float4 a, Float4 b) => Float4.DistanceSquared(a, b);

    /// <summary>Magnitude of a 2D vector.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Length(Float2 v) => Float2.Length(v);

    /// <summary>Magnitude of a 3D vector.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Length(Float3 v) => Float3.Length(v);

    /// <summary>Magnitude of a 4D vector.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Length(Float4 v) => Float4.Length(v);

    /// <summary>Squared magnitude of a 2D vector.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float LengthSq(Float2 v) => Float2.LengthSquared(v);

    /// <summary>Squared magnitude of a 3D vector.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float LengthSq(Float3 v) => Float3.LengthSquared(v);

    /// <summary>Squared magnitude of a 4D vector.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float LengthSq(Float4 v) => Float4.LengthSquared(v);

    /// <summary>Dot product of two 2D vectors.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Dot(Float2 a, Float2 b) => Float2.Dot(a, b);

    /// <summary>Dot product of two 3D vectors.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Dot(Float3 a, Float3 b) => Float3.Dot(a, b);

    /// <summary>Dot product of two 4D vectors.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Dot(Float4 a, Float4 b) => Float4.Dot(a, b);

    /// <summary>Dot product of two quaternions.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Dot(Quaternion a, Quaternion b) => Quaternion.Dot(a, b);

    /// <summary>Cross product of two 3D vectors.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Float3 Cross(Float3 a, Float3 b) => Float3.Cross(a, b);

    /// <summary>Normalizes a 2D vector.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Float2 Normalize(Float2 v) => Float2.Normalize(v);

    /// <summary>Normalizes a 3D vector.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Float3 Normalize(Float3 v) => Float3.Normalize(v);

    /// <summary>Normalizes a 4D vector.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Float4 Normalize(Float4 v) => Float4.Normalize(v);

    /// <summary>Normalizes a quaternion.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Quaternion Normalize(Quaternion q) => Quaternion.Normalize(q);

    /// <summary>Safely normalizes a 2D vector, returning <paramref name="defaultValue"/> when near zero.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Float2 NormalizeSafe(Float2 v, Float2 defaultValue = default) => Float2.NormalizeSafe(v, defaultValue);

    /// <summary>Safely normalizes a 3D vector, returning <paramref name="defaultValue"/> when near zero.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Float3 NormalizeSafe(Float3 v, Float3 defaultValue = default) => Float3.NormalizeSafe(v, defaultValue);

    /// <summary>Safely normalizes a 4D vector, returning <paramref name="defaultValue"/> when near zero.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Float4 NormalizeSafe(Float4 v, Float4 defaultValue = default) => Float4.NormalizeSafe(v, defaultValue);

    /// <summary>Spherical linear interpolation between two quaternions.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Quaternion Slerp(Quaternion a, Quaternion b, float t) => Quaternion.Slerp(a, b, t);

    /// <summary>Normalized linear interpolation between two quaternions.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Quaternion Nlerp(Quaternion a, Quaternion b, float t) => Quaternion.Nlerp(a, b, t);

    /// <summary>Rotates a 3D vector by a quaternion.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Float3 Mul(Quaternion q, Float3 v) => q * v;

    /// <summary>Combines two quaternion rotations.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Quaternion Mul(Quaternion a, Quaternion b) => a * b;

    /// <summary>Multiplies a 3x3 matrix by a 3D vector.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Float3 Mul(Float3x3 m, Float3 v) => m * v;

    /// <summary>Multiplies a 4x4 matrix by a 4D vector.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Float4 Mul(Float4x4 m, Float4 v) => m * v;
}
