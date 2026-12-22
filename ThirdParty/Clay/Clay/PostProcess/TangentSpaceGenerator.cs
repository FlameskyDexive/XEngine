using XEngine.Clay.Internal.MikkTSpace;
using XEngine.Vector;
using Mikk = XEngine.Clay.Internal.MikkTSpace.MikkTSpace;

namespace XEngine.Clay.PostProcess;

/// <summary>Import-time, per-corner MikkTSpace and deterministic seam splitting.</summary>
internal static class TangentSpaceGenerator
{
    internal sealed record Result(Float4[] Tangents, int[] SourceVertices, uint[] Indices, long PeakScratchBytes);

    internal static Result Generate(IReadOnlyList<Float3> positions, IReadOnlyList<Float3> normals,
        IReadOnlyList<Float2> uv, IReadOnlyList<uint> indices)
    {
        ArgumentNullException.ThrowIfNull(positions);
        ArgumentNullException.ThrowIfNull(normals);
        ArgumentNullException.ThrowIfNull(uv);
        ArgumentNullException.ThrowIfNull(indices);
        int count = positions.Count;
        if (normals.Count != count || uv.Count != count || indices.Count % 3 != 0)
            throw new ArgumentException("MikkTSpace requires parallel position/normal/UV streams and triangle indices.");
        // Reference uses 32-bit products and face<<2 encoding internally. Reject before allocating.
        if (indices.Count > int.MaxValue / 32)
            throw new ArgumentOutOfRangeException(nameof(indices), "Mesh exceeds MikkTSpace scratch indexing limits.");
        for (int i = 0; i < count; i++)
        {
            var p = positions[i]; var n = normals[i]; var t = uv[i];
            if (!Finite(p) || !Finite(n) || !float.IsFinite(t.X) || !float.IsFinite(t.Y))
                throw new ArgumentException("MikkTSpace input attributes must be finite.");
        }
        for (int i = 0; i < indices.Count; i++)
            if (indices[i] >= count) throw new ArgumentException("MikkTSpace triangle index is outside the vertex stream.");

        var corners = new Float4[indices.Count];
        int Vertex(int face, int corner) => (int)indices[face * 3 + corner];
        using var scratch = new ScratchScope();
        if (indices.Count > 0)
        {
            bool success = Mikk.genTangSpaceDefault(new Mikk.SMikkTSpaceContext
            {
                m_getNumFaces = () => indices.Count / 3,
                m_getNumVerticesOfFace = _ => 3,
                m_getPosition = (f, c) => { var v = positions[Vertex(f, c)]; return new(v.X, v.Y, v.Z); },
                m_getNormal = (f, c) => { var v = normals[Vertex(f, c)]; return new(v.X, v.Y, v.Z); },
                m_getTexCoord = (f, c) => { var v = uv[Vertex(f, c)]; return new(v.X, v.Y); },
                m_setTSpaceBasic = (v, w, f, c) => corners[f * 3 + c] = new(v.x, v.y, v.z, w),
            });
            if (!success) throw new InvalidOperationException("MikkTSpace could not generate tangent frames.");
        }

        // Retain every original slot (including unreferenced vertices), append only seam copies.
        var source = new List<int>(count);
        var tangents = new List<Float4>(count);
        var assigned = new bool[count];
        for (int i = 0; i < count; i++) { source.Add(i); tangents.Add(new(1, 0, 0, 1)); }
        var variants = new Dictionary<(int, Float4), uint>();
        var rewritten = new uint[indices.Count];
        for (int i = 0; i < corners.Length; i++)
        {
            int original = (int)indices[i];
            Float4 tangent = corners[i];
            if (!Finite(new(tangent.X, tangent.Y, tangent.Z)) || !float.IsFinite(tangent.W))
                throw new InvalidOperationException("MikkTSpace produced a non-finite tangent.");
            if (!assigned[original])
            {
                assigned[original] = true;
                tangents[original] = tangent;
                rewritten[i] = (uint)original;
                variants.Add((original, tangent), (uint)original);
            }
            else if (variants.TryGetValue((original, tangent), out uint existing)) rewritten[i] = existing;
            else
            {
                uint next = checked((uint)source.Count);
                variants.Add((original, tangent), next);
                source.Add(original); tangents.Add(tangent); rewritten[i] = next;
            }
        }
        return new(tangents.ToArray(), source.ToArray(), rewritten, scratch.PeakBytes);
    }

    internal static T[] Remap<T>(IReadOnlyList<T> stream, int[] sourceVertices, int originalCount, int stride = 1)
    {
        if (stride <= 0 || stream.Count != checked(originalCount * stride))
            throw new ArgumentException("Vertex stream length does not match the source mesh.");
        var result = new T[checked(sourceVertices.Length * stride)];
        for (int i = 0; i < sourceVertices.Length; i++)
            for (int k = 0; k < stride; k++) result[i * stride + k] = stream[sourceVertices[i] * stride + k];
        return result;
    }

    private static bool Finite(Float3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}
