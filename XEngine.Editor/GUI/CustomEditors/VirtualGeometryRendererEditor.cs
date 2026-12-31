using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Runtime.Rendering.VirtualGeometry;

using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.Theming;

namespace XEngine.Editor.Inspector;

// ================================================================
//  Virtual Geometry Renderer Component Editor
//  Draws the default fields, then a live stats section fed by the
//  baked feature data and the most recent per-view selection.
// ================================================================

[CustomEditor(typeof(VirtualGeometryRenderer))]
public class VirtualGeometryRendererEditor : CustomEditor
{
    public override void OnGUI(Paper paper, string id, object target)
    {
        var renderer = (VirtualGeometryRenderer)target;
        var font = EditorTheme.DefaultFont;
        if (font == null) return;

        Undo.SnapshotIfInteracting(renderer, paper);

        // Default inspector (mesh, materials, pixel error, GPU culling toggle, etc.).
        DrawDefaultInspector(paper, id, renderer);

        var data = renderer.Data;
        Origami.Separator(paper, $"{id}_vg_sep").Show();
        Origami.Header(paper, $"{id}_vg_header", "Virtual Geometry").Underline().Show();

        if (data == null || !data.HasRenderableHierarchy)
        {
            Origami.Label(paper, $"{id}_vg_missing",
                "No baked virtual geometry data. Enable Virtual Geometry in the mesh import settings and reimport.").Show();
            return;
        }

        var levels = data.Levels;
        long totalTris = 0;
        for (int l = 0; l < levels.Length; l++)
            totalTris += levels[l].TriangleCount;

        // Capture values here. A reimport can retire the feature data before
        // the next layout. GPU counts stay on device and are never CPU stats.
        string source = $"{data.SourceTriangleCount:N0} tris / {data.SourceVertexCount:N0} verts";
        string tree = $"{levels.Length} depths / {data.Groups.Length:N0} groups";
        string clusters = $"{data.Clusters.Length:N0} total / {levels[0].ClusterCount:N0} finest";
        string policy = renderer.PixelError > 0 && float.IsFinite(renderer.PixelError) ? "Override" : "Auto";
        string error = $"{policy} · {renderer.ThresholdFor(null):0.###} px";
        string path = renderer.GpuCullingActive ? "GPU compute" :
            renderer.HasCpuSelection ? "CPU selector" : "Awaiting a view";
        string selection = renderer.GpuCullingActive ? "Indirect draw on GPU" :
            renderer.HasCpuSelection ? $"{renderer.LastVisibleClusters:N0} clusters / {renderer.LastVisibleTriangles:N0} tris" : "Pending";

        Row("error", "Screen error", error);
        Row("source", "Source", source);
        Row("levels", "Cluster hierarchy", tree);
        Row("clusters", "Clusters", clusters);
        Row("tris", "Baked triangles", totalTris.ToString("N0"));
        Row("pages", "Detail pages", data.DetailPageCount == 0 ? "In memory" : data.DetailPageCount.ToString("N0"));
        Row("gpu", "Cull path", path);
        Row("sel", "Last selection", selection);

        void Row(string key, string label, string value)
        {
            EditorGUI.Row(paper, $"{id}_vg_{key}", label, () =>
                Origami.Label(paper, $"{id}_vg_{key}_v", value).Show());
        }
    }
}
