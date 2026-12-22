using System;
using System.IO;
using System.Collections.Generic;
using System.Text;

using XEngine.Editor.GUI;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.Projects;
using XEngine.Editor.Theming;
using XEngine.Editor.Utils;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using XEngine.Runtime.Rendering.Shaders;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Inspector;

/// <summary>Inspector for a source shader asset. Exposes authoring summary, diagnostics, per-pass
/// Slang/HLSL/GLSL code inspection, and a full Debug property/attribute table.</summary>
[CustomAssetEditor(typeof(Shader))]
public sealed class ShaderAssetEditor : AssetImporterEditor
{
    private const int MaxInspectedSourceChars = 8192;

    private PreviewRenderer? _preview;
    private Material? _previewMaterial;
    private Shader? _previewShader;

    private Guid _inspectedGuid;
    private int _inspectedPassIndex = -1;
    private string _inspectedStageLabel = string.Empty;
    private string _inspectedCode = string.Empty;

    public override AssetInspectorCapabilities Capabilities => new(
        CanEdit: true,
        HasImporterSettings: true,
        SupportsSubAssets: false,
        SupportsMultiEdit: false,
        SupportsPreview: true,
        PreviewKind: AssetPreviewKind.DefaultMaterial,
        ThumbnailKind: AssetPreviewKind.DefaultMaterial);

    public override void OnInspectorGUI(Paper paper, string id, AssetEntry entry, EngineObject? asset, in AssetInspectorContext context)
        => DrawShaderInspector(paper, id, entry, asset, context.Debug);

    public override void OnGUI(Paper paper, string id, AssetEntry entry, EngineObject? asset)
        => DrawShaderInspector(paper, id, entry, asset, debug: false);

    private void DrawShaderInspector(Paper paper, string id, AssetEntry entry, EngineObject? asset, bool debug)
    {
        if (_inspectedGuid != entry.Guid)
        {
            _inspectedGuid = entry.Guid;
            _inspectedPassIndex = -1;
            _inspectedStageLabel = string.Empty;
            _inspectedCode = string.Empty;
        }

        id = $"{id}_{entry.Guid:N}";
        var font = EditorTheme.DefaultFont;
        if (font == null) return;

        var shader = asset as Shader;
        Origami.Header(paper, $"{id}_header", $"{EditorIcons.Bolt}  Shader").Show();
        Origami.Label(paper, $"{id}_path", $"Path: {entry.Path}").Show();

        if (shader == null)
        {
            Origami.Label(paper, $"{id}_missing", "Shader failed to load.").Show();
            return;
        }

        int propertyCount = Count(shader.Properties);
        int passCount = Count(shader.Passes);
        EditorGUI.SectionHeader(paper, $"{id}_summary", "Shader");
        InfoRow(paper, $"{id}_name", "Name", shader.Name, font);
        InfoRow(paper, $"{id}_properties", "Properties", propertyCount.ToString(), font);
        InfoRow(paper, $"{id}_passes", "Passes", passCount.ToString(), font);

        AssetImportDiagnostic[] diagnostics = entry.ImportDiagnostics ?? Array.Empty<AssetImportDiagnostic>();
        AssetImportLogFlags flags = GetImportFlags(diagnostics);
        InfoRow(paper, $"{id}_status", "Import Status", ImportStatus(flags), font);
        if (diagnostics.Length > 0)
        {
            EditorGUI.SectionHeader(paper, $"{id}_diagnostics_header", "Diagnostics");
            for (int i = 0; i < diagnostics.Length; i++)
            {
                AssetImportDiagnostic diagnostic = diagnostics[i];
                string severity = diagnostic.Severity == AssetImportLogFlags.Error ? "Error"
                    : diagnostic.Severity == AssetImportLogFlags.Warning ? "Warning" : "Info";
                Origami.Label(paper, $"{id}_diagnostic_{i}", $"{severity}: {diagnostic.Message}").Show();
            }
        }

        string sourcePath = Project.Current == null
            ? string.Empty
            : Path.Combine(Project.Current.AssetsPath, entry.Path);
        if (!string.IsNullOrEmpty(sourcePath) && File.Exists(sourcePath))
            Origami.Button(paper, $"{id}_open", "Open Shader Source",
                () => EditorUtils.OpenFileSystemPath(sourcePath)).Show();

        EditorGUI.SectionHeader(paper, $"{id}_passes_header", "Passes");
        int index = 0;
        foreach (var pass in shader.Passes ?? Array.Empty<ShaderPass>())
        {
            int passIdx = index;
            string name = string.IsNullOrWhiteSpace(pass.Name) ? $"Pass {passIdx}" : pass.Name;
            string tags = FormatTags(pass.Tags);
            string backends = FormatPassBackends(pass);
            Origami.Foldout(paper, $"{id}_pass_fold_{passIdx}", $"{name}  [{backends}]")
                .DefaultExpanded(passIdx == 0 && passCount <= 2)
                .AnimateExpansion(false)
                .Body(() =>
                {
                    InfoRow(paper, $"{id}_pass_{passIdx}_tags", "Tags", tags, font);
                    InfoRow(paper, $"{id}_pass_{passIdx}_cull", "Raster State", FormatRasterSummary(pass), font);
                    using (paper.Row($"{id}_pass_{passIdx}_code_btns").Height(22).ColBetween(4).Padding(4, 4, 2, 2).Enter())
                    {
                        if (pass.HasHlsl)
                        {
                            string modernLabel = pass.HasSlang ? "Show Slang" : "Show HLSL";
                            Origami.Button(paper, $"{id}_pass_{passIdx}_slang", modernLabel, () =>
                            {
                                _inspectedPassIndex = passIdx;
                                _inspectedStageLabel = $"{name} — {(pass.HasSlang ? "Slang" : "HLSL")}";
                                _inspectedCode = FormatPassCode(pass, modern: true);
                            }).Height(20).Show();
                        }
                        if (pass.HasGlsl)
                        {
                            Origami.Button(paper, $"{id}_pass_{passIdx}_glsl", "Show GLSL", () =>
                            {
                                _inspectedPassIndex = passIdx;
                                _inspectedStageLabel = $"{name} — GLSL";
                                _inspectedCode = FormatPassCode(pass, modern: false);
                            }).Height(20).Show();
                        }
                    }
                });
            index++;
        }

        if (_inspectedPassIndex >= 0 && !string.IsNullOrEmpty(_inspectedCode))
        {
            EditorGUI.SectionHeader(paper, $"{id}_code_header", $"Compiled / Authored Code: {_inspectedStageLabel}");
            using (paper.Row($"{id}_code_actions").Height(22).ColBetween(4).Padding(4, 4, 0, 2).Enter())
            {
                Origami.Button(paper, $"{id}_code_close", "Hide Code", () =>
                {
                    _inspectedPassIndex = -1;
                    _inspectedStageLabel = string.Empty;
                    _inspectedCode = string.Empty;
                }).Height(20).Show();
            }
            using (Origami.BeginReadOnlyScope())
                Origami.TextArea(paper, $"{id}_code_view", TruncateCode(_inspectedCode), static _ => { }, rows: 12).Show();
        }

        if (debug)
            DrawDebugPropertiesTable(paper, id, shader, font);
    }

    private static void DrawDebugPropertiesTable(Paper paper, string id, Shader shader, Scribe.FontFile font)
    {
        EditorGUI.SectionHeader(paper, $"{id}_dbg_props_hdr", "Properties (Debug)");
        int i = 0;
        foreach (var prop in shader.Properties ?? Array.Empty<ShaderProperty>())
        {
            string details = FormatPropertyDebugSummary(prop);
            InfoRow(paper, $"{id}_dbg_prop_{i}", prop.Name, details, font);
            i++;
        }
        if (i == 0)
            Origami.Label(paper, $"{id}_dbg_props_empty", "No declared shader properties.").Show();
    }

    internal static string FormatPassBackends(ShaderPass pass)
    {
        var list = new List<string>(3);
        if (pass.HasSlang) list.Add("Slang");
        else if (pass.HasHlsl) list.Add("HLSL");
        if (pass.HasGlsl) list.Add("GLSL");
        if (pass.HasCompute) list.Add("Compute");
        return list.Count == 0 ? "None" : string.Join(", ", list);
    }

    internal static string FormatPassCode(ShaderPass pass, bool modern)
    {
        var sb = new StringBuilder();
        if (modern)
        {
            if (pass.HasCompute)
            {
                sb.AppendLine("// --- Compute ---");
                sb.AppendLine(pass.HlslComputeSource.Trim());
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(pass.HlslVertexSource))
                {
                    sb.AppendLine("// --- Vertex ---");
                    sb.AppendLine(pass.HlslVertexSource.Trim());
                }
                if (!string.IsNullOrWhiteSpace(pass.HlslFragmentSource))
                {
                    if (sb.Length > 0) sb.AppendLine();
                    sb.AppendLine("// --- Fragment ---");
                    sb.AppendLine(pass.HlslFragmentSource.Trim());
                }
            }
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(pass.GlslVertexSource))
            {
                sb.AppendLine("// --- GLSL Vertex ---");
                sb.AppendLine(pass.GlslVertexSource.Trim());
            }
            if (!string.IsNullOrWhiteSpace(pass.GlslFragmentSource))
            {
                if (sb.Length > 0) sb.AppendLine();
                sb.AppendLine("// --- GLSL Fragment ---");
                sb.AppendLine(pass.GlslFragmentSource.Trim());
            }
        }
        return sb.Length == 0 ? "// (no source available for this stage)" : sb.ToString();
    }

    internal static string FormatPropertyDebugSummary(ShaderProperty prop)
    {
        var sb = new StringBuilder();
        sb.Append(prop.PropertyType);
        if (!string.IsNullOrWhiteSpace(prop.DisplayName) && prop.DisplayName != prop.Name)
            sb.Append($" \"{prop.DisplayName}\"");
        if (prop.IsHdr) sb.Append(" [HDR]");
        if (prop.HasRange) sb.Append($" [{prop.Range.X:0.##}..{prop.Range.Y:0.##}]");
        if (prop.Attributes is { Count: > 0 })
        {
            for (int i = 0; i < prop.Attributes.Count; i++)
                sb.Append($" [{prop.Attributes[i]}]");
        }
        return sb.ToString();
    }

    private static string FormatRasterSummary(ShaderPass pass)
    {
        var st = pass.State;
        return $"Cull={st.CullFace}, ZWrite={(st.DepthWrite ? "On" : "Off")}, Blend={(st.DoBlend ? $"{st.BlendSrc}/{st.BlendDst}" : "Off")}";
    }

    private static string TruncateCode(string code)
        => code.Length <= MaxInspectedSourceChars
            ? code
            : code[..MaxInspectedSourceChars] + "\n// ... (truncated; click Open Shader Source for full file)";

    public override bool HasPreview(EngineObject? asset) => asset is Shader;

    public override void OnPreviewGUI(Paper paper, string id, EngineObject asset, float width, float height)
    {
        if (asset is not Shader shader) return;
        if (_preview == null || !ReferenceEquals(_previewShader, shader)
            || _previewMaterial is not { IsDisposed: false })
        {
            RebuildPreview(shader);
        }

        if (_preview is { } preview && _previewMaterial is { IsDisposed: false })
            preview.DrawPreview(paper, $"{id}_material", width, height);
        else
            Origami.Label(paper, $"{id}_error", "Shader preview is unavailable until compilation succeeds.").Show();
    }

    public override void OnPreviewCleanup()
    {
        _preview?.Dispose();
        _preview = null;
        _previewMaterial?.Dispose();
        _previewMaterial = null;
        _previewShader = null;
    }

    private void RebuildPreview(Shader shader)
    {
        OnPreviewCleanup();
        _previewShader = shader;
        try
        {
            _previewMaterial = new Material(shader);
            _preview = new PreviewRenderer();
            _preview.SetupForMaterial(_previewMaterial);
        }
        catch
        {
            OnPreviewCleanup();
        }
    }

    private static int Count<T>(IEnumerable<T>? items)
    {
        if (items == null) return 0;
        int count = 0;
        foreach (var _ in items) count++;
        return count;
    }

    private static string FormatTags(IEnumerable<KeyValuePair<string, string>>? tags)
    {
        if (tags == null) return "None";
        var parts = new List<string>();
        foreach (var pair in tags)
            parts.Add($"{pair.Key}={pair.Value}");
        return parts.Count == 0 ? "None" : string.Join(", ", parts);
    }

    internal static AssetImportLogFlags GetImportFlags(AssetImportDiagnostic[] diagnostics)
    {
        AssetImportLogFlags flags = AssetImportLogFlags.None;
        for (int i = 0; i < diagnostics.Length; i++)
            flags |= diagnostics[i].Severity;
        return flags;
    }

    internal static string ImportStatus(AssetImportLogFlags flags)
    {
        if ((flags & AssetImportLogFlags.Error) != 0) return "Failed";
        if ((flags & AssetImportLogFlags.Warning) != 0) return "Succeeded with warnings";
        return "Succeeded";
    }

    private static void InfoRow(Paper paper, string id, string label, string value, Scribe.FontFile font)
        => EditorGUI.Row(paper, id, label, () => paper.Box($"{id}_value").Height(EditorTheme.RowHeight)
            .Text(value, font).TextColor(EditorTheme.Ink400).FontSize(EditorTheme.FontSizeSmall)
            .Alignment(TextAlignment.MiddleLeft).TextTruncate());
}
