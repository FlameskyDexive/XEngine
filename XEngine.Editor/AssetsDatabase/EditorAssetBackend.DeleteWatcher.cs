using System;
using System.Collections.Generic;
using System.IO;
using XEngine.Editor.Projects.Scripting;
using XEngine.Editor.Thumbnails;
using XEngine.Runtime;

namespace XEngine.Editor;

public partial class EditorAssetBackend
{
    // Observe an external deletion. Never delete an Assets source or companion here.
    private void ProcessSourceDeletion(string relativePath)
    {
        // Cache loads publish under the same lock; none can repopulate a retired GUID.
        lock (_loadLock) RemoveDeletedSourceTree(relativePath);
    }

    private void RemoveDeletedSourceTree(string relativePath)
    {
        if (relativePath.Length == 0 || IsPackageRelativePath(relativePath)
            || !TryResolveAssetPath(relativePath, out string absolute)
            || Directory.Exists(absolute) || File.Exists(absolute)
            || GetEntry(relativePath) is not { } root) return;

        var removed = new List<AssetEntry>();
        string prefix = relativePath + "/";
        foreach (var pair in _pathToGuid)
            if ((pair.Key.Equals(relativePath, StringComparison.OrdinalIgnoreCase)
                    || root.IsFolder && pair.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                && _guidToEntry.TryGetValue(pair.Value, out var entry))
                removed.Add(entry);

        // Recheck before mutating. A restored/replaced source belongs to later create events.
        if (Directory.Exists(absolute) || File.Exists(absolute)) return;
        foreach (var entry in removed)
        {
            _pathToGuid.Remove(entry.Path);
            _guidToEntry.TryRemove(entry.Guid, out _);
        }

        var changes = new Dictionary<Guid, EngineObject?>();
        foreach (var entry in removed)
        {
            DisposeAndRemove(entry.Guid, notify: false);
            _dependencies.RemoveAsset(entry.Guid);
            ThumbnailGenerator.DeleteThumbnail(entry.Guid, _project.ThumbnailsPath);
            InvalidateThumbnailTexture(entry.Guid);
            try { File.Delete(GetCachePath(entry.Guid)); } catch { }
            changes[entry.Guid] = null;
            if (entry.SubAssets != null)
                foreach (var sub in entry.SubAssets)
                {
                    RemoveSubAsset(sub.Guid, includeThumbnails: true, notify: false);
                    changes[sub.Guid] = null;
                }
            string path = GetEntryAbsolutePath(entry);
            string? key = NormalizeAbsolutePath(path);
            if (key != null) _internalWriteRecords.Remove(key);
            key = NormalizeAbsolutePath(path + ".meta");
            if (key != null) _internalWriteRecords.Remove(key);
            _batchDeleted.Add(entry.Path);
            _batchResourcesChanged |= IsResourcesPath(entry.Path);
            if (entry.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                ScriptAssemblyManager.RequestRecompile();
        }
        LabelIndexVersion++;
        _batchMetadataChanged = true;
        MarkFolderIndexDirty();
        if (_batchResourcesChanged) RefreshResourcesMap();
        // Every index, resident, dependency and cache has gone before graph subscribers run.
        NotifyAssetsPublished(changes);
    }
}
