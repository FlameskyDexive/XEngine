using XEngine.Vector;

namespace XEngine.Clay.Formats.Fbx;

internal static class FbxClusterBindPose
{
    /// <summary>Decode the serialized relative cluster offset. The FBX SDK
    /// stores each Cluster matrix as TRS, discarding shear at each setter:
    /// link = TRS(rawLink), mesh = TRS(rawLink * rawOffset).</summary>
    internal static Float4x4 Decode(Float4x4 rawLink, Float4x4 rawOffset)
        => RestoreTrs(rawLink).Invert() * RestoreTrs(rawLink * rawOffset);

    private static Float4x4 RestoreTrs(Float4x4 m)
    {
        Float3 x = m.c0.XYZ, y = m.c1.XYZ, z = m.c2.XYZ;
        float sign = Float3.Dot(Float3.Cross(x, y), z) < 0 ? -1f : 1f;
        Float3 s = new(Float3.Length(x) * sign, Float3.Length(y) * sign, Float3.Length(z) * sign);
        if (s.X == 0 || s.Y == 0 || s.Z == 0)
            throw new InvalidDataException("FBX cluster bind matrix has a zero scale axis.");
        x /= s.X; y /= s.Y; z /= s.Z;
        float rx = MathF.Atan2(y.Z, z.Z);
        float ry = MathF.Atan2(-x.Z, MathF.Sqrt(x.X * x.X + x.Y * x.Y));
        float rz = MathF.Atan2(x.Y, x.X);
        Quaternion r = Quaternion.AxisAngle(Float3.UnitZ, rz)
            * Quaternion.AxisAngle(Float3.UnitY, ry) * Quaternion.AxisAngle(Float3.UnitX, rx);
        return Float4x4.CreateTRS(m.c3.XYZ, r, s);
    }
}
