// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Clay.Internal.Intermediate;

namespace XEngine.Clay.Formats.Fbx;

/// <summary>Reads source shading identity without changing geometry or imported normals.</summary>
internal static class FbxSmoothingTopology
{
    internal static SourceNormalTopology Read(FbxNode geometry, int[] controlPoints, List<int> faceSizes, int vertexCount)
    {
        var layer = geometry.FindChild("LayerElementSmoothing");
        try
        {
            int corners = 0;
            for (int f = 0; f < faceSizes.Count; f++) corners = checked(corners + faceSizes[f]);
            if (corners != controlPoints.Length)
                return Invalid(layer, "Unterminated polygon in PolygonVertexIndex.", true);
            for (int i = 0; i < controlPoints.Length; i++)
                if ((uint)controlPoints[i] >= (uint)vertexCount)
                    return Invalid(layer, "PolygonVertexIndex exceeds the control-point stream.", true);
            if (layer is null) return new SourceNormalTopology();

            int layerCount = 0;
            foreach (var unused in geometry.FindChildren("LayerElementSmoothing")) layerCount++;
            if (layerCount != 1) return Invalid(layer, "Multiple smoothing layers are not supported.");
            string reference = layer.FindChild("ReferenceInformationType")?.StringAt(0) ?? "Direct";
            if (reference != "Direct") return Invalid(layer, $"Unsupported smoothing reference '{reference}'; expected Direct.");
            string mapping = layer.FindChild("MappingInformationType")?.StringAt(0) ?? "";
            var data = layer.FindChild("Smoothing");
            if (data is null || data.Properties.Count != 1) return Invalid(layer, "Missing Smoothing array.");
            uint[] values = ReadMasks(data.Properties[0]);
            if (mapping == "ByPolygon" || mapping == "AllSame")
            {
                int expected = mapping == "AllSame" ? 1 : faceSizes.Count;
                if (values.Length != expected) return Invalid(layer, $"Smoothing count {values.Length} differs from {mapping} count {expected}.");
                if (mapping == "AllSame")
                {
                    var expanded = new uint[faceSizes.Count];
                    Array.Fill(expanded, values[0]);
                    values = expanded;
                }
                return new SourceNormalTopology { HasSmoothingLayer = true, PolygonMasks = values };
            }
            if (mapping != "ByEdge") return Invalid(layer, $"Unsupported smoothing mapping '{mapping}'.");

            var edgeNode = geometry.FindChild("Edges");
            if (edgeNode is null || edgeNode.Properties.Count != 1) return Invalid(layer, "ByEdge smoothing requires Geometry Edges.");
            var edgeProperty = edgeNode.Properties[0];
            if (edgeProperty.Type is not (FbxPropertyType.ArrayInt32 or FbxPropertyType.ArrayInt64))
                return Invalid(layer, "Geometry Edges must be an integer array.");
            int[] representatives = edgeProperty.AsIntArray();
            if (representatives.Length != values.Length) return Invalid(layer, "Smoothing count differs from Geometry Edges count.");

            // An Edges value names a polygon corner, not a control point. Record its next
            // corner with polygon wrap-around before triangulation can introduce diagonals.
            var nextCorner = new int[controlPoints.Length];
            int start = 0;
            for (int f = 0; f < faceSizes.Count; f++)
            {
                int n = faceSizes[f];
                for (int c = 0; c < n; c++) nextCorner[start + c] = start + (c + 1) % n;
                start += n;
            }
            var edges = new Dictionary<(int A, int B), bool>(representatives.Length);
            for (int e = 0; e < representatives.Length; e++)
            {
                int pv = representatives[e];
                if ((uint)pv >= (uint)controlPoints.Length) return Invalid(layer, "Geometry Edges representative exceeds polygon corners.");
                if (values[e] > 1) return Invalid(layer, "ByEdge smoothing must contain only 0 (hard) or 1 (smooth).");
                var key = SourceNormalTopology.Edge(controlPoints[pv], controlPoints[nextCorner[pv]]);
                if (key.A == key.B) return Invalid(layer, "Geometry Edges contains a degenerate edge.");
                if (!edges.TryAdd(key, values[e] != 0)) return Invalid(layer, "Geometry Edges contains duplicate control-point pairs.");
            }
            // Partial data must not turn an omitted hard edge into an invented smooth one.
            for (int pv = 0; pv < controlPoints.Length; pv++)
            {
                var key = SourceNormalTopology.Edge(controlPoints[pv], controlPoints[nextCorner[pv]]);
                if (!edges.ContainsKey(key)) return Invalid(layer, "Geometry Edges omits a polygon boundary edge.");
            }
            return new SourceNormalTopology { HasSmoothingLayer = true, EdgeSmoothness = edges };
        }
        catch (Exception ex) when (ex is InvalidCastException or OverflowException)
        {
            return Invalid(layer, ex.Message);
        }
    }

    private static SourceNormalTopology Invalid(FbxNode? layer, string message, bool invalidTopology = false) => new()
    { HasSmoothingLayer = layer is not null, Error = "FBX normal smoothing: " + message, InvalidTopology = invalidTopology };

    private static uint[] ReadMasks(FbxProperty property)
    {
        if (property.Type is FbxPropertyType.ArrayBool or FbxPropertyType.ArrayByte)
        {
            var raw = property.BlobValue ?? throw new InvalidCastException("Missing smoothing byte array.");
            var result = new uint[raw.Length];
            for (int i = 0; i < raw.Length; i++) result[i] = raw[i];
            return result;
        }
        if (property.Type is not (FbxPropertyType.ArrayInt32 or FbxPropertyType.ArrayInt64
            or FbxPropertyType.Int16 or FbxPropertyType.Int32 or FbxPropertyType.Int64))
            throw new InvalidCastException("Smoothing requires integer bit masks or edge booleans.");
        var values = property.AsLongArray();
        var masks = new uint[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            long v = values[i];
            if (v < int.MinValue || v > uint.MaxValue) throw new OverflowException("Smoothing mask exceeds 32 bits.");
            masks[i] = unchecked((uint)v);
        }
        return masks;
    }
}
