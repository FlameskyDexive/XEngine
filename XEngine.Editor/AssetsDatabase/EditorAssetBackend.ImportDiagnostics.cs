using System;
using XEngine.Editor.Core;

namespace XEngine.Editor;

public partial class EditorAssetBackend
{
    internal int ImportLogIndexVersion { get; private set; }
    private bool _importDiagnosticsDirty;

    private void SetImportDiagnostics(AssetEntry entry, AssetImportDiagnostic[] diagnostics)
    {
        var previous = entry.ImportDiagnostics;
        bool same = previous.Length == diagnostics.Length;
        for (int i = 0; same && i < previous.Length; i++)
            same = previous[i].Severity == diagnostics[i].Severity && previous[i].Message == diagnostics[i].Message
                && previous[i].StackTrace == diagnostics[i].StackTrace;
        if (same) return;
        entry.ImportDiagnostics = diagnostics;
        ImportLogIndexVersion++;
        _importDiagnosticsDirty = true;
        EditorApplication.Instance?.InvalidateSurface(EditorSurfaceDirtyReason.AssetData);
    }

    private void SaveImportDiagnosticsIfDirty()
    {
        if (!_importDiagnosticsDirty) return;
        // Existing import entry points also save the index. Lazy cache-version reimports and
        // failed worker completions need a save even when no OnAssetsImported event is emitted.
        if (MetadataCache.TrySave(_project.MetadataDbPath, _guidToEntry.Values, out _)) _importDiagnosticsDirty = false;
    }
}
