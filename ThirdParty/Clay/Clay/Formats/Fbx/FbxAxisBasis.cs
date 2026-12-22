using XEngine.Vector;

namespace XEngine.Clay.Formats.Fbx;

/// <summary>Signed source FBX axes. Kept until the import conversion boundary.</summary>
internal readonly struct FbxAxisBasis
{
    private readonly int _x, _y, _z;
    private readonly int _sx, _sy, _sz;
    internal int Determinant { get; }

    internal FbxAxisBasis(int up, int upSign, int front, int frontSign, int coord, int coordSign)
    {
        if ((uint)up > 2 || (uint)front > 2 || (uint)coord > 2
            || up == front || up == coord || front == coord
            || upSign is not (-1 or 1) || frontSign is not (-1 or 1) || coordSign is not (-1 or 1))
            throw new ArgumentException("FBX axes must be distinct signed X/Y/Z axes.");
        _x = coord; _y = up; _z = front;
        _sx = coordSign; _sy = upSign; _sz = -frontSign;
        int inversions = (coord > up ? 1 : 0) + (coord > front ? 1 : 0) + (up > front ? 1 : 0);
        Determinant = (inversions % 2 == 0 ? 1 : -1) * _sx * _sy * _sz;
    }

    private static float Component(Float3 v, int axis) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;
    internal Float3 Position(Float3 v) => new(_sx * Component(v, _x), _sy * Component(v, _y), _sz * Component(v, _z));
    internal Float3 Scale(Float3 v) => new(Component(v, _x), Component(v, _y), Component(v, _z));
    internal Float3 Euler(Float3 degrees) => Position(degrees) * Determinant;
    internal Float3 RootPosition(Float3 v)
    {
        Float3 p = Position(v);
        return new(-p.X, p.Y, -p.Z);
    }

    internal Float4x4 Matrix => new(new Float4(Position(Float3.UnitX), 0),
        new Float4(Position(Float3.UnitY), 0), new Float4(Position(Float3.UnitZ), 0), new Float4(0, 0, 0, 1));

    // Unity's unbaked source roots retain a proper compensation rotation, while
    // ordinary child coordinates and mesh streams use MirrorX. Verified across
    // all 48 signed axis permutations in Unity 7000.0.0a8.
    internal Quaternion RootRotation
    {
        get
        {
            Float3 x = RootPosition(-Float3.UnitX) * -Determinant;
            Float3 y = RootPosition(Float3.UnitY) * -Determinant;
            Float3 z = RootPosition(Float3.UnitZ) * -Determinant;
            return Quaternion.FromMatrix(new Float4x4(new Float4(x, 0), new Float4(y, 0), new Float4(z, 0), new Float4(0, 0, 0, 1)));
        }
    }
}
