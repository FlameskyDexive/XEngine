using System;
using System.IO;
using XEngine.Echo;

namespace XEngine.Editor;

public partial class EditorAssetBackend
{
    /// <summary>
    /// Refresh metadata for an existing source without recreating missing/broken companions or
    /// changing its identity. Called only for debounced events, never from Inspector drawing.
    /// </summary>
    private bool ProcessMetaFileChange(string metaPath, string relativeMetaPath)
    {
        string relativePath = relativeMetaPath[..^5];
        if (IsPackageRelativePath(relativePath)
            || !_pathToGuid.TryGetValue(relativePath, out var guid)
            || !_guidToEntry.TryGetValue(guid, out var entry)
            || !File.Exists(metaPath)
            || !(entry.IsFolder ? Directory.Exists(metaPath[..^5]) : File.Exists(metaPath[..^5])))
            return false;

        MetaFileData meta;
        try
        {
            var document = EchoObject.ReadFromString(File.ReadAllText(metaPath));
            if (document.TagType != EchoType.Compound
                || !document.TryGet("guid", out var id) || id.TagType != EchoType.String
                || !Guid.TryParse(id.StringValue, out var sourceGuid) || sourceGuid != guid
                || !document.TryGet("importer", out var importer) || importer.TagType != EchoType.String
                || string.IsNullOrWhiteSpace(importer.StringValue)
                || !string.Equals(importer.StringValue, entry.SourceMetaImporterType ?? entry.ImporterType, StringComparison.Ordinal))
                throw new InvalidDataException("The source meta identity changed. Reselect or explicitly refresh the asset.");
            if (document.TryGet("labels", out var labels))
            {
                if (labels.TagType != EchoType.List)
                    throw new InvalidDataException("The source labels field is malformed.");
                foreach (var label in labels.List)
                    if (label.TagType != EchoType.String)
                        throw new InvalidDataException("The source labels list is malformed.");
            }
            meta = MetaFile.ReadDocument(document);
        }
        catch (Exception ex)
        {
            Runtime.Debug.LogWarning($"[AssetDatabase] Metadata refresh skipped for '{relativePath}': {ex.Message}");
            return false;
        }

        int previousLabelVersion = LabelIndexVersion;
        SetEntryLabels(entry, meta.Labels);
        bool labelsChanged = previousLabelVersion != LabelIndexVersion;
        if (entry.IsFolder)
        {
            string fingerprint = ComputeMetaFingerprint(meta);
            bool metadataChanged = !string.Equals(entry.MetaFingerprint, fingerprint, StringComparison.Ordinal);
            entry.MetaFingerprint = fingerprint;
            entry.NeedsReimport = false;
            return labelsChanged || metadataChanged;
        }
        if (string.Equals(entry.MetaFingerprint, ComputeMetaFingerprint(meta), StringComparison.Ordinal))
            return labelsChanged;

        // Real import settings changed. Preserve the usual single-file dependency path; an
        // existing worker will compare its result with current metadata and schedule a retry.
        entry.NeedsReimport = true;
        if (_importsInFlight.Contains(guid)) System.Threading.Interlocked.Increment(ref entry.ImportRevision);
        if (!_importsInFlight.Contains(guid))
        {
            if (RunImport(entry)) _batchImported.Add(relativePath);
            ReimportDirectDependents(guid, _batchImported);
        }
        return labelsChanged;
    }

    private static MetaFileData ReadFolderMetadata(EchoObject document)
    {
        if (document.TagType != EchoType.Compound
            || !document.TryGet("guid", out var id) || id.TagType != EchoType.String
            || !Guid.TryParse(id.StringValue, out var guid) || guid == Guid.Empty
            || !document.TryGet("importer", out var importer) || importer.TagType != EchoType.String
            || importer.StringValue != "DefaultImporter")
            throw new InvalidDataException("The folder meta identity is malformed.");
        if (document.TryGet("labels", out var labels))
        {
            if (labels.TagType != EchoType.List) throw new InvalidDataException("The source labels field is malformed.");
            foreach (var label in labels.List)
                if (label.TagType != EchoType.String) throw new InvalidDataException("The source labels list is malformed.");
        }
        return MetaFile.ReadDocument(document);
    }
}
