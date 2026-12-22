using System;
using System.Drawing;
using System.IO;

using XEngine.Editor.Projects;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.Theming;
using XEngine.Editor.Utils;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Rosetta;
using XEngine.Runtime;

namespace XEngine.Editor.Inspector;

public partial class ModelAssetEditor
{
    private static readonly DebugStackTrace s_importDiagnosticPrintTrace = new(Array.Empty<DebugStackFrame>());

    private static void DrawImportDiagnosticsRow(Paper paper, string id, AssetEntry entry)
    {
        AssetImportDiagnostic[] diagnostics = entry.ImportDiagnostics ?? Array.Empty<AssetImportDiagnostic>();
        int errors = 0, warnings = 0;
        foreach (AssetImportDiagnostic diagnostic in diagnostics)
        {
            if (diagnostic.Severity == AssetImportLogFlags.Error) errors++;
            else if (diagnostic.Severity == AssetImportLogFlags.Warning) warnings++;
        }
        if (errors == 0 && warnings == 0) return;

        bool hasError = errors > 0;
        Color tint = hasError ? Color.FromArgb(239, 104, 92) : Color.FromArgb(238, 190, 87);
        string summary = FormatImportDiagnosticSummary(errors, warnings);

        using (paper.Row(id).Width(UnitValue.Stretch()).Height(26).Padding(6, 6, 3, 3)
            .RowBetween(5).BackgroundColor(Color.FromArgb(54, 54, 54)).Enter())
        {
            paper.Box("icon").Width(16).Height(20).IsNotInteractable()
                .Icon(paper, hasError ? EditorIcons.CircleExclamation_I : EditorIcons.TriangleExclamation_I, tint, size: 14);

            paper.Box("summary").Width(UnitValue.Stretch()).Height(20).IsNotInteractable()
                .Text(summary, EditorTheme.DefaultFont).FontSize(EditorTheme.FontSizeSmall)
                .TextColor(EditorTheme.Ink400).Alignment(TextAlignment.MiddleLeft).TextTruncate();

            Origami.Button(paper, "print_to_console", Loc.Get("inspector.model_import.print_to_console"), () => PrintImportDiagnostics(entry))
                .Width(118).Small().Height(20).Show();
        }
    }

    internal static string FormatImportDiagnosticSummary(int errors, int warnings)
    {
        if (errors <= 0)
            return Loc.Get("inspector.model_import.import_diagnostics_warnings", new { count = warnings });
        if (warnings <= 0)
            return Loc.Get("inspector.model_import.import_diagnostics_errors", new { count = errors });
        return Loc.Get("inspector.model_import.import_diagnostics_mixed", new { errors, warnings });
    }

    private void OpenModelSource(AssetEntry entry)
    {
        Project? project = Project.Current;
        if (entry.Guid != _currentGuid || !ReferenceEquals(project, _settingsProject)) return;

        // Unity also calls AssetDatabase.MakeEditable first. XEngine currently has no equivalent
        // version-control checkout prompt; this opens the source through the OS association.
        if (!TryOpenSourceAsset(project, entry, EditorUtils.OpenUrl))
            Debug.LogWarning($"Model source asset is unavailable: {entry.Path}");
    }

    internal static bool TryResolveSourceAssetPath(Project? project, AssetEntry entry, out string absolutePath)
    {
        absolutePath = "";
        if (project == null || !ReferenceEquals(Project.Current, project) || entry.Guid == Guid.Empty
            || string.IsNullOrWhiteSpace(entry.Path)
            || !ProjectPanel.TryResolveAbsoluteItemPath(entry.Path, out string resolved))
            return false;

        try
        {
            string assetsRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(project.AssetsPath));
            string candidate = Path.GetFullPath(resolved);
            string relative = Path.GetRelativePath(assetsRoot, candidate);
            if (Path.IsPathRooted(relative) || relative == ".."
                || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal)
                || !File.Exists(candidate))
                return false;

            absolutePath = candidate;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return false;
        }
    }

    internal static bool TryOpenSourceAsset(Project? project, AssetEntry entry, Action<string> open)
    {
        ArgumentNullException.ThrowIfNull(open);
        if (!TryResolveSourceAssetPath(project, entry, out string absolutePath)) return false;
        open(absolutePath);
        return true;
    }

    internal static void PrintImportDiagnostics(AssetEntry entry)
    {
        AssetImportDiagnostic[] diagnostics = entry.ImportDiagnostics ?? Array.Empty<AssetImportDiagnostic>();
        foreach (AssetImportDiagnostic diagnostic in diagnostics)
        {
            LogSeverity severity = diagnostic.Severity switch
            {
                AssetImportLogFlags.Error => LogSeverity.Error,
                AssetImportLogFlags.Warning => LogSeverity.Warning,
                _ => 0,
            };
            if (severity == 0) continue;

            // These are copied import messages. Suppress the action callback's stack rather than
            // attributing it to the importer; the captured text remains available in the Console.
            Debug.Log($"{entry.Path}: {diagnostic.Message}", severity, s_importDiagnosticPrintTrace);
        }
    }
}
