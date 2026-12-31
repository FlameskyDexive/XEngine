using System;
using System.Collections.Generic;
using System.IO;

namespace XEngine.Editor;

public partial class EditorAssetBackend
{
    private static bool IsResourcesPath(string path)
        => path.Equals("Resources", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("Resources/", StringComparison.OrdinalIgnoreCase)
            || path.Contains("/Resources/", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith("/Resources", StringComparison.OrdinalIgnoreCase);

    // Event-driven, main-thread work. Do not scan/import the entire project or allocate on idle ticks.
    private void ProcessDirectoryRename(FileEvent evt, string newRelative)
    {
        if (evt.OldPath == null) return;
        if (!TryGetWatchedPath(evt.OldPath, out string oldRelative)) return;
        if (!_pathToGuid.TryGetValue(oldRelative, out var rootGuid)
            || !_guidToEntry.TryGetValue(rootGuid, out var root) || !root.IsFolder)
            return; // Includes duplicate notifications and moves already performed by the editor.
        if (root.Path == newRelative) return; // A case-only rename may still match the old lookup.

        try
        {
            if (!TryResolveAssetPath(oldRelative, out string oldAbsolute)
                || !TryResolveAssetPath(newRelative, out string newAbsolute)
                || !Directory.Exists(newAbsolute))
                throw new IOException("The directory move is outside writable Assets.");
            bool caseOnly = oldRelative.Equals(newRelative, StringComparison.OrdinalIgnoreCase);
            if ((!caseOnly && (Directory.Exists(oldAbsolute) || File.Exists(oldAbsolute)))
                || newRelative.StartsWith(oldRelative + "/", StringComparison.OrdinalIgnoreCase))
                throw new IOException("The old directory still exists or the destination is inside it.");

            var remaps = new List<(string oldPath, string newPath, Guid guid)>();
            string prefix = oldRelative + "/";
            foreach (var pair in _pathToGuid)
            {
                if (!pair.Key.Equals(oldRelative, StringComparison.OrdinalIgnoreCase)
                    && !pair.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                string destination = newRelative + pair.Key[oldRelative.Length..];
                if (_pathToGuid.TryGetValue(destination, out var other) && other != pair.Value)
                    throw new IOException("The destination already has a different indexed identity.");
                var entry = _guidToEntry[pair.Value];
                string source = Path.Combine(newAbsolute, Path.GetRelativePath(oldAbsolute, GetEntryAbsolutePath(entry)));
                if (!(entry.IsFolder ? Directory.Exists(source) : File.Exists(source)))
                    throw new IOException("An indexed descendant is missing at the destination.");
                // The root companion sits outside the moved directory. Descendant companions
                // travel inside it and must still belong to their indexed source identities.
                if (pair.Value != rootGuid) RequireMovedMetadata(source + ".meta", entry);
                remaps.Add((pair.Key, destination, pair.Value));
            }

            string oldMeta = oldAbsolute + ".meta", newMeta = newAbsolute + ".meta";
            bool moveCompanion = !File.Exists(newMeta);
            if (moveCompanion) RequireMovedMetadata(oldMeta, root);
            else
            {
                RequireMovedMetadata(newMeta, root);
                if (!caseOnly && File.Exists(oldMeta))
                    throw new IOException("Both old and new root companions exist; resolve the ambiguity first.");
            }
            // All indexed identities and destination collisions have been checked before writing.
            if (moveCompanion) File.Move(oldMeta, newMeta);
            _batchMetadataChanged = true;
            _batchResourcesChanged |= IsResourcesPath(oldRelative) || IsResourcesPath(newRelative);
            RemapFolderEntries(remaps, _batchMoved);
            // A companion edit may have been queued at the old path immediately before the
            // rename. That event no longer has a source there; consume the current companions
            // at their new paths so labels/settings are not lost with the stale notification.
            foreach (var (_, newPath, guid) in remaps)
            {
                var entry = _guidToEntry[guid];
                string absolute = GetEntryAbsolutePath(entry);
                _batchMetadataChanged |= ProcessMetaFileChange(absolute + ".meta", newPath + ".meta");
                // The old-path source notification may have vanished with the parent too.
                // Match the normal source-mtime invalidation rule, without reimporting an
                // unchanged tree (or importing twice after a settings change above).
                if (!entry.IsFolder && entry.LastModifiedTicks != File.GetLastWriteTimeUtc(absolute).Ticks)
                    ImportFileChange(absolute, newPath, _batchImported);
            }
        }
        catch (Exception ex)
        {
            Runtime.Debug.LogWarning($"[AssetDatabase] Directory rename skipped for '{oldRelative}' -> '{newRelative}': {ex.Message}");
        }
    }

    private static void RequireMovedMetadata(string metaPath, AssetEntry entry)
    {
        var document = AssetLabelEditSession.ReadDocument(File.ReadAllBytes(metaPath));
        if (!document.TryGet("guid", out var id) || id.TagType != Echo.EchoType.String
            || !Guid.TryParse(id.StringValue, out var guid) || guid != entry.Guid
            || !document.TryGet("importer", out var importer) || importer.TagType != Echo.EchoType.String
            || importer.StringValue != entry.ImporterType)
            throw new InvalidDataException("A moved companion is missing or has a different identity.");
        if (entry.IsFolder) ReadFolderMetadata(document);
    }

    private void RemapFolderEntries(List<(string oldPath, string newPath, Guid guid)> remaps,
        List<(string OldPath, string NewPath)>? movedSink = null)
    {
        // Complete the index before notifying subscribers, so every callback sees one new tree.
        foreach (var (oldPath, _, _) in remaps) _pathToGuid.Remove(oldPath);
        foreach (var (_, newPath, guid) in remaps)
        {
            _pathToGuid[newPath] = guid;
            if (_guidToEntry.TryGetValue(guid, out var entry))
            {
                entry.Path = newPath;
                UpdateSubAssetPaths(entry, newPath);
            }
            if (TryGetLoaded(guid, out var loaded)) loaded.AssetPath = newPath;
        }
        MarkFolderIndexDirty();
        foreach (var (oldPath, newPath, _) in remaps)
        {
            OnAssetMoved?.Invoke(oldPath, newPath);
            movedSink?.Add((oldPath, newPath));
        }
    }
}
