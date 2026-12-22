using System;
using System.Collections.Generic;
using System.Globalization;

using XEngine.Editor.GUI;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.GUI.Registries;
using static XEngine.Editor.GUI.EditorGUI;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using XEngine.Runtime.MeshFeatures;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Inspector;

/// <summary>
/// Read-only inspector for a <see cref="Mesh"/>. Shows mesh info, the list of generated
/// features, and a preview with view-mode switching (Shaded vs SDF Raymarch when an SDF
/// feature exists).
/// </summary>
/// <remarks>
/// All mesh features (SDF, BVH, Prism, ...) are produced by the parent asset's importer
/// from a single set of importer settings. To enable/configure them, edit the parent
/// asset (e.g. the Model) never this view.
/// </remarks>
[CustomAssetEditor(typeof(Mesh))]
public class MeshAssetEditor : AssetImporterEditor
{
    /// <summary>
    /// Meshes use the shared mesh preview renderer (shaded, wireframe, UV and attribute
    /// modes). Advertising that surface here keeps Project thumbnails and future Inspector
    /// hosts on the same capability contract instead of having to special-case Mesh again.
    /// </summary>
    public override AssetInspectorCapabilities Capabilities => new(
        CanEdit: false,
        HasImporterSettings: false,
        SupportsSubAssets: true,
        SupportsMultiEdit: false,
        SupportsPreview: true,
        PreviewKind: AssetPreviewKind.Mesh,
        ThumbnailKind: AssetPreviewKind.Mesh);

    public override void OnGUI(Paper paper, string id, AssetEntry entry, EngineObject? asset)
    {
        Draw(paper, id, entry, subEntry: null, asset as Mesh);
    }

    // ── What the Inspector draws around this editor (AssetImporterEditor) ────────────────────────────

    /// <summary>Unity names a mesh inside a model by its own name, with a thumbnail: the header the
    /// Inspector shows for this sub-asset in place of its generic one.</summary>
    public override AssetSubAssetHeader? SubAssetHeader(ContentItem item)
        => InspectorPanel.TryGetUnityMeshSubAssetHeader(item, enabled: true, out string title, out AssetTypeStyle style, out Guid thumbnail)
            ? new AssetSubAssetHeader(title, style, thumbnail) : null;

    public override void OnSubAssetGUI(Paper paper, string id, AssetEntry parent, SubAssetEntry? sub, EngineObject asset,
        in AssetInspectorContext context)
    {
        if (asset is Mesh mesh && sub != null) DrawForSubAsset(paper, id, parent, sub, mesh, context.Debug);
        else OnGUI(paper, id, parent, asset);
    }

    /// <summary>
    /// The content for a Mesh sub-asset (e.g. inside a Model) selected on its own.
    /// </summary>
    public static void DrawForSubAsset(Paper paper, string id, AssetEntry parentEntry, SubAssetEntry subEntry,
        Mesh mesh, bool debugMode = false)
    {
        Draw(paper, id, parentEntry, subEntry, mesh, debugMode);
    }

    private static void Draw(Paper paper, string id, AssetEntry parentEntry, SubAssetEntry? subEntry,
        Mesh? mesh, bool debugMode = false)
    {
        id = $"{id}_{parentEntry.Guid:N}";
        if (subEntry != null) id = $"{id}_{subEntry.Guid:N}";

        var font = EditorTheme.DefaultFont;
        if (font == null) return;
        var m = Origami.Current.Metrics;

        if (mesh == null)
        {
            EditorGUI.SectionHeader(paper, $"{id}_h_info", "Mesh", first: true);
            paper.Box($"{id}_noasset").Height(m.RowHeight)
                .Margin(m.PaddingLarge, m.PaddingLarge, 0, 0).IsNotInteractable()
                .Text("Mesh asset failed to load.", font).TextColor(EditorTheme.Ink400)
                .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft);
            return;
        }

        // Preview is rendered by the Inspector's universal preview bar.
        DrawDetails(paper, id, mesh, font, m);
        bool unityStyle = EditorGUI.UsesCompactInspectorStyle;
        // Keep XEngine-owned diagnostics out of the normal Unity-style surface, while leaving
        // them directly visible in the default and Debug presentations.
        if (unityStyle && !debugMode)
        {
            Origami.Foldout(paper, $"{id}_xengine_features", "XEngine Features")
                .DefaultExpanded(false)
                .Body(() => DrawFeaturePanel(paper, id, parentEntry, subEntry, mesh, font, m,
                    includeCollisionData: true));
        }
        else
        {
            DrawFeaturePanel(paper, id, parentEntry, subEntry, mesh, font, m,
                includeCollisionData: unityStyle);
        }
    }

    private sealed class LayoutCache
    {
        internal Mesh Mesh = null!;
        internal uint Version;
        internal VertexFormat Layout = null!;
    }

    private static void DrawDetails(Paper paper, string id, Mesh mesh, XEngine.Scribe.FontFile font, OrigamiMetrics m)
    {
        using var details = paper.Column($"{id}_details").Height(UnitValue.Auto).Enter();
        // Compression eligibility scans source values. Recompute only for changed geometry;
        // Paper removes this element's cache when the inspector no longer draws it.
        var cache = paper.GetElementStorage<LayoutCache?>("mesh_layout");
        if (cache == null || !ReferenceEquals(cache.Mesh, mesh) || cache.Version != mesh.Version)
        {
            cache = new LayoutCache { Mesh = mesh, Version = mesh.Version, Layout = Mesh.GetVertexLayout(mesh) };
            paper.SetElementStorage("mesh_layout", cache);
        }
        var layout = cache.Layout;
        InfoHeader(paper, $"{id}_vertices", $"Vertices: {mesh.VertexCount} ({Bytes((long)mesh.VertexCount * layout.Size)})", font, first: true);
        DrawAttributeRows(paper, id, layout.Elements, font, m, skin: false);

        int indexSize = mesh.IndexFormat == IndexFormat.UInt16 ? 2 : 4;
        InfoHeader(paper, $"{id}_indices",
            $"Indices: {mesh.IndexCount}, {mesh.IndexFormat} format ({Bytes((long)mesh.IndexCount * indexSize)})", font);
        string submeshSummary = mesh.SubMeshCount == 1
            ? "1 submesh:"
            : $"{mesh.SubMeshCount.ToString(CultureInfo.InvariantCulture)} submeshes:";
        InfoHeader(paper, $"{id}_subcount", submeshSummary, font);
        for (int i = 0; i < mesh.SubMeshCount; i++)
        {
            var sub = mesh.GetSubMesh(i);
            bool valid = sub.IndexStart >= 0 && sub.IndexCount >= 0 && (long)sub.IndexStart + sub.IndexCount <= mesh.IndexCount;
            string primitives = valid ? PrimitiveDescription(sub) : "Invalid range";
            // Unity's Mesh Inspector uses a short gutter for the #0/#1 submesh label.
            // The generic 120px field gutter needlessly wraps the descriptor at Inspector width.
            float submeshLabelWidth = EditorGUI.UsesCompactInspectorStyle ? 40f : 120f;
            ValueRow(paper, id, $"_sub_{i}", $"#{i}",
                $"{primitives} ({sub.IndexCount} indices starting from {sub.IndexStart})", font, m,
                labelWidth: submeshLabelWidth);
        }

        InfoHeader(paper, $"{id}_skin", $"Skin: {mesh.BindPoses?.Length ?? 0} bones", font);
        DrawAttributeRows(paper, id, layout.Elements, font, m, skin: true);
        if (mesh.BlendShapeCount > 0)
        {
            InfoHeader(paper, $"{id}_blendshapes", $"Blend Shapes: {mesh.BlendShapeCount}", font);
            for (int i = 0; i < mesh.BlendShapeCount; i++)
                ValueRow(paper, id, $"_blend_{i}", $"#{i}", $"{mesh.GetBlendShapeName(i)} ({mesh.GetBlendShapeFrameCount(i)} frames)", font, m);
        }
        InfoHeader(paper, $"{id}_other", "Other", font);
        var center = (mesh.bounds.Min + mesh.bounds.Max) * .5f;
        var size = mesh.bounds.Max - mesh.bounds.Min;
        ValueRow(paper, id, "_center", "Bounds Center", FormattableString.Invariant($"({center.X:F4}, {center.Y:F4}, {center.Z:F4})"), font, m);
        ValueRow(paper, id, "_size", "Bounds Size", FormattableString.Invariant($"({size.X:F4}, {size.Y:F4}, {size.Z:F4})"), font, m);
        ValueRow(paper, id, "_access", "Read/Write Enabled", (mesh.isReadable && mesh.isWritable).ToString(), font, m);
        string lodSummary = mesh.ImportedLodLevelCount is { } lodCount
            ? $"{lodCount.ToString(CultureInfo.InvariantCulture)} {(lodCount == 1 ? "level" : "levels")}"
            : "Not supported";
        ValueRow(paper, id, "_lod", "Level of Detail", lodSummary, font, m);

        if (EditorGUI.UsesCompactInspectorStyle)
        {
            InfoHeader(paper, $"{id}_collision", "Collision", font);
            DrawCollisionOption(paper, $"{id}_bakeConvex", "Bake Convex Collision", mesh.PreBakeConvexCollisionMesh, font, m);
            DrawCollisionOption(paper, $"{id}_bakeTriangle", "Bake Triangle Collision", mesh.PreBakeTriangleCollisionMesh, font, m);
            DrawCollisionHelpBox(paper, $"{id}_collisionNote", font);
        }
        else
        {
            ValueRow(paper, id, "_collision", "Collision Data",
                mesh.BakedPhysics != null ? "Available" : "Not generated", font, m);
        }
    }

    private static string AttributeName(VertexFormat.Element element) => (VertexFormat.VertexSemantic)element.Semantic switch
    {
        VertexFormat.VertexSemantic.TexCoord0 => "UV0",
        VertexFormat.VertexSemantic.TexCoord1 => "UV1",
        VertexFormat.VertexSemantic.BoneIndex => "BlendIndices",
        VertexFormat.VertexSemantic.BoneWeight => "BlendWeight",
        _ => ((VertexFormat.VertexSemantic)element.Semantic).ToString(),
    };

    private static void DrawAttributeRows(Paper paper, string id, VertexFormat.Element[] elements,
        XEngine.Scribe.FontFile font, OrigamiMetrics metrics, bool skin)
    {
        // Unity's Mesh Inspector uses semantic order rather than the source interleave order.
        // Keep a stable tie-break by layout index without allocating a sorted copy on every paint.
        int previousOrder = int.MinValue;
        int previousIndex = -1;
        for (int row = 0; row < elements.Length; row++)
        {
            int bestOrder = int.MaxValue;
            int bestIndex = -1;
            for (int i = 0; i < elements.Length; i++)
            {
                VertexFormat.Element element = elements[i];
                int order = AttributeDisplayOrder(element.Semantic, skin);
                if (order < 0 || order < previousOrder
                    || (order == previousOrder && i <= previousIndex))
                    continue;
                if (order < bestOrder || (order == bestOrder && (bestIndex < 0 || i < bestIndex)))
                {
                    bestOrder = order;
                    bestIndex = i;
                }
            }

            if (bestIndex < 0) break;
            VertexFormat.Element next = elements[bestIndex];
            ValueRow(paper, id, skin ? $"_skin_{bestIndex}" : $"_vertex_{bestIndex}",
                AttributeName(next), AttributeFormat(next), font, metrics);
            previousOrder = bestOrder;
            previousIndex = bestIndex;
        }
    }

    private static int AttributeDisplayOrder(uint semantic, bool skin)
    {
        if (skin)
            return semantic switch
            {
                (uint)VertexFormat.VertexSemantic.BoneWeight => 0,
                (uint)VertexFormat.VertexSemantic.BoneIndex => 1,
                _ => -1,
            };

        return semantic switch
        {
            (uint)VertexFormat.VertexSemantic.Position => 0,
            (uint)VertexFormat.VertexSemantic.Normal => 1,
            (uint)VertexFormat.VertexSemantic.Tangent => 2,
            (uint)VertexFormat.VertexSemantic.Color => 3,
            (uint)VertexFormat.VertexSemantic.TexCoord0 => 4,
            (uint)VertexFormat.VertexSemantic.TexCoord1 => 5,
            (uint)VertexFormat.VertexSemantic.BoneIndex or (uint)VertexFormat.VertexSemantic.BoneWeight => -1,
            _ => semantic < 1024 ? 16 + (int)semantic : int.MaxValue - 1,
        };
    }

    private static string AttributeFormat(VertexFormat.Element element)
    {
        var (format, size) = element.Type switch
        {
            VertexFormat.VertexType.Float => ("Float32", 4),
            VertexFormat.VertexType.Int => ("SInt32", 4),
            VertexFormat.VertexType.UnsignedInt => ("UInt32", 4),
            VertexFormat.VertexType.Short => (element.Normalized ? "SNorm16" : "SInt16", 2),
            VertexFormat.VertexType.UnsignedByte => (element.Normalized ? "UNorm8" : "UInt8", 1),
            VertexFormat.VertexType.Byte => (element.Normalized ? "SNorm8" : "SInt8", 1),
            _ => throw new ArgumentOutOfRangeException(nameof(element), element.Type, "Unsupported mesh vertex format."),
        };
        // Unity's Mesh Inspector treats the default vertex stream as implicit and
        // omits its suffix. Keep the stream marker for non-default interleaves so
        // the row still identifies layouts that are actually split across streams.
        string stream = element.Stream == 0 ? string.Empty : $", stream {element.Stream}";
        return $"{format} x {element.Count} ({size * element.Count} bytes){stream}";
    }

    private static string PrimitiveDescription(SubMeshDescriptor sub) => sub.Topology switch
    {
        Topology.Points => $"{sub.IndexCount} points",
        Topology.Lines => $"{sub.IndexCount / 2} lines",
        Topology.LineStrip => $"{Math.Max(0, sub.IndexCount - 1)} line-strip primitives",
        Topology.LineLoop => $"{(sub.IndexCount > 1 ? sub.IndexCount : 0)} line-loop primitives",
        Topology.TriangleStrip => $"{Math.Max(0, sub.IndexCount - 2)} triangle-strip primitives",
        Topology.TriangleFan => $"{Math.Max(0, sub.IndexCount - 2)} triangle-fan primitives",
        Topology.Quads => $"{sub.IndexCount / 4} quads",
        _ => $"{sub.IndexCount / 3} triangles",
    };

    private static string Bytes(long size) => size switch
    {
        < 1024 => $"{size} B",
        < 1024 * 1024 => (size / 1024d).ToString("F1", CultureInfo.InvariantCulture) + " KB",
        _ => (size / (1024d * 1024d)).ToString("F1", CultureInfo.InvariantCulture) + " MB",
    };

    private static void InfoHeader(Paper paper, string id, string text, XEngine.Scribe.FontFile font, bool first = false)
        => paper.Box(id).Height(UnitValue.Auto).MinHeight(22).Margin(8, 8, first ? 2 : 10, 4)
            .Text(text, EditorTheme.FontSemiBold ?? font).TextColor(EditorTheme.Ink500)
            .FontSize(EditorTheme.FontSizeSmall).Wrap(XEngine.Scribe.TextWrapMode.Wrap).IsNotInteractable();

    private static void DrawFeaturePanel(Paper paper, string id, AssetEntry parentEntry, SubAssetEntry? subEntry,
        Mesh mesh, XEngine.Scribe.FontFile font, OrigamiMetrics m, bool includeCollisionData)
    {
        EditorGUI.SectionHeader(paper, $"{id}_h_feat", "Mesh Features");

        var sdf = FindSDF(parentEntry, subEntry, mesh);
        string sdfText = sdf != null
            ? $"{sdf.Resolution.X}^3  padding={sdf.Padding:F3}  maxDist={sdf.MaxDistance:F3}"
            : "Not generated (toggle on the parent asset)";
        ValueRow(paper, id, "_sdf", "SDF", sdfText, font, m);
        if (includeCollisionData)
            ValueRow(paper, id, "_collision_data", "Collision Data",
                mesh.BakedPhysics != null ? "Available" : "Not generated", font, m);
    }

    private static void DrawCollisionOption(Paper paper, string id, string label, bool value,
        XEngine.Scribe.FontFile font, OrigamiMetrics m)
    {
        ValueRow(paper, id, "_value", label, value.ToString(), font, m, labelWidth: 138f);
    }

    private static void DrawCollisionHelpBox(Paper paper, string id, XEngine.Scribe.FontFile font)
    {
        const string message = "Change collision bake options in the parent FBX Model Importer and reimport the model.";
        using (paper.Row(id).Width(UnitValue.StretchOne).Height(UnitValue.Auto).MinHeight(38)
            .Margin(8, 8, 2, 6).Padding(8, 8, 6, 6).Rounded(3)
            .BackgroundColor(EditorTheme.Glass).BorderColor(EditorTheme.BorderSoft).BorderWidth(1)
            .RowBetween(6).Enter())
        {
            paper.Box($"{id}_icon").Width(14).Height(16).IsNotInteractable()
                .Icon(paper, EditorIcons.CircleInfo_I, EditorTheme.Ink400, size: 12f);
            paper.Box($"{id}_text").Width(UnitValue.StretchOne).Height(UnitValue.Auto).MinHeight(16)
                .Text(message, font).TextColor(EditorTheme.Ink400).FontSize(EditorTheme.FontSizeSmall)
                .Alignment(TextAlignment.MiddleLeft).Wrap(XEngine.Scribe.TextWrapMode.Wrap)
                .IsNotInteractable();
        }
    }

    private static void ValueRow(Paper paper, string id, string key, string label, string value,
        XEngine.Scribe.FontFile font, OrigamiMetrics m, float labelWidth = 120f)
    {
        EditorGUI.Row(paper, $"{id}{key}", label, () =>
            paper.Box($"{id}{key}_v").Height(UnitValue.Auto).MinHeight(m.RowHeight).IsNotInteractable()
                .Text(value, font).TextColor(EditorTheme.Ink400)
                .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft)
                .Wrap(XEngine.Scribe.TextWrapMode.Wrap), labelWidth: labelWidth);
    }


    private static MeshSDF? FindSDF(AssetEntry parentEntry, SubAssetEntry? subEntry, Mesh mesh)
    {
        string meshName = subEntry?.Name ?? mesh.Name ?? "Mesh";
        var sdfGuid = AssetEntry.DeriveSubAssetGuid(parentEntry.Guid, $"{meshName}_sdf");
        return Runtime.AssetDatabase.Get(sdfGuid) as MeshSDF;
    }

    /// <summary>
}
