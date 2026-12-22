// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Globalization;

using XEngine.Vector;

namespace FairyGUI;

// The value types FairyGUI's layout, mesh and tween code is written against. They keep the
// semantics of UnityEngine's Vector2/3/4, Rect, Mathf and Matrix4x4 (lower-case fields, approximate
// vector equality, Unity's rounding, the half-open Rect tests), so the runtime ports unchanged; the
// engine's own Float2/Float3/Float4 are one implicit conversion away.

/// <summary>Unity's Vector2. Converts implicitly to and from <see cref="Float2"/>.</summary>
public struct Vector2 : IEquatable<Vector2>
{
    private const float Epsilon = 1E-05f;
    private const float EpsilonSquared = 9.99999944E-11f;

    public float x;
    public float y;

    public Vector2(float x, float y)
    {
        this.x = x;
        this.y = y;
    }

    public float this[int index]
    {
        readonly get => index == 0 ? x : index == 1 ? y : throw new IndexOutOfRangeException(nameof(index));
        set
        {
            if (index == 0) x = value;
            else if (index == 1) y = value;
            else throw new IndexOutOfRangeException(nameof(index));
        }
    }

    public static Vector2 zero => new(0f, 0f);
    public static Vector2 one => new(1f, 1f);
    public static Vector2 up => new(0f, 1f);
    public static Vector2 down => new(0f, -1f);
    public static Vector2 left => new(-1f, 0f);
    public static Vector2 right => new(1f, 0f);
    public static Vector2 positiveInfinity => new(float.PositiveInfinity, float.PositiveInfinity);
    public static Vector2 negativeInfinity => new(float.NegativeInfinity, float.NegativeInfinity);

    public void Set(float newX, float newY) { x = newX; y = newY; }
    public readonly float magnitude => (float)Math.Sqrt(x * x + y * y);
    public readonly float sqrMagnitude => x * x + y * y;
    public readonly Vector2 normalized
    {
        get
        {
            float magnitude = this.magnitude;
            return magnitude > Epsilon ? this / magnitude : zero;
        }
    }

    public void Normalize()
    {
        float magnitude = this.magnitude;
        this = magnitude > Epsilon ? this / magnitude : zero;
    }

    public override readonly string ToString() => string.Format(CultureInfo.InvariantCulture, "({0:F2}, {1:F2})", x, y);
    public readonly string ToString(string format)
        => string.Format(CultureInfo.InvariantCulture, "({0}, {1})", x.ToString(format, CultureInfo.InvariantCulture), y.ToString(format, CultureInfo.InvariantCulture));

    public static float Distance(Vector2 a, Vector2 b)
    {
        float diffX = a.x - b.x, diffY = a.y - b.y;
        return (float)Math.Sqrt(diffX * diffX + diffY * diffY);
    }

    public static float Dot(Vector2 lhs, Vector2 rhs) => lhs.x * rhs.x + lhs.y * rhs.y;

    /// <summary>The acute angle in degrees between two directions.</summary>
    public static float Angle(Vector2 from, Vector2 to)
    {
        float denominator = (float)Math.Sqrt(from.sqrMagnitude * to.sqrMagnitude);
        if (denominator < Epsilon) return 0f;
        float dot = Mathf.Clamp(Dot(from, to) / denominator, -1f, 1f);
        return (float)Math.Acos(dot) * Mathf.Rad2Deg;
    }

    public static Vector2 ClampMagnitude(Vector2 vector, float maxLength)
    {
        float sqrMagnitude = vector.sqrMagnitude;
        if (sqrMagnitude > maxLength * maxLength)
        {
            float magnitude = (float)Math.Sqrt(sqrMagnitude);
            return vector / magnitude * maxLength;
        }
        return vector;
    }

    public static Vector2 Lerp(Vector2 a, Vector2 b, float t)
        => new(a.x + (b.x - a.x) * Mathf.Clamp01(t), a.y + (b.y - a.y) * Mathf.Clamp01(t));
    public static Vector2 LerpUnclamped(Vector2 a, Vector2 b, float t) => new(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t);

    public static Vector2 MoveTowards(Vector2 current, Vector2 target, float maxDistanceDelta)
    {
        float diffX = target.x - current.x, diffY = target.y - current.y;
        float sqrMagnitude = diffX * diffX + diffY * diffY;
        if (sqrMagnitude == 0f || maxDistanceDelta >= 0f && sqrMagnitude <= maxDistanceDelta * maxDistanceDelta)
            return target;
        float t = maxDistanceDelta / (float)Math.Sqrt(sqrMagnitude);
        return new Vector2(current.x + diffX * t, current.y + diffY * t);
    }

    public static Vector2 Perpendicular(Vector2 inDirection) => new(-inDirection.y, inDirection.x);

    public static Vector2 Reflect(Vector2 inDirection, Vector2 inNormal)
    {
        float factor = -2f * Dot(inNormal, inDirection);
        return new Vector2(factor * inNormal.x + inDirection.x, factor * inNormal.y + inDirection.y);
    }

    public static Vector2 Scale(Vector2 a, Vector2 b) => new(a.x * b.x, a.y * b.y);
    public void Scale(Vector2 scale) { x *= scale.x; y *= scale.y; }
    public static Vector2 Max(Vector2 lhs, Vector2 rhs) => new(Mathf.Max(lhs.x, rhs.x), Mathf.Max(lhs.y, rhs.y));
    public static Vector2 Min(Vector2 lhs, Vector2 rhs) => new(Mathf.Min(lhs.x, rhs.x), Mathf.Min(lhs.y, rhs.y));
    public static float Magnitude(Vector2 vector) => vector.magnitude;
    public static float SqrMagnitude(Vector2 vector) => vector.sqrMagnitude;
    public static Vector2 Normalize(Vector2 value) => value.normalized;

    public static Vector2 operator +(Vector2 a, Vector2 b) => new(a.x + b.x, a.y + b.y);
    public static Vector2 operator -(Vector2 a, Vector2 b) => new(a.x - b.x, a.y - b.y);
    public static Vector2 operator *(Vector2 a, Vector2 b) => new(a.x * b.x, a.y * b.y);
    public static Vector2 operator /(Vector2 a, Vector2 b) => new(a.x / b.x, a.y / b.y);
    public static Vector2 operator -(Vector2 a) => new(-a.x, -a.y);
    public static Vector2 operator *(Vector2 a, float d) => new(a.x * d, a.y * d);
    public static Vector2 operator *(float d, Vector2 a) => new(a.x * d, a.y * d);
    public static Vector2 operator /(Vector2 a, float d) => new(a.x / d, a.y / d);

    /// <summary>Unity's vector equality: true when the squared distance is below 1e-10.</summary>
    public static bool operator ==(Vector2 lhs, Vector2 rhs)
    {
        float diffX = lhs.x - rhs.x, diffY = lhs.y - rhs.y;
        return diffX * diffX + diffY * diffY < EpsilonSquared;
    }

    public static bool operator !=(Vector2 lhs, Vector2 rhs) => !(lhs == rhs);
    public static bool Equals(Vector2 lhs, Vector2 rhs) => lhs == rhs;
    public override readonly bool Equals(object? other) => other is Vector2 vector && x == vector.x && y == vector.y;
    public readonly bool Equals(Vector2 other) => x == other.x && y == other.y;
    public override readonly int GetHashCode() => x.GetHashCode() ^ (y.GetHashCode() << 2);

    public static implicit operator Vector2(Vector3 v) => new(v.x, v.y);
    public static explicit operator Vector3(Vector2 v) => new(v.x, v.y, 0f);
    public static implicit operator Vector2(Vector4 v) => new(v.x, v.y);
    public static explicit operator Vector4(Vector2 v) => new(v.x, v.y, 0f, 0f);

    public static implicit operator Vector2(Float2 v) => new(v.X, v.Y);
    public static implicit operator Float2(Vector2 v) => new(v.x, v.y);
}

/// <summary>Unity's Vector3. Converts implicitly to and from <see cref="Float3"/>.</summary>
public struct Vector3 : IEquatable<Vector3>
{
    private const float Epsilon = 1E-05f;
    private const float EpsilonSquared = 9.99999944E-11f;

    public float x;
    public float y;
    public float z;

    public Vector3(float x, float y, float z)
    {
        this.x = x;
        this.y = y;
        this.z = z;
    }

    public Vector3(float x, float y)
    {
        this.x = x;
        this.y = y;
        z = 0f;
    }

    public float this[int index]
    {
        readonly get => index == 0 ? x : index == 1 ? y : index == 2 ? z : throw new IndexOutOfRangeException(nameof(index));
        set
        {
            if (index == 0) x = value;
            else if (index == 1) y = value;
            else if (index == 2) z = value;
            else throw new IndexOutOfRangeException(nameof(index));
        }
    }

    public static Vector3 zero => new(0f, 0f, 0f);
    public static Vector3 one => new(1f, 1f, 1f);
    public static Vector3 forward => new(0f, 0f, 1f);
    public static Vector3 back => new(0f, 0f, -1f);
    public static Vector3 up => new(0f, 1f, 0f);
    public static Vector3 down => new(0f, -1f, 0f);
    public static Vector3 left => new(-1f, 0f, 0f);
    public static Vector3 right => new(1f, 0f, 0f);
    public static Vector3 positiveInfinity => new(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
    public static Vector3 negativeInfinity => new(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);

    public readonly float magnitude => (float)Math.Sqrt(x * x + y * y + z * z);
    public readonly float sqrMagnitude => x * x + y * y + z * z;
    public readonly Vector3 normalized
    {
        get
        {
            float magnitude = this.magnitude;
            return magnitude > Epsilon ? this / magnitude : zero;
        }
    }

    public void Normalize()
    {
        float magnitude = this.magnitude;
        this = magnitude > Epsilon ? this / magnitude : zero;
    }

    public override readonly string ToString() => string.Format(CultureInfo.InvariantCulture, "({0:F2}, {1:F2}, {2:F2})", x, y, z);
    public readonly string ToString(string format)
        => string.Format(CultureInfo.InvariantCulture, "({0}, {1}, {2})", x.ToString(format, CultureInfo.InvariantCulture), y.ToString(format, CultureInfo.InvariantCulture), z.ToString(format, CultureInfo.InvariantCulture));

    public static Vector3 Cross(Vector3 lhs, Vector3 rhs)
        => new(lhs.y * rhs.z - lhs.z * rhs.y, lhs.z * rhs.x - lhs.x * rhs.z, lhs.x * rhs.y - lhs.y * rhs.x);
    public static float Dot(Vector3 lhs, Vector3 rhs) => lhs.x * rhs.x + lhs.y * rhs.y + lhs.z * rhs.z;

    public static float Distance(Vector3 a, Vector3 b)
    {
        float diffX = a.x - b.x, diffY = a.y - b.y, diffZ = a.z - b.z;
        return (float)Math.Sqrt(diffX * diffX + diffY * diffY + diffZ * diffZ);
    }

    /// <summary>The acute angle in degrees between two directions.</summary>
    public static float Angle(Vector3 from, Vector3 to)
    {
        float denominator = (float)Math.Sqrt(from.sqrMagnitude * to.sqrMagnitude);
        if (denominator < Epsilon) return 0f;
        float dot = Mathf.Clamp(Dot(from, to) / denominator, -1f, 1f);
        return (float)Math.Acos(dot) * Mathf.Rad2Deg;
    }

    public static Vector3 ClampMagnitude(Vector3 vector, float maxLength)
    {
        float sqrMagnitude = vector.sqrMagnitude;
        if (sqrMagnitude > maxLength * maxLength)
        {
            float magnitude = (float)Math.Sqrt(sqrMagnitude);
            return vector / magnitude * maxLength;
        }
        return vector;
    }

    public static Vector3 Lerp(Vector3 a, Vector3 b, float t)
        => new(a.x + (b.x - a.x) * Mathf.Clamp01(t), a.y + (b.y - a.y) * Mathf.Clamp01(t), a.z + (b.z - a.z) * Mathf.Clamp01(t));
    public static Vector3 LerpUnclamped(Vector3 a, Vector3 b, float t)
        => new(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t);

    public static Vector3 MoveTowards(Vector3 current, Vector3 target, float maxDistanceDelta)
    {
        float diffX = target.x - current.x, diffY = target.y - current.y, diffZ = target.z - current.z;
        float sqrMagnitude = diffX * diffX + diffY * diffY + diffZ * diffZ;
        if (sqrMagnitude == 0f || maxDistanceDelta >= 0f && sqrMagnitude <= maxDistanceDelta * maxDistanceDelta)
            return target;
        float t = maxDistanceDelta / (float)Math.Sqrt(sqrMagnitude);
        return new Vector3(current.x + diffX * t, current.y + diffY * t, current.z + diffZ * t);
    }

    public static Vector3 Project(Vector3 vector, Vector3 onNormal)
    {
        float sqrMagnitude = Dot(onNormal, onNormal);
        return sqrMagnitude < Epsilon ? zero : onNormal * Dot(vector, onNormal) / sqrMagnitude;
    }

    public static Vector3 ProjectOnPlane(Vector3 vector, Vector3 planeNormal) => vector - Project(vector, planeNormal);

    public static Vector3 Reflect(Vector3 inDirection, Vector3 inNormal)
    {
        float factor = -2f * Dot(inNormal, inDirection);
        return new Vector3(factor * inNormal.x + inDirection.x, factor * inNormal.y + inDirection.y, factor * inNormal.z + inDirection.z);
    }

    public static Vector3 Scale(Vector3 a, Vector3 b) => new(a.x * b.x, a.y * b.y, a.z * b.z);
    public void Scale(Vector3 scale) { x *= scale.x; y *= scale.y; z *= scale.z; }
    public static Vector3 Max(Vector3 lhs, Vector3 rhs) => new(Mathf.Max(lhs.x, rhs.x), Mathf.Max(lhs.y, rhs.y), Mathf.Max(lhs.z, rhs.z));
    public static Vector3 Min(Vector3 lhs, Vector3 rhs) => new(Mathf.Min(lhs.x, rhs.x), Mathf.Min(lhs.y, rhs.y), Mathf.Min(lhs.z, rhs.z));
    public static float Magnitude(Vector3 vector) => vector.magnitude;
    public static float SqrMagnitude(Vector3 vector) => vector.sqrMagnitude;
    public static Vector3 Normalize(Vector3 value) => value.normalized;

    public static Vector3 operator +(Vector3 a, Vector3 b) => new(a.x + b.x, a.y + b.y, a.z + b.z);
    public static Vector3 operator -(Vector3 a, Vector3 b) => new(a.x - b.x, a.y - b.y, a.z - b.z);
    public static Vector3 operator *(Vector3 a, Vector3 b) => new(a.x * b.x, a.y * b.y, a.z * b.z);
    public static Vector3 operator /(Vector3 a, Vector3 b) => new(a.x / b.x, a.y / b.y, a.z / b.z);
    public static Vector3 operator -(Vector3 a) => new(-a.x, -a.y, -a.z);
    public static Vector3 operator *(Vector3 a, float d) => new(a.x * d, a.y * d, a.z * d);
    public static Vector3 operator *(float d, Vector3 a) => new(a.x * d, a.y * d, a.z * d);
    public static Vector3 operator /(Vector3 a, float d) => new(a.x / d, a.y / d, a.z / d);

    /// <summary>Unity's vector equality: true when the squared distance is below 1e-10.</summary>
    public static bool operator ==(Vector3 lhs, Vector3 rhs)
    {
        float diffX = lhs.x - rhs.x, diffY = lhs.y - rhs.y, diffZ = lhs.z - rhs.z;
        return diffX * diffX + diffY * diffY + diffZ * diffZ < EpsilonSquared;
    }

    public static bool operator !=(Vector3 lhs, Vector3 rhs) => !(lhs == rhs);
    public static bool Equals(Vector3 lhs, Vector3 rhs) => lhs == rhs;
    public override readonly bool Equals(object? other) => other is Vector3 vector && x == vector.x && y == vector.y && z == vector.z;
    public readonly bool Equals(Vector3 other) => x == other.x && y == other.y && z == other.z;
    public override readonly int GetHashCode() => x.GetHashCode() ^ (y.GetHashCode() << 2) ^ (z.GetHashCode() >> 2);

    public static implicit operator Vector3(Vector2 v) => new(v.x, v.y, 0f);
    public static implicit operator Vector3(Vector4 v) => new(v.x, v.y, v.z);
    public static explicit operator Vector2(Vector3 v) => new(v.x, v.y);
    public static explicit operator Vector4(Vector3 v) => new(v.x, v.y, v.z, 0f);

    public static implicit operator Vector3(Float3 v) => new(v.X, v.Y, v.Z);
    public static implicit operator Float3(Vector3 v) => new(v.x, v.y, v.z);
}

/// <summary>Unity's Vector4. Converts implicitly to and from <see cref="Float4"/>.</summary>
public struct Vector4 : IEquatable<Vector4>
{
    private const float Epsilon = 1E-05f;
    private const float EpsilonSquared = 9.99999944E-11f;

    public float x;
    public float y;
    public float z;
    public float w;

    public Vector4(float x, float y, float z, float w)
    {
        this.x = x;
        this.y = y;
        this.z = z;
        this.w = w;
    }

    public Vector4(float x, float y, float z)
    {
        this.x = x;
        this.y = y;
        this.z = z;
        w = 0f;
    }

    public Vector4(float x, float y)
    {
        this.x = x;
        this.y = y;
        z = 0f;
        w = 0f;
    }

    public float this[int index]
    {
        readonly get => index switch
        {
            0 => x,
            1 => y,
            2 => z,
            3 => w,
            _ => throw new IndexOutOfRangeException(nameof(index)),
        };
        set
        {
            switch (index)
            {
                case 0: x = value; break;
                case 1: y = value; break;
                case 2: z = value; break;
                case 3: w = value; break;
                default: throw new IndexOutOfRangeException(nameof(index));
            }
        }
    }

    public static Vector4 zero => new(0f, 0f, 0f, 0f);
    public static Vector4 one => new(1f, 1f, 1f, 1f);
    public static Vector4 positiveInfinity => new(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
    public static Vector4 negativeInfinity => new(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);

    public readonly float magnitude => (float)Math.Sqrt(x * x + y * y + z * z + w * w);
    public readonly float sqrMagnitude => x * x + y * y + z * z + w * w;
    public readonly Vector4 normalized
    {
        get
        {
            float magnitude = this.magnitude;
            return magnitude > Epsilon ? this / magnitude : zero;
        }
    }

    public void Normalize()
    {
        float magnitude = this.magnitude;
        this = magnitude > Epsilon ? this / magnitude : zero;
    }

    public override readonly string ToString() => string.Format(CultureInfo.InvariantCulture, "({0:F2}, {1:F2}, {2:F2}, {3:F2})", x, y, z, w);
    public readonly string ToString(string format)
        => string.Format(CultureInfo.InvariantCulture, "({0}, {1}, {2}, {3})", x.ToString(format, CultureInfo.InvariantCulture), y.ToString(format, CultureInfo.InvariantCulture), z.ToString(format, CultureInfo.InvariantCulture), w.ToString(format, CultureInfo.InvariantCulture));

    public static float Dot(Vector4 a, Vector4 b) => a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w;
    public static float Distance(Vector4 a, Vector4 b) => (a - b).magnitude;
    public static Vector4 Lerp(Vector4 a, Vector4 b, float t)
        => new(a.x + (b.x - a.x) * Mathf.Clamp01(t), a.y + (b.y - a.y) * Mathf.Clamp01(t), a.z + (b.z - a.z) * Mathf.Clamp01(t), a.w + (b.w - a.w) * Mathf.Clamp01(t));
    public static Vector4 LerpUnclamped(Vector4 a, Vector4 b, float t)
        => new(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t, a.w + (b.w - a.w) * t);

    public static Vector4 MoveTowards(Vector4 current, Vector4 target, float maxDistanceDelta)
    {
        float diffX = target.x - current.x, diffY = target.y - current.y, diffZ = target.z - current.z, diffW = target.w - current.w;
        float sqrMagnitude = diffX * diffX + diffY * diffY + diffZ * diffZ + diffW * diffW;
        if (sqrMagnitude == 0f || maxDistanceDelta >= 0f && sqrMagnitude <= maxDistanceDelta * maxDistanceDelta)
            return target;
        float t = maxDistanceDelta / (float)Math.Sqrt(sqrMagnitude);
        return new Vector4(current.x + diffX * t, current.y + diffY * t, current.z + diffZ * t, current.w + diffW * t);
    }

    public static Vector4 Normalize(Vector4 a) => a.normalized;

    public static Vector4 Project(Vector4 a, Vector4 b)
    {
        float sqrMagnitude = Dot(b, b);
        return sqrMagnitude < Epsilon ? zero : b * Dot(a, b) / sqrMagnitude;
    }

    public static Vector4 Scale(Vector4 a, Vector4 b) => new(a.x * b.x, a.y * b.y, a.z * b.z, a.w * b.w);
    public void Scale(Vector4 scale) { x *= scale.x; y *= scale.y; z *= scale.z; w *= scale.w; }
    public static Vector4 Max(Vector4 lhs, Vector4 rhs) => new(Mathf.Max(lhs.x, rhs.x), Mathf.Max(lhs.y, rhs.y), Mathf.Max(lhs.z, rhs.z), Mathf.Max(lhs.w, rhs.w));
    public static Vector4 Min(Vector4 lhs, Vector4 rhs) => new(Mathf.Min(lhs.x, rhs.x), Mathf.Min(lhs.y, rhs.y), Mathf.Min(lhs.z, rhs.z), Mathf.Min(lhs.w, rhs.w));
    public static float Magnitude(Vector4 vector) => vector.magnitude;
    public static float SqrMagnitude(Vector4 vector) => vector.sqrMagnitude;

    public static Vector4 operator +(Vector4 a, Vector4 b) => new(a.x + b.x, a.y + b.y, a.z + b.z, a.w + b.w);
    public static Vector4 operator -(Vector4 a, Vector4 b) => new(a.x - b.x, a.y - b.y, a.z - b.z, a.w - b.w);
    public static Vector4 operator *(Vector4 a, Vector4 b) => new(a.x * b.x, a.y * b.y, a.z * b.z, a.w * b.w);
    public static Vector4 operator /(Vector4 a, Vector4 b) => new(a.x / b.x, a.y / b.y, a.z / b.z, a.w / b.w);
    public static Vector4 operator -(Vector4 a) => new(-a.x, -a.y, -a.z, -a.w);
    public static Vector4 operator *(Vector4 a, float d) => new(a.x * d, a.y * d, a.z * d, a.w * d);
    public static Vector4 operator *(float d, Vector4 a) => new(a.x * d, a.y * d, a.z * d, a.w * d);
    public static Vector4 operator /(Vector4 a, float d) => new(a.x / d, a.y / d, a.z / d, a.w / d);

    /// <summary>Unity's vector equality: true when the squared distance is below 1e-10.</summary>
    public static bool operator ==(Vector4 lhs, Vector4 rhs) => (lhs - rhs).sqrMagnitude < EpsilonSquared;
    public static bool operator !=(Vector4 lhs, Vector4 rhs) => !(lhs == rhs);
    public static bool Equals(Vector4 lhs, Vector4 rhs) => lhs == rhs;
    public override readonly bool Equals(object? other) => other is Vector4 vector && x == vector.x && y == vector.y && z == vector.z && w == vector.w;
    public readonly bool Equals(Vector4 other) => x == other.x && y == other.y && z == other.z && w == other.w;
    public override readonly int GetHashCode() => x.GetHashCode() ^ (y.GetHashCode() << 2) ^ (z.GetHashCode() >> 2) ^ (w.GetHashCode() >> 1);

    public static implicit operator Vector4(Vector3 v) => new(v.x, v.y, v.z, 0f);
    public static implicit operator Vector4(Vector2 v) => new(v.x, v.y, 0f, 0f);
    public static explicit operator Vector3(Vector4 v) => new(v.x, v.y, v.z);
    public static explicit operator Vector2(Vector4 v) => new(v.x, v.y);

    public static implicit operator Vector4(Float4 v) => new(v.X, v.Y, v.Z, v.W);
    public static implicit operator Float4(Vector4 v) => new(v.x, v.y, v.z, v.w);
}

/// <summary>Unity's Rect: x, y (the corner the runtime's y axis starts from), width and height.
/// <see cref="Contains(Vector2)"/> is half-open and <see cref="Overlaps"/> excludes touching edges,
/// as in Unity.</summary>
public struct Rect : IEquatable<Rect>
{
    public float x;
    public float y;
    public float width;
    public float height;

    public Rect(float x, float y, float width, float height)
    {
        this.x = x;
        this.y = y;
        this.width = width;
        this.height = height;
    }

    public Rect(Vector2 position, Vector2 size)
    {
        x = position.x;
        y = position.y;
        width = size.x;
        height = size.y;
    }

    public static Rect zero => new(0f, 0f, 0f, 0f);

    /// <summary>Moving the minimum corner keeps the maximum corner where it was.</summary>
    public float xMin { readonly get => x; set { width += x - value; x = value; } }
    public float yMin { readonly get => y; set { height += y - value; y = value; } }
    public float xMax { readonly get => x + width; set => width = value - x; }
    public float yMax { readonly get => y + height; set => height = value - y; }

    public Vector2 min { readonly get => new(x, y); set => SetMin(value); }
    public Vector2 max { readonly get => new(x + width, y + height); set => SetMax(value); }
    public Vector2 position { readonly get => new(x, y); set { x = value.x; y = value.y; } }
    public Vector2 center
    {
        readonly get => new(x + width * 0.5f, y + height * 0.5f);
        set { x = value.x - width * 0.5f; y = value.y - height * 0.5f; }
    }
    public Vector2 size { readonly get => new(width, height); set { width = value.x; height = value.y; } }

    private void SetMin(Vector2 value)
    {
        width += x - value.x;
        height += y - value.y;
        x = value.x;
        y = value.y;
    }

    private void SetMax(Vector2 value)
    {
        width = value.x - x;
        height = value.y - y;
    }

    public void Set(float x, float y, float width, float height)
    {
        this.x = x;
        this.y = y;
        this.width = width;
        this.height = height;
    }

    public void SetMinMax(Vector2 min, Vector2 max)
    {
        SetMin(min);
        SetMax(max);
    }

    public static Rect MinMaxRect(float xmin, float ymin, float xmax, float ymax) => new(xmin, ymin, xmax - xmin, ymax - ymin);

    public readonly bool Contains(Vector2 point) => point.x >= x && point.x < x + width && point.y >= y && point.y < y + height;

    public readonly bool Overlaps(Rect other) => other.x + other.width > x && other.x < x + width && other.y + other.height > y && other.y < y + height;

    public static bool operator ==(Rect lhs, Rect rhs)
        => lhs.x == rhs.x && lhs.y == rhs.y && lhs.width == rhs.width && lhs.height == rhs.height;
    public static bool operator !=(Rect lhs, Rect rhs) => !(lhs == rhs);
    public override readonly bool Equals(object? other) => other is Rect rect && Equals(rect);
    public readonly bool Equals(Rect other) => x == other.x && y == other.y && width == other.width && height == other.height;
    public override readonly int GetHashCode() => x.GetHashCode() ^ (width.GetHashCode() << 2) ^ (y.GetHashCode() >> 2) ^ (height.GetHashCode() >> 1);
    public override readonly string ToString()
        => string.Format(CultureInfo.InvariantCulture, "(x:{0:F2}, y:{1:F2}, width:{2:F2}, height:{3:F2})", x, y, width, height);
}

/// <summary>UnityEngine.Mathf: the float maths FairyGUI rounds, clamps and lerps with. Matches Unity's
/// conventions, half-way values rounding to even included.</summary>
public static class Mathf
{
    public const float PI = 3.14159274f;
    public const float Deg2Rad = PI * 2f / 360f;
    public const float Rad2Deg = 1f / Deg2Rad;
    public const float Infinity = float.PositiveInfinity;
    public const float NegativeInfinity = float.NegativeInfinity;

    /// <summary>The smallest positive float, Unity's Mathf.Epsilon (not a comparison tolerance).</summary>
    public static readonly float Epsilon = float.Epsilon;

    public static float Sin(float f) => MathF.Sin(f);
    public static float Cos(float f) => MathF.Cos(f);
    public static float Tan(float f) => MathF.Tan(f);
    public static float Asin(float f) => MathF.Asin(f);
    public static float Acos(float f) => MathF.Acos(f);
    public static float Atan(float f) => MathF.Atan(f);
    public static float Atan2(float y, float x) => MathF.Atan2(y, x);
    public static float Sqrt(float f) => MathF.Sqrt(f);
    public static float Abs(float f) => MathF.Abs(f);
    public static int Abs(int value) => Math.Abs(value);
    public static float Pow(float f, float p) => MathF.Pow(f, p);
    public static float Exp(float power) => MathF.Exp(power);
    public static float Log(float f) => MathF.Log(f);
    public static float Log(float f, float p) => MathF.Log(f, p);
    public static float Log10(float f) => MathF.Log10(f);
    public static float Ceil(float f) => MathF.Ceiling(f);
    public static float Floor(float f) => MathF.Floor(f);
    public static float Round(float f) => MathF.Round(f);
    public static int CeilToInt(float f) => (int)MathF.Ceiling(f);
    public static int FloorToInt(float f) => (int)MathF.Floor(f);
    public static int RoundToInt(float f) => (int)MathF.Round(f);
    public static float Sign(float f) => f >= 0f ? 1f : -1f;

    public static float Min(float a, float b) => a < b ? a : b;
    public static int Min(int a, int b) => a < b ? a : b;
    public static float Max(float a, float b) => a > b ? a : b;
    public static int Max(int a, int b) => a > b ? a : b;

    public static float Clamp(float value, float min, float max) => value < min ? min : value > max ? max : value;
    public static int Clamp(int value, int min, int max) => value < min ? min : value > max ? max : value;
    public static float Clamp01(float value) => value < 0f ? 0f : value > 1f ? 1f : value;

    public static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);
    public static float LerpUnclamped(float a, float b, float t) => a + (b - a) * t;
    public static float InverseLerp(float a, float b, float value) => a != b ? Clamp01((value - a) / (b - a)) : 0f;

    public static float MoveTowards(float current, float target, float maxDelta)
        => Abs(target - current) <= maxDelta ? target : current + Sign(target - current) * maxDelta;

    public static float Repeat(float t, float length) => Clamp(t - Floor(t / length) * length, 0f, length);

    public static float PingPong(float t, float length)
    {
        t = Repeat(t, length * 2f);
        return length - Abs(t - length);
    }

    /// <summary>Unity's tolerance: a millionth of the larger magnitude, or eight float epsilons.</summary>
    public static bool Approximately(float a, float b)
        => (double)Abs(b - a) < Math.Max(1E-06 * Math.Max(Abs(a), Abs(b)), (double)Epsilon * 8.0);

    /// <summary>The difference between two angles in degrees, within -180 and 180.</summary>
    public static float DeltaAngle(float current, float target)
    {
        float delta = Repeat(target - current, 360f);
        if (delta > 180f)
            delta -= 360f;
        return delta;
    }
}

/// <summary>Unity's Matrix4x4: column-major storage (<c>mRC</c> = row R, column C), column vectors
/// on the right (<c>M * v</c>), translation in <c>m03..m23</c> — matching XEngine's <see cref="Float4x4"/>.</summary>
public struct Matrix4x4 : IEquatable<Matrix4x4>
{
    public float m00;
    public float m10;
    public float m20;
    public float m30;
    public float m01;
    public float m11;
    public float m21;
    public float m31;
    public float m02;
    public float m12;
    public float m22;
    public float m32;
    public float m03;
    public float m13;
    public float m23;
    public float m33;

    public static Matrix4x4 zero => default;
    public static Matrix4x4 identity => new()
    {
        m00 = 1f, m11 = 1f, m22 = 1f, m33 = 1f,
    };
    public readonly bool isIdentity => this == identity;

    /// <summary>Row and column of the matrix; the storage is column-major.</summary>
    public float this[int row, int column]
    {
        readonly get => this[row + column * 4];
        set => this[row + column * 4] = value;
    }

    /// <summary>Column-major index: row + column * 4.</summary>
    public float this[int index]
    {
        readonly get
        {
            return index switch
            {
                0 => m00, 1 => m10, 2 => m20, 3 => m30,
                4 => m01, 5 => m11, 6 => m21, 7 => m31,
                8 => m02, 9 => m12, 10 => m22, 11 => m32,
                12 => m03, 13 => m13, 14 => m23, 15 => m33,
                _ => throw new IndexOutOfRangeException(nameof(index)),
            };
        }
        set
        {
            switch (index)
            {
                case 0: m00 = value; break;
                case 1: m10 = value; break;
                case 2: m20 = value; break;
                case 3: m30 = value; break;
                case 4: m01 = value; break;
                case 5: m11 = value; break;
                case 6: m21 = value; break;
                case 7: m31 = value; break;
                case 8: m02 = value; break;
                case 9: m12 = value; break;
                case 10: m22 = value; break;
                case 11: m32 = value; break;
                case 12: m03 = value; break;
                case 13: m13 = value; break;
                case 14: m23 = value; break;
                case 15: m33 = value; break;
                default: throw new IndexOutOfRangeException(nameof(index));
            }
        }
    }

    public readonly Vector4 GetColumn(int index) => new(this[0, index], this[1, index], this[2, index], this[3, index]);
    public readonly Vector4 GetRow(int index) => new(this[index, 0], this[index, 1], this[index, 2], this[index, 3]);

    public void SetColumn(int index, Vector4 column)
    {
        this[0, index] = column.x;
        this[1, index] = column.y;
        this[2, index] = column.z;
        this[3, index] = column.w;
    }

    public void SetRow(int index, Vector4 row)
    {
        this[index, 0] = row.x;
        this[index, 1] = row.y;
        this[index, 2] = row.z;
        this[index, 3] = row.w;
    }

    /// <summary>Transforms a direction: rotation and scale, no translation.</summary>
    public readonly Vector3 MultiplyVector(Vector3 v)
        => new(m00 * v.x + m01 * v.y + m02 * v.z, m10 * v.x + m11 * v.y + m12 * v.z, m20 * v.x + m21 * v.y + m22 * v.z);

    /// <summary>Transforms a point without a perspective divide.</summary>
    public readonly Vector3 MultiplyPoint3x4(Vector3 v)
        => new(m00 * v.x + m01 * v.y + m02 * v.z + m03, m10 * v.x + m11 * v.y + m12 * v.z + m13, m20 * v.x + m21 * v.y + m22 * v.z + m23);

    /// <summary>Transforms a point and divides by the resulting w.</summary>
    public readonly Vector3 MultiplyPoint(Vector3 v)
    {
        float w = m30 * v.x + m31 * v.y + m32 * v.z + m33;
        Vector3 point = MultiplyPoint3x4(v);
        return w != 0f ? point / w : point;
    }

    public static Vector4 operator *(Matrix4x4 m, Vector4 v)
        => new(
            m.m00 * v.x + m.m01 * v.y + m.m02 * v.z + m.m03 * v.w,
            m.m10 * v.x + m.m11 * v.y + m.m12 * v.z + m.m13 * v.w,
            m.m20 * v.x + m.m21 * v.y + m.m22 * v.z + m.m23 * v.w,
            m.m30 * v.x + m.m31 * v.y + m.m32 * v.z + m.m33 * v.w);

    public static Vector3 operator *(Matrix4x4 m, Vector3 v) => m.MultiplyPoint(v);
    public static Vector2 operator *(Matrix4x4 m, Vector2 v) => m.MultiplyPoint(v);

    public static Matrix4x4 operator *(Matrix4x4 lhs, Matrix4x4 rhs)
    {
        Matrix4x4 res = default;
        for (int column = 0; column < 4; column++)
        {
            res[0, column] = lhs[0, 0] * rhs[0, column] + lhs[0, 1] * rhs[1, column] + lhs[0, 2] * rhs[2, column] + lhs[0, 3] * rhs[3, column];
            res[1, column] = lhs[1, 0] * rhs[0, column] + lhs[1, 1] * rhs[1, column] + lhs[1, 2] * rhs[2, column] + lhs[1, 3] * rhs[3, column];
            res[2, column] = lhs[2, 0] * rhs[0, column] + lhs[2, 1] * rhs[1, column] + lhs[2, 2] * rhs[2, column] + lhs[2, 3] * rhs[3, column];
            res[3, column] = lhs[3, 0] * rhs[0, column] + lhs[3, 1] * rhs[1, column] + lhs[3, 2] * rhs[2, column] + lhs[3, 3] * rhs[3, column];
        }
        return res;
    }

    public static bool operator ==(Matrix4x4 lhs, Matrix4x4 rhs)
        => lhs.m00 == rhs.m00 && lhs.m01 == rhs.m01 && lhs.m02 == rhs.m02 && lhs.m03 == rhs.m03
        && lhs.m10 == rhs.m10 && lhs.m11 == rhs.m11 && lhs.m12 == rhs.m12 && lhs.m13 == rhs.m13
        && lhs.m20 == rhs.m20 && lhs.m21 == rhs.m21 && lhs.m22 == rhs.m22 && lhs.m23 == rhs.m23
        && lhs.m30 == rhs.m30 && lhs.m31 == rhs.m31 && lhs.m32 == rhs.m32 && lhs.m33 == rhs.m33;

    public static bool operator !=(Matrix4x4 lhs, Matrix4x4 rhs) => !(lhs == rhs);
    public override readonly bool Equals(object? other) => other is Matrix4x4 matrix && this == matrix;
    public readonly bool Equals(Matrix4x4 other) => this == other;
    public override readonly int GetHashCode()
        => m00.GetHashCode() ^ (m11.GetHashCode() << 2) ^ (m22.GetHashCode() >> 2) ^ (m33.GetHashCode() >> 1);

    public override readonly string ToString()
        => string.Format(CultureInfo.InvariantCulture,
            "{0:F5}\t{1:F5}\t{2:F5}\t{3:F5}\n{4:F5}\t{5:F5}\t{6:F5}\t{7:F5}\n{8:F5}\t{9:F5}\t{10:F5}\t{11:F5}\n{12:F5}\t{13:F5}\t{14:F5}\t{15:F5}",
            m00, m01, m02, m03, m10, m11, m12, m13, m20, m21, m22, m23, m30, m31, m32, m33);

    public readonly float determinant => Determinant(this);

    public readonly Matrix4x4 inverse => Invert(this);

    public static float Determinant(Matrix4x4 m)
    {
        float a00 = m.m00, a01 = m.m01, a02 = m.m02, a03 = m.m03;
        float a10 = m.m10, a11 = m.m11, a12 = m.m12, a13 = m.m13;
        float a20 = m.m20, a21 = m.m21, a22 = m.m22, a23 = m.m23;
        float a30 = m.m30, a31 = m.m31, a32 = m.m32, a33 = m.m33;

        float b00 = a00 * a11 - a01 * a10;
        float b01 = a00 * a12 - a02 * a10;
        float b02 = a00 * a13 - a03 * a10;
        float b03 = a01 * a12 - a02 * a11;
        float b04 = a01 * a13 - a03 * a11;
        float b05 = a02 * a13 - a03 * a12;
        float b06 = a20 * a31 - a21 * a30;
        float b07 = a20 * a32 - a22 * a30;
        float b08 = a20 * a33 - a23 * a30;
        float b09 = a21 * a32 - a22 * a31;
        float b10 = a21 * a33 - a23 * a31;
        float b11 = a22 * a33 - a23 * a32;

        return b00 * b11 - b01 * b10 + b02 * b09 + b03 * b08 - b04 * b07 + b05 * b06;
    }

    /// <summary>The inverse; a matrix without one (a zero scale, say) comes back as all zeros.</summary>
    public static Matrix4x4 Invert(Matrix4x4 m)
    {
        float a00 = m.m00, a01 = m.m01, a02 = m.m02, a03 = m.m03;
        float a10 = m.m10, a11 = m.m11, a12 = m.m12, a13 = m.m13;
        float a20 = m.m20, a21 = m.m21, a22 = m.m22, a23 = m.m23;
        float a30 = m.m30, a31 = m.m31, a32 = m.m32, a33 = m.m33;

        float b00 = a00 * a11 - a01 * a10;
        float b01 = a00 * a12 - a02 * a10;
        float b02 = a00 * a13 - a03 * a10;
        float b03 = a01 * a12 - a02 * a11;
        float b04 = a01 * a13 - a03 * a11;
        float b05 = a02 * a13 - a03 * a12;
        float b06 = a20 * a31 - a21 * a30;
        float b07 = a20 * a32 - a22 * a30;
        float b08 = a20 * a33 - a23 * a30;
        float b09 = a21 * a32 - a22 * a31;
        float b10 = a21 * a33 - a23 * a31;
        float b11 = a22 * a33 - a23 * a32;

        float det = b00 * b11 - b01 * b10 + b02 * b09 + b03 * b08 - b04 * b07 + b05 * b06;
        if (det == 0f)
            return zero;
        float invDet = 1f / det;

        Matrix4x4 r = default;
        r.m00 = (a11 * b11 - a12 * b10 + a13 * b09) * invDet;
        r.m01 = (a02 * b10 - a01 * b11 - a03 * b09) * invDet;
        r.m02 = (a31 * b05 - a32 * b04 + a33 * b03) * invDet;
        r.m03 = (a22 * b04 - a21 * b05 - a23 * b03) * invDet;
        r.m10 = (a12 * b08 - a10 * b11 - a13 * b07) * invDet;
        r.m11 = (a00 * b11 - a02 * b08 + a03 * b07) * invDet;
        r.m12 = (a32 * b02 - a30 * b05 - a33 * b01) * invDet;
        r.m13 = (a20 * b05 - a22 * b02 + a23 * b01) * invDet;
        r.m20 = (a10 * b10 - a11 * b08 + a13 * b06) * invDet;
        r.m21 = (a01 * b08 - a00 * b10 - a03 * b06) * invDet;
        r.m22 = (a30 * b04 - a31 * b02 + a33 * b00) * invDet;
        r.m23 = (a21 * b02 - a20 * b04 - a23 * b00) * invDet;
        r.m30 = (a11 * b07 - a10 * b09 - a12 * b06) * invDet;
        r.m31 = (a00 * b09 - a01 * b07 + a02 * b06) * invDet;
        r.m32 = (a31 * b01 - a30 * b03 - a32 * b00) * invDet;
        r.m33 = (a20 * b03 - a21 * b01 + a22 * b00) * invDet;
        return r;
    }

    /// <summary>Translation, rotation (the engine's <see cref="Quaternion"/>, x, y, z, w order),
    /// then scale, applied in that order (<c>T * R * S * v</c>).</summary>
    public static Matrix4x4 TRS(Vector3 pos, Quaternion q, Vector3 scale)
    {
        float x = q.X * 2f, y = q.Y * 2f, z = q.Z * 2f;
        float xx = q.X * x, yy = q.Y * y, zz = q.Z * z;
        float xy = q.X * y, xz = q.X * z, yz = q.Y * z;
        float wx = q.W * x, wy = q.W * y, wz = q.W * z;

        Matrix4x4 m = default;
        m.m00 = (1f - (yy + zz)) * scale.x;
        m.m10 = (xy + wz) * scale.x;
        m.m20 = (xz - wy) * scale.x;

        m.m01 = (xy - wz) * scale.y;
        m.m11 = (1f - (xx + zz)) * scale.y;
        m.m21 = (yz + wx) * scale.y;

        m.m02 = (xz + wy) * scale.z;
        m.m12 = (yz - wx) * scale.z;
        m.m22 = (1f - (xx + yy)) * scale.z;

        m.m03 = pos.x;
        m.m13 = pos.y;
        m.m23 = pos.z;
        m.m33 = 1f;
        return m;
    }

    public static Matrix4x4 Translate(Vector3 vector) => new() { m00 = 1f, m11 = 1f, m22 = 1f, m33 = 1f, m03 = vector.x, m13 = vector.y, m23 = vector.z };
    public static Matrix4x4 Scale(Vector3 vector) => new() { m00 = vector.x, m11 = vector.y, m22 = vector.z, m33 = 1f };
    public static Matrix4x4 Rotate(Quaternion q) => TRS(Vector3.zero, q, Vector3.one);

    /// <summary>Converts to XEngine's column-major <see cref="Float4x4"/> directly.</summary>
    public readonly Float4x4 ToFloat4x4()
        => new(
            new Float4(m00, m10, m20, m30),
            new Float4(m01, m11, m21, m31),
            new Float4(m02, m12, m22, m32),
            new Float4(m03, m13, m23, m33));

    public static Matrix4x4 FromFloat4x4(Float4x4 m)
    {
        Matrix4x4 r = default;
        r.m00 = m.c0.X; r.m10 = m.c0.Y; r.m20 = m.c0.Z; r.m30 = m.c0.W;
        r.m01 = m.c1.X; r.m11 = m.c1.Y; r.m21 = m.c1.Z; r.m31 = m.c1.W;
        r.m02 = m.c2.X; r.m12 = m.c2.Y; r.m22 = m.c2.Z; r.m32 = m.c2.W;
        r.m03 = m.c3.X; r.m13 = m.c3.Y; r.m23 = m.c3.Z; r.m33 = m.c3.W;
        return r;
    }

    public static implicit operator Float4x4(Matrix4x4 m) => m.ToFloat4x4();
    public static implicit operator Matrix4x4(Float4x4 m) => FromFloat4x4(m);
}
