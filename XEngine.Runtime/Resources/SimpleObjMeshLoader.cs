// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

using XEngine.Runtime.RHI;
using XEngine.Vector;

namespace XEngine.Runtime.Resources;

/// <summary>
/// Minimal zero-dependency Wavefront OBJ loader for built-in embedded primitive meshes
/// (<c>Cube.obj</c>, <c>Sphere.obj</c>, <c>Cylinder.obj</c>, <c>Plane.obj</c>, <c>SkyDome.obj</c>).
/// Keeps Players from pulling the full Clay (FBX/glTF/OBJ) and Unwrapper libraries into NativeAOT
/// binaries when user code does not perform runtime 3D model importing.
/// </summary>
internal static class SimpleObjMeshLoader
{
    private readonly record struct VertexKey(int Pos, int Uv, int Norm);

    internal static Mesh Load(
        Stream stream,
        string name,
        bool recalculateNormals = false,
        bool calculateTangents = false)
    {
        ArgumentNullException.ThrowIfNull(stream);

        var positions = new List<Float3>(64);
        var uvs = new List<Float2>(64);
        var normals = new List<Float3>(64);

        var outPositions = new List<Float3>(128);
        var outUvs = new List<Float2>(128);
        var outNormals = new List<Float3>(128);
        var outIndices = new List<uint>(256);
        var dedup = new Dictionary<VertexKey, uint>(128);
        var faceVerts = new List<uint>(8);
        bool hasAnyUv = false;
        bool hasAnyNormal = false;

        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true);
        string? rawLine;
        while ((rawLine = reader.ReadLine()) != null)
        {
            ReadOnlySpan<char> line = rawLine.AsSpan();
            int comment = line.IndexOf('#');
            if (comment >= 0) line = line.Slice(0, comment);
            line = line.Trim();
            if (line.Length < 2) continue;

            if (line[0] == 'v')
            {
                if (char.IsWhiteSpace(line[1]))
                {
                    if (TryParse3(line.Slice(2), out float x, out float y, out float z))
                        positions.Add(new Float3(x, y, -z)); // RH OBJ -> LH XEngine (+Z forward)
                }
                else if (line[1] == 't' && line.Length > 2 && char.IsWhiteSpace(line[2]))
                {
                    if (TryParse2(line.Slice(3), out float u, out float v))
                        uvs.Add(new Float2(u, v));
                }
                else if (line[1] == 'n' && line.Length > 2 && char.IsWhiteSpace(line[2]))
                {
                    if (TryParse3(line.Slice(3), out float nx, out float ny, out float nz))
                        normals.Add(new Float3(nx, ny, -nz));
                }
            }
            else if (line[0] == 'f' && char.IsWhiteSpace(line[1]))
            {
                faceVerts.Clear();
                ReadOnlySpan<char> rest = line.Slice(2);
                int idx = 0;
                while (idx < rest.Length)
                {
                    while (idx < rest.Length && char.IsWhiteSpace(rest[idx])) idx++;
                    if (idx >= rest.Length) break;
                    int tokenStart = idx;
                    while (idx < rest.Length && !char.IsWhiteSpace(rest[idx])) idx++;
                    ReadOnlySpan<char> token = rest.Slice(tokenStart, idx - tokenStart);

                    ParseFaceVertex(token, positions.Count, uvs.Count, normals.Count, out int pIdx, out int uvIdx, out int nIdx);
                    if (pIdx < 0 || pIdx >= positions.Count) continue;
                    if (uvIdx >= 0) hasAnyUv = true;
                    if (nIdx >= 0) hasAnyNormal = true;

                    var key = new VertexKey(pIdx, uvIdx, nIdx);
                    if (!dedup.TryGetValue(key, out uint vIndex))
                    {
                        vIndex = (uint)outPositions.Count;
                        dedup[key] = vIndex;
                        outPositions.Add(positions[pIdx]);
                        outUvs.Add(uvIdx >= 0 && uvIdx < uvs.Count ? uvs[uvIdx] : Float2.Zero);
                        outNormals.Add(nIdx >= 0 && nIdx < normals.Count ? normals[nIdx] : Float3.UnitY);
                    }
                    faceVerts.Add(vIndex);
                }

                // Fan-triangulate and flip winding to match the Z-axis mirror (RH -> LH).
                for (int k = 1; k + 1 < faceVerts.Count; k++)
                {
                    outIndices.Add(faceVerts[0]);
                    outIndices.Add(faceVerts[k + 1]);
                    outIndices.Add(faceVerts[k]);
                }
            }
        }

        var mesh = new Mesh
        {
            Name = name,
            MeshTopology = Topology.Triangles,
            IndexFormat = outPositions.Count > ushort.MaxValue ? IndexFormat.UInt32 : IndexFormat.UInt16,
        };

        if (outPositions.Count == 0)
            return mesh;

        mesh.Vertices = outPositions.ToArray();
        if (hasAnyUv)
            mesh.UV = outUvs.ToArray();
        if (hasAnyNormal && !recalculateNormals)
            mesh.Normals = outNormals.ToArray();
        mesh.Indices = outIndices.ToArray();
        mesh.SetSubMesh(0, new SubMeshDescriptor(0, outIndices.Count, Topology.Triangles));

        if (recalculateNormals || !hasAnyNormal)
            mesh.RecalculateNormals();
        if (calculateTangents && hasAnyUv)
            mesh.RecalculateTangents();
        mesh.RecalculateBounds();
        return mesh;
    }

    private static void ParseFaceVertex(
        ReadOnlySpan<char> token,
        int posCount,
        int uvCount,
        int normCount,
        out int pIdx,
        out int uvIdx,
        out int nIdx)
    {
        pIdx = -1;
        uvIdx = -1;
        nIdx = -1;

        int slash1 = token.IndexOf('/');
        if (slash1 < 0)
        {
            pIdx = ResolveIndex(token, posCount);
            return;
        }

        pIdx = ResolveIndex(token.Slice(0, slash1), posCount);
        ReadOnlySpan<char> after1 = token.Slice(slash1 + 1);
        int slash2 = after1.IndexOf('/');
        if (slash2 < 0)
        {
            uvIdx = ResolveIndex(after1, uvCount);
            return;
        }

        if (slash2 > 0)
            uvIdx = ResolveIndex(after1.Slice(0, slash2), uvCount);
        if (slash2 + 1 < after1.Length)
            nIdx = ResolveIndex(after1.Slice(slash2 + 1), normCount);
    }

    private static int ResolveIndex(ReadOnlySpan<char> part, int count)
    {
        if (part.IsEmpty || !int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out int raw) || raw == 0)
            return -1;
        int resolved = raw > 0 ? raw - 1 : count + raw;
        return resolved >= 0 && resolved < count ? resolved : -1;
    }

    private static bool TryParse2(ReadOnlySpan<char> span, out float a, out float b)
    {
        a = 0f;
        b = 0f;
        int i = 0;
        if (!TryNextFloat(span, ref i, out a)) return false;
        TryNextFloat(span, ref i, out b);
        return true;
    }

    private static bool TryParse3(ReadOnlySpan<char> span, out float a, out float b, out float c)
    {
        a = 0f;
        b = 0f;
        c = 0f;
        int i = 0;
        return TryNextFloat(span, ref i, out a)
            && TryNextFloat(span, ref i, out b)
            && TryNextFloat(span, ref i, out c);
    }

    private static bool TryNextFloat(ReadOnlySpan<char> span, ref int index, out float value)
    {
        value = 0f;
        while (index < span.Length && char.IsWhiteSpace(span[index])) index++;
        if (index >= span.Length) return false;
        int start = index;
        while (index < span.Length && !char.IsWhiteSpace(span[index])) index++;
        return float.TryParse(span.Slice(start, index - start), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }
}
