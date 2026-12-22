using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace XEngine.Editor.Projects;

/// <summary>Project-local query favorites; no assets, backend references or pending edits.</summary>
internal sealed class ProjectSavedSearches
{
    internal const int Limit = 256, QueryLimit = 2048, NameLimit = 128;
    internal sealed record Search(Guid Id, string Name, string Query, int Scope, string Folder, float PreviewSize, bool ShowHidden = false);
    private sealed record Document(int Version, List<Search> Searches);
    private readonly List<Search> _searches = new();
    private readonly Dictionary<Guid, Search> _byId = new();
    private readonly string _path;
    internal IReadOnlyList<Search> Searches => _searches;
    internal int Revision { get; private set; }
    internal bool CanWrite { get; private set; } = true;

    internal ProjectSavedSearches(string projectRoot)
    {
        _path = Path.Combine(projectRoot, "UserSettings", "ProjectSavedSearches.json");
        try
        {
            if (!File.Exists(_path)) return;
            if (new FileInfo(_path).Length > 8 * 1024 * 1024) throw new InvalidDataException("Saved searches exceed 8 MiB.");
            var document = JsonSerializer.Deserialize<Document>(File.ReadAllText(_path));
            if (document is not { Version: 1, Searches: not null } || document.Searches.Count > Limit)
                throw new InvalidDataException("Unsupported saved-search document.");
            var ids = new HashSet<Guid>();
            foreach (var search in document.Searches)
                if (!IsValid(search) || !ids.Add(search.Id)) throw new InvalidDataException("Invalid saved search.");
            _searches.AddRange(document.Searches);
            foreach (var search in _searches) _byId.Add(search.Id, search);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            CanWrite = false;
            Runtime.Debug.LogWarning($"Cannot load Project saved searches: {ex.Message}");
        }
    }

    internal static bool IsValid(Search? search) => search != null && search.Id != Guid.Empty
        && !string.IsNullOrWhiteSpace(search.Name) && search.Name.Length <= NameLimit
        && search.Name.IndexOfAny(['\r', '\n', '\0']) < 0
        && !string.IsNullOrWhiteSpace(search.Query) && search.Query.Length <= QueryLimit
        && search.Scope is >= 0 and <= 3 && IsFolderContext(search.Folder)
        && float.IsFinite(search.PreviewSize) && search.PreviewSize is >= 20 and <= 128;

    private static bool IsFolderContext(string? path)
    {
        if (path == null || path.Length > 2048 || Path.IsPathRooted(path) || path.IndexOfAny(['\\', ':', '\0', '\r', '\n']) >= 0) return false;
        if (path.Length == 0) return true; // Assets root
        foreach (string segment in path.Split('/'))
            if (segment.Length == 0 || segment is "." or "..") return false;
        return true; // Both Assets-relative and Packages/... contexts are supported.
    }

    // Selection is checked for every visible tree row; keep lookup independent of favorite count.
    internal Search? Find(Guid id) => _byId.TryGetValue(id, out var search) ? search : null;

    internal bool Add(Search search)
    {
        if (!CanWrite || !IsValid(search) || Find(search.Id) != null || _searches.Count >= Limit) return false;
        var next = new List<Search>(_searches) { search };
        return Save(next);
    }

    internal bool Rename(Guid id, string name)
    {
        var current = Find(id);
        if (!CanWrite || current == null || name == null) return false;
        var renamed = current with { Name = name.Trim() };
        if (!IsValid(renamed)) return false;
        if (renamed == current) return true;
        var next = new List<Search>(_searches);
        next[next.IndexOf(current)] = renamed;
        return Save(next);
    }

    internal bool Update(Guid id, Search snapshot)
    {
        var current = Find(id);
        if (!CanWrite || current == null || snapshot == null) return false;
        // Names may have been edited in another browser while the choice was open.
        var updated = snapshot with { Id = id, Name = current.Name };
        if (!IsValid(updated)) return false;
        if (updated == current) return true;
        var next = new List<Search>(_searches);
        next[next.IndexOf(current)] = updated;
        return Save(next);
    }

    internal bool Remove(Guid id)
    {
        var current = Find(id);
        if (!CanWrite || current == null) return false;
        var next = new List<Search>(_searches);
        next.Remove(current);
        return Save(next);
    }

    /// <summary>Move one saved search before or after another search in this project's list.</summary>
    internal bool CanMove(Guid id, Guid targetId, bool after)
        => CanWrite && TryGetMoveIndices(id, targetId, after, out _, out _);

    internal bool Move(Guid id, Guid targetId, bool after)
    {
        if (!CanWrite || !TryGetMoveIndices(id, targetId, after, out int sourceIndex, out int insertIndex)) return false;
        var next = new List<Search>(_searches);
        var moving = next[sourceIndex];
        next.RemoveAt(sourceIndex);
        next.Insert(insertIndex, moving);
        return Save(next);
    }

    private bool TryGetMoveIndices(Guid id, Guid targetId, bool after, out int sourceIndex, out int insertIndex)
    {
        sourceIndex = -1; insertIndex = -1;
        if (id == Guid.Empty || targetId == Guid.Empty || id == targetId) return false;
        int targetIndex = -1;
        for (int i = 0; i < _searches.Count; i++)
        {
            if (_searches[i].Id == id) sourceIndex = i;
            if (_searches[i].Id == targetId) targetIndex = i;
        }
        if (sourceIndex < 0 || targetIndex < 0) return false;

        // The target index is evaluated after removing the source, matching a sibling
        // insertion above/below the target row. Avoid rewriting the JSON for a no-op drop.
        insertIndex = targetIndex - (sourceIndex < targetIndex ? 1 : 0) + (after ? 1 : 0);
        return insertIndex != sourceIndex;
    }

    private bool Save(List<Search> next)
    {
        string temp = _path + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(temp, JsonSerializer.Serialize(new Document(1, next), new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, _path, overwrite: true);
            _searches.Clear(); _searches.AddRange(next); Revision++;
            _byId.Clear();
            foreach (var search in next) _byId.Add(search.Id, search);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Runtime.Debug.LogWarning($"Cannot save Project saved searches: {ex.Message}");
            return false;
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
