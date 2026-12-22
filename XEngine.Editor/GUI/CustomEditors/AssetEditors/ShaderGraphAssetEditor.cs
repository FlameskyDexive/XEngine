// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Editor.GUI;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Runtime.Rendering;

namespace XEngine.Editor.Inspector;

[CustomAssetEditor(typeof(ShaderGraphAsset))]
public sealed class ShaderGraphAssetEditor : AssetImporterEditor
{
    private ShaderGraphAsset? _compiledGraph;
    private long _compiledStamp = long.MinValue;
    private bool _compileSucceeded;
    private string? _compileMessage;
    private PreviewRenderer? _preview;
    private Material? _previewMaterial;
    private Shader? _previewShader;

    public override AssetInspectorCapabilities Capabilities => new(
        CanEdit: true,
        HasImporterSettings: true,
        SupportsSubAssets: false,
        SupportsMultiEdit: false,
        SupportsPreview: true,
        PreviewKind: AssetPreviewKind.DefaultMaterial,
        ThumbnailKind: AssetPreviewKind.DefaultMaterial);

    public override void OnGUI(Paper paper, string id, AssetEntry entry, EngineObject? asset)
    {
        id = $"{id}_{entry.Guid:N}";
        Origami.Header(paper, $"{id}_h", $"{EditorIcons.WandMagicSparkles}  Shader Graph").Show();
        Origami.Label(paper, $"{id}_path", $"Path: {entry.Path}").Show();

        var graph = asset as ShaderGraphAsset;
        if (graph == null)
        {
            Origami.Label(paper, $"{id}_none", "ShaderGraphAsset failed to load.").Show();
            return;
        }

        Origami.Label(paper, $"{id}_sum",
            $"{graph.ShaderName}  {graph.Target}  nodes {graph.Nodes.Count}  edges {graph.Edges.Count}").Show();
        long stamp = GraphStamp(graph);
        if (ReferenceEquals(_compiledGraph, graph) && _compiledStamp == stamp)
        {
            string status = _compileSucceeded ? "Compiled successfully" : "Compile failed";
            Origami.Label(paper, $"{id}_status", $"{status}: {_compileMessage ?? "No diagnostics."}").Show();
        }
        else
            Origami.Label(paper, $"{id}_status", "Not compiled since the graph changed.").Show();

        if (ReferenceEquals(_compiledGraph, graph) && !_compileSucceeded && !string.IsNullOrWhiteSpace(_compileMessage))
        {
            EditorGUI.SectionHeader(paper, $"{id}_diagnostics", "Diagnostics");
            string[] diagnostics = _compileMessage!.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < diagnostics.Length; i++)
                Origami.Label(paper, $"{id}_diagnostic_{i}", diagnostics[i].Trim()).Show();
        }

        Origami.Button(paper, $"{id}_compile", "Validate / Compile",
            () => Compile(graph, stamp)).Show();
        Origami.Button(paper, $"{id}_open", "Open Shader Graph Window",
            () => ShaderGraphWindow.OpenGraph(graph)).Show();
    }

    public override bool HasPreview(EngineObject? asset) => asset is ShaderGraphAsset;

    public override void OnPreviewGUI(Paper paper, string id, EngineObject asset, float width, float height)
    {
        if (asset is not ShaderGraphAsset graph) return;
        long stamp = GraphStamp(graph);
        // A failed compile is also a cached result. Recompile only when the graph revision changes
        // (or after a successful preview was explicitly cleaned up), never once per Inspector frame.
        if (!ReferenceEquals(_compiledGraph, graph) || _compiledStamp != stamp
            || (_preview == null && _compileSucceeded))
            RebuildPreview(graph, stamp);

        if (_preview is { } preview && _previewMaterial is { IsDisposed: false })
            preview.DrawPreview(paper, $"{id}_material", width, height);
        else
            Origami.Label(paper, $"{id}_error", _compileMessage ?? "Shader graph preview is unavailable.").Show();
    }

    public override void OnPreviewCleanup()
    {
        _preview?.Dispose();
        _preview = null;
        _previewMaterial?.Dispose();
        _previewMaterial = null;
        _previewShader?.Dispose();
        _previewShader = null;
        _compiledGraph = null;
        _compiledStamp = long.MinValue;
    }

    private void RebuildPreview(ShaderGraphAsset graph, long stamp)
    {
        _preview?.Dispose();
        _preview = null;
        _previewMaterial?.Dispose();
        _previewMaterial = null;
        _previewShader?.Dispose();
        _previewShader = null;
        _compiledGraph = graph;
        _compiledStamp = stamp;
        try
        {
            if (!ShaderGraphCompiler.TryCompileToShader(graph, out Shader? shader, out string error)
                || shader == null)
            {
                _compileSucceeded = false;
                _compileMessage = string.IsNullOrWhiteSpace(error) ? "No preview shader was produced." : error;
                return;
            }

            _previewShader = shader;
            _previewMaterial = new Material(shader);
            _preview = new PreviewRenderer();
            _preview.SetupForMaterial(_previewMaterial);
            _compileSucceeded = true;
            _compileMessage = "No errors.";
        }
        catch (Exception ex)
        {
            _compileSucceeded = false;
            _compileMessage = ex.Message;
        }
    }

    private void Compile(ShaderGraphAsset graph, long stamp)
    {
        _compiledGraph = graph;
        _compiledStamp = stamp;
        try
        {
            bool ok = ShaderGraphCompiler.TryCompileToShader(graph, out Shader? shader, out string error);
            shader?.Dispose();
            _compileSucceeded = ok;
            _compileMessage = ok ? "No errors." : error;
        }
        catch (Exception ex)
        {
            _compileSucceeded = false;
            _compileMessage = ex.Message;
        }
    }

    private static long GraphStamp(ShaderGraphAsset graph)
    {
        unchecked
        {
            long hash = 17;
            hash = hash * 31 + graph.Nodes.Count;
            hash = hash * 31 + graph.Edges.Count;
            hash = hash * 31 + graph.Properties.Count;
            hash = hash * 31 + StringComparer.Ordinal.GetHashCode(graph.ShaderName ?? "");
            hash = hash * 31 + (int)graph.Target;
            return hash;
        }
    }
}
