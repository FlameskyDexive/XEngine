using System;
using System.IO;
using System.Text.RegularExpressions;

using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.Importers;
using XEngine.Editor.Projects;
using XEngine.Editor.Theming;
using XEngine.Editor.Utils;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;

namespace XEngine.Editor.Inspector;

/// <summary>Read-only Inspector for C# source assets. Scripts are compiled by the project compiler and
/// have no runtime EngineObject; the Inspector therefore keeps the source preview and open action tied
/// to the importer entry instead of drawing a fake serialized component.</summary>
[CustomAssetEditor(typeof(ScriptImporter))]
public sealed class ScriptAssetEditor : AssetImporterEditor
{
    private static readonly Regex s_executionOrderRegex = new(
        @"\[\s*(?:[\w.]+\.)?ExecutionOrder(?:Attribute)?\s*\(\s*(-?\d+)\s*\)\s*\]",
        RegexOptions.Compiled);

    private Guid _sourceGuid;
    private long _sourceTicks;
    private string? _source;
    private string? _sourceError;

    internal override bool InspectFromMetadata => true;

    public override AssetInspectorCapabilities Capabilities => new(
        CanEdit: false,
        HasImporterSettings: false,
        SupportsSubAssets: false,
        SupportsMultiEdit: false,
        SupportsPreview: false,
        PreviewKind: AssetPreviewKind.None,
        ThumbnailKind: AssetPreviewKind.Script);

    public override void OnGUI(Paper paper, string id, AssetEntry entry, EngineObject? asset)
    {
        if (Project.Current == null || !Project.Current.TryGetEditableAssetPath(entry.Path, out string path)) return;
        LoadSource(entry.Guid, path);

        id = $"{id}_{entry.Guid:N}";
        Origami.Header(paper, $"{id}_header", $"{EditorIconBindings.CSharpScript}  C# Script").Show();
        Origami.Label(paper, $"{id}_path", $"Path: {entry.Path}").Show();
        if (_source == null)
        {
            Origami.Label(paper, $"{id}_error", _sourceError ?? "Script source is unavailable.").Show();
            return;
        }

        (int lines, int characters) = SourceStats(_source);
        int? execOrder = ParseExecutionOrder(_source);
        EditorGUI.Row(paper, $"{id}_language", "Language", () =>
            paper.Box($"{id}_language_value").Height(EditorTheme.RowHeight).Text("C#", EditorTheme.DefaultFont!)
                .TextColor(EditorTheme.Ink400).FontSize(EditorTheme.FontSizeSmall));
        EditorGUI.Row(paper, $"{id}_lines", "Lines", () =>
            paper.Box($"{id}_lines_value").Height(EditorTheme.RowHeight).Text(lines.ToString(), EditorTheme.DefaultFont!)
                .TextColor(EditorTheme.Ink400).FontSize(EditorTheme.FontSizeSmall));
        EditorGUI.Row(paper, $"{id}_characters", "Characters", () =>
            paper.Box($"{id}_characters_value").Height(EditorTheme.RowHeight).Text(characters.ToString(), EditorTheme.DefaultFont!)
                .TextColor(EditorTheme.Ink400).FontSize(EditorTheme.FontSizeSmall));
        EditorGUI.Row(paper, $"{id}_exec_order", "Execution Order", () =>
            paper.Box($"{id}_exec_order_value").Height(EditorTheme.RowHeight)
                .Text(execOrder.HasValue ? execOrder.Value.ToString() : "Default (0)", EditorTheme.DefaultFont!)
                .TextColor(EditorTheme.Ink400).FontSize(EditorTheme.FontSizeSmall));

        using (paper.Row($"{id}_actions").Width(UnitValue.Stretch()).Height(26).Padding(4, 4, 2, 2).RowBetween(6).Enter())
        {
            Origami.Button(paper, $"{id}_open", "Open...",
                () => EditorUtils.OpenFileSystemPath(path)).Height(22).Show();
            Origami.Button(paper, $"{id}_exec_btn", "Execution Order...",
                () => EditorApplication.Instance?.OpenPanel(typeof(ProjectSettingsPanel))).Height(22)
                .Tooltip("Open Project Settings (Script Execution Order via [ExecutionOrder(n)])").Show();
        }

        EditorGUI.SectionHeader(paper, $"{id}_source_header", "Source Preview");
        using (Origami.BeginReadOnlyScope())
            Origami.TextArea(paper, $"{id}_source", PreviewText(_source), static _ => { }, rows: 10).Show();
    }

    internal static int? ParseExecutionOrder(string source)
    {
        if (string.IsNullOrEmpty(source)) return null;
        Match m = s_executionOrderRegex.Match(source);
        return m.Success && int.TryParse(m.Groups[1].Value, out int order) ? order : null;
    }

    private void LoadSource(Guid guid, string path)
    {
        long ticks = File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks : 0;
        if (_sourceGuid == guid && _sourceTicks == ticks && (_source != null || _sourceError != null)) return;
        _sourceGuid = guid;
        _sourceTicks = ticks;
        _source = null;
        _sourceError = null;
        try
        {
            if (!File.Exists(path))
            {
                _sourceError = "Script source file is missing.";
                return;
            }
            _source = File.ReadAllText(path);
        }
        catch (Exception ex) { _sourceError = $"Script source could not be read: {ex.Message}"; }
    }

    internal static (int Lines, int Characters) SourceStats(string source)
    {
        if (string.IsNullOrEmpty(source)) return (0, 0);
        int lines = 1;
        for (int i = 0; i < source.Length; i++)
            if (source[i] == '\n') lines++;
        return (lines, source.Length);
    }

    private static string PreviewText(string source)
    {
        const int maxCharacters = 12000;
        if (source.Length <= maxCharacters) return source;
        return source[..maxCharacters] + Environment.NewLine + "… (preview truncated; open the script for the full source)";
    }
}
