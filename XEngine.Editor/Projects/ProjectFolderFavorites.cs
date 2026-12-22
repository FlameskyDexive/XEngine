using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace XEngine.Editor.Projects;

/// <summary>One project's user-owned folder shortcuts. Owned by Project, shared by all browsers;
/// independent of docking layouts and regenerable Library data. Never holds a backend alive.</summary>
internal sealed class ProjectFolderFavorites
{
    internal const int Limit = 1024;
    internal sealed record Folder(Guid Guid, string PathHint);
    private sealed record Document(int Version, List<Folder> Folders);
    private readonly List<Folder> _folders = new();
    private readonly string _path;
    internal IReadOnlyList<Folder> Folders => _folders;
    internal int Revision { get; private set; }
    internal bool CanWrite { get; private set; } = true;

    internal ProjectFolderFavorites(string projectRoot)
    {
        _path = Path.Combine(projectRoot, "UserSettings", "ProjectFavorites.json");
        try
        {
            if (!File.Exists(_path)) return;
            if (new FileInfo(_path).Length > 1024 * 1024)
                throw new InvalidDataException("Favorites file exceeds 1 MiB.");
            var document = JsonSerializer.Deserialize<Document>(File.ReadAllText(_path));
            if (document is not { Version: 1, Folders: not null } || document.Folders.Count > Limit)
                throw new InvalidDataException("Unsupported favorites document.");
            var seen = new HashSet<Guid>();
            foreach (var folder in document.Folders)
                if (folder != null && folder.Guid != Guid.Empty && IsAssetFolderPath(folder.PathHint) && seen.Add(folder.Guid))
                    _folders.Add(folder);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            // Preserve corrupt/newer settings instead of silently overwriting them on the next click.
            CanWrite = false;
            Runtime.Debug.LogWarning($"Cannot load Project favorites: {ex.Message}");
        }
    }

    internal static bool IsAssetFolderPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path) || path.Contains('\\') || path.Contains(':')) return false;
        if (path.Equals("Packages", StringComparison.OrdinalIgnoreCase) || path.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase)) return false;
        foreach (string segment in path.Split('/'))
            if (segment.Length == 0 || segment is "." or ".." || segment.StartsWith('.')) return false;
        return true;
    }

    internal bool Contains(Guid guid)
    {
        foreach (var folder in _folders)
            if (folder.Guid == guid) return true;
        return false;
    }

    internal bool Add(Guid guid, string pathHint)
    {
        if (!CanWrite || guid == Guid.Empty || !IsAssetFolderPath(pathHint) || Contains(guid) || _folders.Count >= Limit) return false;
        var next = new List<Folder>(_folders) { new(guid, pathHint) };
        return Save(next);
    }

    internal bool Remove(Guid guid)
    {
        if (!CanWrite || !Contains(guid)) return false;
        var next = new List<Folder>(_folders);
        next.RemoveAll(f => f.Guid == guid);
        return Save(next);
    }

    /// <summary>Move one folder shortcut before or after another shortcut in this project's list.</summary>
    internal bool CanMove(Guid guid, Guid targetGuid, bool after)
        => CanWrite && TryGetMoveIndices(guid, targetGuid, after, out _, out _);

    internal bool Move(Guid guid, Guid targetGuid, bool after)
    {
        if (!CanWrite || !TryGetMoveIndices(guid, targetGuid, after, out int sourceIndex, out int insertIndex)) return false;
        var next = new List<Folder>(_folders);
        var moving = next[sourceIndex];
        next.RemoveAt(sourceIndex);
        next.Insert(insertIndex, moving);
        return Save(next);
    }

    private bool TryGetMoveIndices(Guid guid, Guid targetGuid, bool after, out int sourceIndex, out int insertIndex)
    {
        sourceIndex = -1; insertIndex = -1;
        if (guid == Guid.Empty || targetGuid == Guid.Empty || guid == targetGuid) return false;
        int targetIndex = -1;
        for (int i = 0; i < _folders.Count; i++)
        {
            if (_folders[i].Guid == guid) sourceIndex = i;
            if (_folders[i].Guid == targetGuid) targetIndex = i;
        }
        if (sourceIndex < 0 || targetIndex < 0) return false;

        // The target index is evaluated after removing the source, matching a sibling
        // insertion above/below the target row. Avoid rewriting the JSON for a no-op drop.
        insertIndex = targetIndex - (sourceIndex < targetIndex ? 1 : 0) + (after ? 1 : 0);
        return insertIndex != sourceIndex;
    }

    private bool Save(List<Folder> next)
    {
        string temp = _path + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(temp, JsonSerializer.Serialize(new Document(1, next), new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, _path, overwrite: true);
            _folders.Clear(); _folders.AddRange(next);
            Revision++;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Runtime.Debug.LogWarning($"Cannot save Project favorites: {ex.Message}");
            return false;
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
