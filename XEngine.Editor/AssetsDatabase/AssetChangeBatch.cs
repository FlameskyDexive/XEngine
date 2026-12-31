// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Editor.Importers;

namespace XEngine.Editor;

/// <summary>
/// Collects deduplicated asset mutations (imported, deleted, moved) across an editor operation or
/// watcher batch and dispatches them as Unity-style <c>"Assets/..."</c> / <c>"Packages/..."</c>
/// paths to <see cref="AssetPostprocessorPipeline.DispatchAllAssets"/>.
/// </summary>
internal sealed class AssetChangeBatch
{
    private readonly List<string> _importedRelative = [];
    private readonly HashSet<string> _importedSet = new(StringComparer.OrdinalIgnoreCase);

    private readonly List<string> _deletedRelative = [];
    private readonly HashSet<string> _deletedSet = new(StringComparer.OrdinalIgnoreCase);

    private readonly List<string> _movedToRelative = [];
    private readonly List<string> _movedFromRelative = [];
    private readonly HashSet<string> _movedKeySet = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<string> ImportedRelative => _importedRelative;
    public IReadOnlyList<string> DeletedRelative => _deletedRelative;

    public bool HasChanges
        => _importedRelative.Count > 0 || _deletedRelative.Count > 0 || _movedToRelative.Count > 0;

    public void AddImported(string? relativeOrUnityPath)
    {
        if (string.IsNullOrWhiteSpace(relativeOrUnityPath)) return;
        string normalized = AssetImporter.ToRelativeAssetPath(relativeOrUnityPath);
        if (string.IsNullOrEmpty(normalized)) return;
        if (_importedSet.Add(normalized))
            _importedRelative.Add(normalized);
    }

    public void AddImportedRange(IEnumerable<string>? paths)
    {
        if (paths == null) return;
        foreach (string p in paths)
            AddImported(p);
    }

    public void AddDeleted(string? relativeOrUnityPath)
    {
        if (string.IsNullOrWhiteSpace(relativeOrUnityPath)) return;
        string normalized = AssetImporter.ToRelativeAssetPath(relativeOrUnityPath);
        if (string.IsNullOrEmpty(normalized)) return;
        if (_deletedSet.Add(normalized))
            _deletedRelative.Add(normalized);
    }

    public void AddDeletedRange(IEnumerable<string>? paths)
    {
        if (paths == null) return;
        foreach (string p in paths)
            AddDeleted(p);
    }

    public void AddMoved(string? oldRelativeOrUnityPath, string? newRelativeOrUnityPath)
    {
        if (string.IsNullOrWhiteSpace(oldRelativeOrUnityPath) || string.IsNullOrWhiteSpace(newRelativeOrUnityPath))
            return;
        string oldRel = AssetImporter.ToRelativeAssetPath(oldRelativeOrUnityPath);
        string newRel = AssetImporter.ToRelativeAssetPath(newRelativeOrUnityPath);
        if (string.IsNullOrEmpty(oldRel) || string.IsNullOrEmpty(newRel)) return;
        string key = oldRel + "\0" + newRel;
        if (_movedKeySet.Add(key))
        {
            _movedFromRelative.Add(oldRel);
            _movedToRelative.Add(newRel);
        }
    }

    public void MergeFrom(AssetChangeBatch other)
    {
        for (int i = 0; i < other._importedRelative.Count; i++)
            AddImported(other._importedRelative[i]);
        for (int i = 0; i < other._deletedRelative.Count; i++)
            AddDeleted(other._deletedRelative[i]);
        for (int i = 0; i < other._movedToRelative.Count; i++)
            AddMoved(other._movedFromRelative[i], other._movedToRelative[i]);
    }

    public void Clear()
    {
        _importedRelative.Clear();
        _importedSet.Clear();
        _deletedRelative.Clear();
        _deletedSet.Clear();
        _movedToRelative.Clear();
        _movedFromRelative.Clear();
        _movedKeySet.Clear();
    }

    public string[] SnapshotImportedRelative()
        => _importedRelative.Count == 0 ? Array.Empty<string>() : _importedRelative.ToArray();

    public string[] SnapshotDeletedRelative()
        => _deletedRelative.Count == 0 ? Array.Empty<string>() : _deletedRelative.ToArray();

    /// <summary>
    /// Snapshots and clears this batch before invoking <see cref="AssetPostprocessorPipeline.DispatchAllAssets"/>
    /// so re-entrant asset operations inside user callbacks never mutate the in-flight snapshot.
    /// </summary>
    public void FlushToPostprocessors(bool didDomainReload = false)
    {
        if (!didDomainReload && !HasChanges) return;

        string[] imported = ToUnityPaths(_importedRelative);
        string[] deleted = ToUnityPaths(_deletedRelative);
        string[] movedTo = ToUnityPaths(_movedToRelative);
        string[] movedFrom = ToUnityPaths(_movedFromRelative);
        Clear();

        AssetPostprocessorPipeline.DispatchAllAssets(imported, deleted, movedTo, movedFrom, didDomainReload);
    }

    private static string[] ToUnityPaths(List<string> relativePaths)
    {
        if (relativePaths.Count == 0) return Array.Empty<string>();
        var result = new string[relativePaths.Count];
        for (int i = 0; i < relativePaths.Count; i++)
            result[i] = AssetImporter.ToUnityAssetPath(relativePaths[i]);
        return result;
    }
}
