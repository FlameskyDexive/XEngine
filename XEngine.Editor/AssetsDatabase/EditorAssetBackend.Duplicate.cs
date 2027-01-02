using System;
using System.IO;
using System.Text;
using XEngine.Echo;
using XEngine.Editor.Importers;
using XEngine.Editor.Projects;
using XEngine.Runtime;

namespace XEngine.Editor;

internal enum AssetDuplicateStatus { NotCreated, Imported, SourceOnly, ImportFailed }

internal readonly record struct AssetDuplicateResult(
    AssetDuplicateStatus Status, string? Path = null, Guid Guid = default, string? Error = null)
{
    public bool Created => Status != AssetDuplicateStatus.NotCreated;
}

public partial class EditorAssetBackend
{
    /// <summary>Duplicate one source file and its complete companion, with a new asset family.
    /// Dependencies remain references to the original external assets. Folders and subassets
    /// have separate workflows. Called on the editor thread, never while drawing a preview.</summary>
    internal AssetDuplicateResult DuplicateAssetFile(string sourceRelativePath)
    {
        string? stage = null;
        string? destination = null;
        string? destinationRelative = null;
        Guid newGuid = Guid.Empty;
        bool published = false;
        try
        {
            if (!ReferenceEquals(Instance, this) || !ReferenceEquals(Project.Current, _project))
                throw new IOException("The project changed. Reselect the asset.");
            if (Environment.CurrentManagedThreadId != _mainThreadId)
                throw new IOException("Duplicate assets on the editor thread.");
            if (Application.IsPlaying) throw new IOException("Exit Play mode before duplicating assets.");
            sourceRelativePath = NormalizePath(sourceRelativePath);
            if (IsPackageRelativePath(sourceRelativePath) || Path.IsPathRooted(sourceRelativePath)
                || sourceRelativePath.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)
                || !TryResolveAssetPath(sourceRelativePath, out string source))
                throw new IOException("Only source files inside writable Assets can be duplicated.");
            var original = GetEntry(sourceRelativePath);
            if (original == null || original.IsFolder || !File.Exists(source))
                throw new IOException("The main source file is missing or is no longer indexed.");

            // Hold a read-only snapshot against Windows writers/deleters during the copy.
            // Fingerprints also detect changes on filesystems that do not enforce sharing.
            using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!TryGetFileFingerprint(source, out var before))
                throw new IOException("The source cannot be read consistently.");
            byte[] originalMeta = File.ReadAllBytes(source + ".meta");
            EchoObject document = AssetLabelEditSession.ReadDocument(originalMeta);
            if (!document.TryGet("guid", out var identity) || identity.TagType != EchoType.String
                || !Guid.TryParse(identity.StringValue, out var sourceGuid) || sourceGuid != original.Guid
                || !document.TryGet("importer", out var importer) || importer.TagType != EchoType.String
                || string.IsNullOrWhiteSpace(importer.StringValue)
                || importer.StringValue != (original.SourceMetaImporterType ?? original.ImporterType))
                throw new InvalidDataException("The source companion identity changed. Reselect the asset.");
            var meta = MetaFile.ReadDocument(document);
            if (meta.Settings != null && meta.Settings.TagType != EchoType.Compound)
                throw new InvalidDataException("The source import settings are malformed.");
            if (document.TryGet("labels", out var labels))
            {
                if (labels.TagType != EchoType.List) throw new InvalidDataException("The source labels are malformed.");
                foreach (var label in labels.List)
                    if (label.TagType != EchoType.String) throw new InvalidDataException("The source labels are malformed.");
            }
            if ((EditorRegistries.CreateImporterByName(meta.ImporterType) is EditorModelImporter
                    || EditorRegistries.CreateImporterByName(original.ImporterType) is EditorModelImporter)
                && meta.Settings?.TryGet(ModelMaterialRemapping.SettingsKey, out var remaps) == true
                && (remaps.TagType != EchoType.Compound || remaps.Tags.Count > 0))
                throw new IOException("Duplicating explicit model material remaps requires subasset identity remapping and is not supported yet.");

            string parent = Path.GetDirectoryName(source)!;
            string extension = Path.GetExtension(source);
            string unique = Utils.UniqueNames.MakeUnique(Path.GetFileNameWithoutExtension(source), name =>
            {
                string candidate = Path.Combine(parent, name + extension);
                return File.Exists(candidate) || Directory.Exists(candidate)
                    || File.Exists(candidate + ".meta") || Directory.Exists(candidate + ".meta")
                    || _pathToGuid.ContainsKey(ToRelativePath(candidate));
            }, stripExistingSuffix: false);
            destination = Path.Combine(parent, unique + extension);
            destinationRelative = ToRelativePath(destination);
            do { newGuid = Guid.NewGuid(); }
            while (_guidToEntry.ContainsKey(newGuid) || _subAssetIndex.ContainsKey(newGuid));
            document["guid"] = new EchoObject(newGuid.ToString());
            byte[] copiedMeta = Encoding.UTF8.GetBytes(document.WriteToString());

            Directory.CreateDirectory(_project.TempPath);
            stage = Path.Combine(_project.TempPath, "asset-duplicate-" + Guid.NewGuid().ToString("N"));
            using (var output = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                input.CopyTo(output);
            if (!TryGetFileFingerprint(source, out var after) || before != after
                || !originalMeta.AsSpan().SequenceEqual(File.ReadAllBytes(source + ".meta")))
                throw new IOException("The source or its companion changed while copying. Retry the duplicate.");
            if (_pathToGuid.ContainsKey(destinationRelative))
                throw new IOException("The destination became indexed while copying. Retry the duplicate.");

            PublishDuplicateFiles(stage, destination, copiedMeta);
            published = true;
            RegisterInternalWrite(destination);
            RegisterInternalWrite(destination + ".meta");
            _internalWriteRecords.TryGetValue(NormalizeAbsolutePath(destination)!, out var sourceWrite);
            _internalWriteRecords.TryGetValue(NormalizeAbsolutePath(destination + ".meta")!, out var metaWrite);
            var entry = new AssetEntry
            {
                Guid = newGuid, Path = destinationRelative, ImporterType = original.ImporterType,
                SourceMetaImporterType = meta.ImporterType,
                ImporterVersion = meta.ImporterVersion, MetaFingerprint = ComputeMetaFingerprint(meta),
                Labels = meta.Labels, NeedsReimport = true
            };
            _guidToEntry[newGuid] = entry;
            _pathToGuid.Add(destinationRelative, newGuid);
            MarkFolderIndexDirty();
            LabelIndexVersion++;
            bool imported = RunImport(entry, out string? error, out bool sourceOnly);
            // A large model import can outlive the filter TTL. Renew only our exact published
            // snapshots; changes made by an external writer during import must still be consumed.
            RenewDuplicateWrite(destination, sourceWrite);
            RenewDuplicateWrite(destination + ".meta", metaWrite);
            SaveMetadataIndex();
            if (IsResourcesPath(destinationRelative)) RefreshResourcesMap();
            if (imported)
            {
                OnAssetsImported?.Invoke(new[] { destinationRelative });
                var batch = new AssetChangeBatch();
                batch.AddImported(destinationRelative);
                batch.FlushToPostprocessors();
            }
            return new(imported ? AssetDuplicateStatus.Imported
                : sourceOnly ? AssetDuplicateStatus.SourceOnly : AssetDuplicateStatus.ImportFailed,
                destinationRelative, newGuid, error);
        }
        catch (Exception ex)
        {
            // A complete pair survives importer/index/notification failures for inspection/retry.
            return new(published ? AssetDuplicateStatus.ImportFailed : AssetDuplicateStatus.NotCreated,
                published ? destinationRelative : null, published ? newGuid : Guid.Empty, ex.Message);
        }
        finally
        {
            if (stage != null)
                try { File.Delete(stage); } catch { /* Temporary copy can be cleaned on next startup. */ }
        }
    }

    private void RenewDuplicateWrite(string path, InternalWriteRecord original)
    {
        if (original.ExpiresUtcTicks != 0 && TryGetFileFingerprint(path, out var current)
            && current == original.Fingerprint) RegisterInternalWrite(path);
    }

    // CreateNew never overwrites a competing file. Copy (rather than temp->Assets rename)
    // produces Created/Changed notifications understood by the internal-write filter.
    internal static void PublishDuplicateFiles(string stage, string destination, byte[] meta)
    {
        bool sourceCreated = false, metaCreated = false, complete = false;
        try
        {
            using (var output = new FileStream(destination + ".meta", FileMode.CreateNew, FileAccess.Write, FileShare.Read))
            { metaCreated = true; output.Write(meta); }
            // Opening the stage must succeed before creating the destination. Otherwise an
            // unavailable stage could leave an empty source with no ownership flag to clean it.
            using (var staged = File.OpenRead(stage))
            using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
            { sourceCreated = true; staged.CopyTo(output); }
            complete = true;
        }
        finally
        {
            if (!complete)
            {
                if (sourceCreated && TryGetFileFingerprint(destination, out var sourceFingerprint))
                    RemoveFailedDuplicateFile(destination, sourceFingerprint);
                if (metaCreated && TryGetFileFingerprint(destination + ".meta", out var metaFingerprint))
                    RemoveFailedDuplicateFile(destination + ".meta", metaFingerprint);
            }
        }
    }

    private static void RemoveFailedDuplicateFile(string path, FileFingerprint? expected)
    {
        try
        {
            if (expected is { } fingerprint && TryGetFileFingerprint(path, out var current) && current == fingerprint)
                File.Delete(path);
        }
        catch (Exception ex) { Runtime.Debug.LogWarning($"Could not remove incomplete duplicate '{path}': {ex.Message}"); }
    }
}
