// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;
using XEngine.Editor.Projects.Packages;

namespace XEngine.Editor;

public partial class EditorAssetBackend
{
    // Called on the Packages/ watcher thread. Do not touch the resolver or database here.
    // Use the existing debounce and time-sliced import queue for ordinary embedded assets.
    private void QueueEmbeddedAssetChange(FileSystemEventArgs e)
    {
        static bool Visible(string? name)
        {
            if (string.IsNullOrEmpty(name) || IsTopLevelPackagesEntry(name)
                || name.EndsWith(".meta.tmp", StringComparison.OrdinalIgnoreCase)) return false;
            foreach (var segment in name.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                if (segment.StartsWith('.') || segment.EndsWith('~')) return false;
            return true;
        }

        bool visible = Visible(e.Name);
        if (e is RenamedEventArgs move)
        {
            bool wasVisible = Visible(move.OldName);
            if (visible && wasVisible) _watcher?.QueueEvent(FileEventType.Renamed, move.FullPath, move.OldFullPath);
            else if (visible) _watcher?.QueueEvent(FileEventType.Created, move.FullPath);
            else if (wasVisible) _watcher?.QueueEvent(FileEventType.Deleted, move.OldFullPath);
        }
        else if (visible)
        {
            var type = e.ChangeType switch
            {
                WatcherChangeTypes.Created => FileEventType.Created,
                WatcherChangeTypes.Deleted => FileEventType.Deleted,
                _ => FileEventType.Modified,
            };
            _watcher?.QueueEvent(type, e.FullPath);
        }
    }

    // A directory moved in from outside Packages can produce a single Created event.
    // Walk one level per folder event and leave actual imports to the normal batch.
    private void QueueEmbeddedChildren(string directory, string relative)
    {
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (string path in Directory.EnumerateFileSystemEntries(directory, "*", options))
        {
            string name = Path.GetFileName(path);
            if (name.StartsWith('.') || name.EndsWith('~') || name.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".meta.tmp", StringComparison.OrdinalIgnoreCase) || GetEntry(relative + "/" + name) != null) continue;
            _watcher?.QueueEvent(FileEventType.Created, path);
        }
    }

    private bool TryGetWatchedPath(string absolute, out string relative)
    {
        relative = ToRelativePath(absolute);
        if (!relative.StartsWith("../", StringComparison.Ordinal) && !Path.IsPathRooted(relative))
            return !IsPackageRelativePath(relative);

        // Only the project's embedded roots are writable here. Read-only providers and
        // external mounts must never acquire a companion as a result of a watcher event.
        var packages = PackageManager.PeekCached(_project);
        if (packages == null) return false;
        for (int i = 0; i < packages.Count; ++i)
        {
            var mount = packages[i].Mount;
            if (mount.Source != PackageSource.Embed || mount.ReadOnly) continue;
            var path = Path.GetRelativePath(mount.PhysicalRoot, absolute);
            if (path is "." or ".." || Path.IsPathRooted(path) || path.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                continue;
            relative = NormalizePath(mount.LogicalRoot + "/" + path);
            return true;
        }
        return false;
    }
}
