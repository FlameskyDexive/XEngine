// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

namespace XEngine.Clay.Internal.Intermediate;

/// <summary>A polygon corner's identity before UV/material expansion. Immutable across
/// triangulation and winding; a triangle's first corner identifies its source polygon.</summary>
internal readonly record struct SourceVertexIdentity(int ControlPoint, int Polygon);

/// <summary>Import-local source shading data shared by the material parts of one geometry.
/// Valid only through the normal-generation phase; never part of a baked mesh.</summary>
internal sealed class SourceNormalTopology
{
    public bool HasSmoothingLayer { get; init; }

    // Nullable: absence is distinct from an explicit all-zero (hard) layer.
    // FBX uses bit sets, unlike OBJ's SmoothingGroup identity. In particular -1 is 0xffffffff.
    public uint[]? PolygonMasks { get; init; }
    // Exact legacy OBJ IDs; -1 is absent. These are not native calculation masks.
    public int[]? PolygonGroups { get; init; }
    public ObjNormalSource? ObjSource { get; init; }
    // Maps this legacy name domain's polygon IDs to the file's source polygons.
    public int[]? ObjPolygonIds { get; init; }
    public Dictionary<(int A, int B), bool>? EdgeSmoothness { get; init; }
    // Original FBX control-point order for explicit shape Import fallback.
    // Released with this import-local domain before tangent/dedup.
    public int[][]? FbxPolygons { get; set; }
    public bool FbxPolygonWindingFlipped { get; private set; }

    internal void FlipFbxPolygonWinding() => FbxPolygonWindingFlipped = !FbxPolygonWindingFlipped;

    // A material split shares this domain. Toggle once per source geometry when
    // a pipeline step reverses the baked faces, keeping polygon fallback aligned.
    internal static void FlipFbxPolygonWinding(IntermediateScene scene)
    {
        HashSet<SourceNormalTopology>? seen = null;
        for (int m = 0; m < scene.Meshes.Count; m++)
        {
            if (scene.Meshes[m].NormalTopology is not { FbxPolygons: not null } topology) continue;
            seen ??= new();
            if (seen.Add(topology)) topology.FbxPolygonWindingFlipped = !topology.FbxPolygonWindingFlipped;
        }
    }

    /// <summary>An explicit source-based policy must reject this diagnostic before use.
    /// Keeping it as data leaves legacy/imported-normal paths compatible.</summary>
    public string? Error { get; init; }
    public bool InvalidTopology { get; init; }

    public static (int A, int B) Edge(int a, int b) => a <= b ? (a, b) : (b, a);
}

/// <summary>Native-compatible OBJ calculation domains, separate from baked o/g names.
/// Shared only by parts of one import and released before vertex optimization.</summary>
internal sealed class ObjNormalSource
{
    public required int[] PolygonDomains { get; init; }
    public required int DomainCount { get; init; }
    public ObjNormalDomain[]? Domains { get; init; }
    public int[]? PolygonOrder { get; init; }
}

/// <summary>Installed Unity7's OBJ group calculation reads an expanded source-corner
/// mask stream by the geometry's first-use control-point index. Preserve that stream
/// separately from the exact legacy OBJ group identities.</summary>
internal sealed class ObjNormalDomain
{
    public required int[] ControlPoints { get; init; }
    public required uint[] CornerMasks { get; init; }
    public string? Error { get; init; }
}
