using System;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime.AssetImporting;

/// <summary>Import-only face weighting over the mesh's existing shared vertices.
/// Smoothing groups/angles are independent policies; procedural Mesh APIs are unchanged.</summary>
internal static class ModelNormalWeights
{
    internal static void Generate(Mesh mesh, ModelNormalCalculationMode mode)
    {
        ValidateMode(mode);
        var positions = mesh.Vertices;
        var indices = mesh.Indices;
        int count = positions.Length;
        // Validate before publishing any stream, including non-triangle indices.
        for (int v = 0; v < count; v++)
            if (!float.IsFinite(positions[v].X) || !float.IsFinite(positions[v].Y) || !float.IsFinite(positions[v].Z))
                throw new ArgumentException("Normal calculation requires finite vertex positions.");
        for (int i = 0; i < indices.Length; i++)
            if (indices[i] >= count) throw new ArgumentException("Normal calculation index exceeds the vertex stream.");
        var covered = new bool[indices.Length];
        for (int s = 0; s < mesh.SubMeshCount; s++)
        {
            var sub = mesh.GetSubMesh(s);
            if (sub.IndexStart < 0 || sub.IndexCount < 0 || sub.IndexStart > indices.Length - sub.IndexCount)
                throw new ArgumentException("Normal calculation submesh range exceeds the index buffer.");
            if (sub.Topology != Topology.Triangles) continue;
            if (sub.IndexCount % 3 != 0) throw new ArgumentException("Normal calculation requires complete triangles.");
            for (int i = sub.IndexStart; i < sub.IndexStart + sub.IndexCount; i++)
            {
                if (covered[i]) throw new ArgumentException("Normal calculation triangle submeshes overlap.");
                covered[i] = true;
            }
        }

        var sums = new Double3[count];
        bool areaWeighted = mode is ModelNormalCalculationMode.AreaWeighted or ModelNormalCalculationMode.AreaAndAngleWeighted;
        bool angleWeighted = mode is ModelNormalCalculationMode.AngleWeighted or ModelNormalCalculationMode.AreaAndAngleWeighted;
        for (int s = 0; s < mesh.SubMeshCount; s++)
        {
            var sub = mesh.GetSubMesh(s);
            if (sub.Topology != Topology.Triangles) continue;
            for (int i = sub.IndexStart; i < sub.IndexStart + sub.IndexCount; i += 3)
            {
                int a = (int)indices[i], b = (int)indices[i + 1], c = (int)indices[i + 2];
                Double3 p = new(positions[a]), q = new(positions[b]), r = new(positions[c]);
                var cross = Double3.Cross(q - p, r - p);
                double magnitude = Double3.Length(cross);
                if (!(magnitude > 0)) continue;
                // Twice-area differs by a constant shared by every face; normalization
                // removes it. Convert to double before subtraction, avoiding float overflow.
                var contribution = areaWeighted ? cross : cross / magnitude;
                sums[a] += contribution * (angleWeighted ? Angle(q - p, r - p) : 1);
                sums[b] += contribution * (angleWeighted ? Angle(r - q, p - q) : 1);
                sums[c] += contribution * (angleWeighted ? Angle(p - r, q - r) : 1);
            }
        }
        var normals = new Float3[count];
        for (int v = 0; v < count; v++)
        {
            double length = Double3.Length(sums[v]);
            normals[v] = length > 0 && double.IsFinite(length)
                ? new Float3((float)(sums[v].X / length), (float)(sums[v].Y / length), (float)(sums[v].Z / length))
                : Float3.UnitY;
        }
        if (count > 0) mesh.Normals = normals;
    }

    private static double Angle(Double3 a, Double3 b)
        => Math.Atan2(Double3.Length(Double3.Cross(a, b)), Double3.Dot(a, b));

    internal static void ValidateMode(ModelNormalCalculationMode? mode)
    {
        if (mode == null) return;
        if (mode is not (ModelNormalCalculationMode.Unweighted or ModelNormalCalculationMode.AreaWeighted
            or ModelNormalCalculationMode.AngleWeighted or ModelNormalCalculationMode.AreaAndAngleWeighted))
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "Normal calculation supports Unweighted (1), Area Weighted (2), Angle Weighted (3), or Area And Angle Weighted (4). Unity's legacy hard-edge mode (0) is unavailable.");
    }
}
