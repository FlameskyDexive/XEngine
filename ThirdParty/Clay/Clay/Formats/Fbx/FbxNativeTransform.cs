using XEngine.Vector;

namespace XEngine.Clay.Formats.Fbx;

/// <summary>Native FBX static Euler reconstruction, distinct from animation sampling.</summary>
internal static class FbxNativeTransform
{
    internal static void Decompose(Float4x4 matrix, out Float3 position, out Quaternion rotation, out Float3 scale)
    {
        position = matrix.c3.XYZ;
        float sign = Float3.Dot(Float3.Cross(matrix.c0.XYZ, matrix.c1.XYZ), matrix.c2.XYZ) < 0 ? -1 : 1;
        scale = new Float3(Float3.Length(matrix.c0.XYZ), Float3.Length(matrix.c1.XYZ), Float3.Length(matrix.c2.XYZ)) * sign;
        if (scale.X == 0 || scale.Y == 0 || scale.Z == 0)
        {
            XEngine.Clay.PostProcess.SceneBakerHelpers.DecomposeMatrix(matrix, out position, out rotation, out scale);
            return;
        }
        Float4x4 normalized = new(new Float4(matrix.c0.XYZ / scale.X, 0),
            new Float4(matrix.c1.XYZ / scale.Y, 0), new Float4(matrix.c2.XYZ / scale.Z, 0), new Float4(0, 0, 0, 1));
        rotation = Quaternion.FromMatrix(normalized);
    }

    internal static Quaternion RecomposeXYZ(Quaternion rotation, int order)
    {
        Float3 radians = EulerDegrees(rotation, order) * (MathF.PI / 180f);
        return Quaternion.AxisAngle(Float3.UnitZ, radians.Z)
            * Quaternion.AxisAngle(Float3.UnitY, radians.Y) * Quaternion.AxisAngle(Float3.UnitX, radians.X);
    }

    internal static Float3 EulerDegrees(Quaternion rotation, int order)
    {
        if ((uint)order > 5) order = 0;
        Float4x4 m = Float4x4.CreateFromQuaternion(rotation);
        int i = order is 0 or 1 ? 0 : order is 2 or 3 ? 1 : 2;
        bool parity = order is 1 or 3 or 5;
        int j = (i + (parity ? 2 : 1)) % 3, k = (i + (parity ? 1 : 2)) % 3;
        float cy = MathF.Sqrt(At(m, i, i) * At(m, i, i) + At(m, j, i) * At(m, j, i));
        float a = cy > 0.000001f ? MathF.Atan2(At(m, k, j), At(m, k, k))
            : MathF.Atan2(-At(m, j, k), At(m, j, j));
        float b = MathF.Atan2(-At(m, k, i), cy);
        float c = cy > 0.000001f ? MathF.Atan2(At(m, j, i), At(m, i, i)) : 0;
        if (parity) { a = -a; b = -b; c = -c; }
        Float3 angles = Float3.Zero;
        Set(ref angles, i, a); Set(ref angles, j, b); Set(ref angles, k, c);
        return angles * (180f / MathF.PI);
    }

    private static float At(Float4x4 m, int row, int column)
    {
        Float4 c = column == 0 ? m.c0 : column == 1 ? m.c1 : m.c2;
        return row == 0 ? c.X : row == 1 ? c.Y : c.Z;
    }

    private static void Set(ref Float3 v, int axis, float value)
    {
        if (axis == 0) v.X = value; else if (axis == 1) v.Y = value; else v.Z = value;
    }
}
