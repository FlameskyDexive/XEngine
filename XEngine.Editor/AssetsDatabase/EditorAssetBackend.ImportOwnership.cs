using System;
using System.Collections.Generic;
using System.IO;
using XEngine.Runtime;

namespace XEngine.Editor;

public partial class EditorAssetBackend
{
    private bool ApplyImportResult(ImportCoreResult result)
    {
        bool applied = false;
        bool applying = false;
        try
        {
            var entry = result.Entry;
            if (entry.ImportRevision != result.Revision
                || !_guidToEntry.TryGetValue(entry.Guid, out var current) || !ReferenceEquals(entry, current)
                || !string.Equals(entry.Path, result.RelativePath, StringComparison.Ordinal)
                || !_pathToGuid.TryGetValue(entry.Path, out var id) || id != entry.Guid
                || !File.Exists(GetEntryAbsolutePath(entry)))
            {
                result.Discarded = true;
                return false;
            }
            if (!_applyingImportResults.Add(entry.Guid)) { result.Discarded = true; return false; }
            applying = true;
            if (result.Success && result.CacheDirectory != null)
            {
                // A model's policy may change while the worker imports. Do not publish a
                // transient mesh/cache based on metadata that is now missing or different.
                if (entry.ImporterType == "EditorModelImporter" && !ModelMetaStillMatches(entry, result.MetaFingerprint))
                {
                    result.Success = false;
                    result.Error = "Model meta changed or became unreadable during import; previous import is retained.";
                    entry.NeedsReimport = true;
                }
            }
            if (result.Success && result.CacheDirectory != null)
            {
                try { PublishImportCaches(result.CacheDirectory); }
                catch (Exception ex)
                {
                    result.Success = false;
                    result.Error = "Could not publish import caches: " + ex.Message;
                    entry.NeedsReimport = true;
                }
            }
            // Callback diagnostics (including OnValidate) are import-local as well. Publish
            // only after the full apply phase, and never for a rejected owner/generation.
            using var diagnostics = new ImportDiagnosticScope(result.Diagnostics);
            try
            {
                applied = ApplyCurrentImportResult(result);
                if (applied)
                    XEngine.Editor.Build.PlatformCache.PlatformCacheManager.Current?.NotifyAssetChanged(entry.Guid);
                return applied;
            }
            finally
            {
                if (result.Error != null) diagnostics.AddFailure(result.Error, result.ErrorStack);
                if (entry.ImportRevision == result.Revision) SetImportDiagnostics(entry, diagnostics.Snapshot());
            }
        }
        finally
        {
            CleanupImportResult(result, releaseObjects: !applied);
            if (applying) _applyingImportResults.Remove(result.Entry.Guid);
        }
    }

    private bool ModelMetaStillMatches(AssetEntry entry, string expectedFingerprint)
    {
        try
        {
            return TryReadMetaFingerprint(GetEntryAbsolutePath(entry), out var fingerprint, out var sourceMeta)
                && sourceMeta?.Guid == entry.Guid && fingerprint == expectedFingerprint;
        }
        catch { return false; }
    }

    private void CleanupImportResult(ImportCoreResult result, bool releaseObjects)
    {
        if (releaseObjects)
        {
            var released = new HashSet<EngineObject>(ReferenceEqualityComparer.Instance);
            if (result.ProducedAssets != null)
                foreach (var asset in result.ProducedAssets)
                    if (released.Add(asset)) ReleaseUnpublished(asset);
        }
        if (result.CacheDirectory != null)
            try { Directory.Delete(result.CacheDirectory, recursive: true); }
            catch (Exception ex) { Debug.LogWarning($"Could not clean import staging: {ex.Message}"); }
    }

    private void PublishImportCaches(string stage)
    {
        Directory.CreateDirectory(_project.CachePath);
        string[] files = Directory.GetFiles(stage, "*.asset");
        var published = new List<(string destination, string? backup)>();
        try
        {
            foreach (string file in files)
            {
                string destination = Path.Combine(_project.CachePath, Path.GetFileName(file));
                string? backup = File.Exists(destination) ? file + ".backup" : null;
                if (backup != null) File.Copy(destination, backup);
                File.Move(file, destination, overwrite: true);
                published.Add((destination, backup));
            }
        }
        catch
        {
            for (int i = published.Count - 1; i >= 0; i--)
                try
                {
                    var (destination, backup) = published[i];
                    if (backup == null) File.Delete(destination);
                    else File.Copy(backup, destination, overwrite: true);
                }
                catch (Exception ex) { Debug.LogWarning($"Could not restore import cache: {ex.Message}"); }
            throw;
        }
    }

    private void ReleaseUnpublished(EngineObject? asset)
    {
        // Never dispose a current owner's resident merely because it has the same GUID.
        if (asset == null || _loadedAssets.TryGetValue(asset.AssetID, out var loaded) && ReferenceEquals(asset, loaded)) return;
        try { asset.Dispose(); } catch { }
    }
}
