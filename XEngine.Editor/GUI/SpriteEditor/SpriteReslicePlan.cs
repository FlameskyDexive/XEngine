// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Importers;

/// <summary>
/// A preview of an atlas edit. Only a unique, unchanged rectangle is safe to pair automatically.
/// Assigning a replacement transfers the original source key instead of rewriting every referencing asset.
/// </summary>
public sealed class SpriteReslicePlan
{
    public const int Keep = -1;
    public const int Remove = -2;
    private readonly SpriteSliceData[] _originals, _generated;
    private readonly int[] _replacement, _owner;

    public int OriginalCount => _originals.Length;
    public int GeneratedCount => _generated.Length;
    public int AutomaticMatches { get; }
    public int RemovedCount { get; private set; }
    public int Replacement(int original) => _replacement[original];
    internal SpriteSliceData Original(int index) => _originals[index];
    internal SpriteSliceData Generated(int index) => _generated[index];

    public SpriteReslicePlan(IReadOnlyList<SpriteSliceData> originals, IReadOnlyList<SpriteSliceData> generated)
    {
        _originals = Copy(originals);
        _generated = Copy(generated);
        // A caller may pass the result of an earlier reslice. Only the mapping below can
        // transfer an old ID, otherwise releasing an exact match could leave two owners.
        var reserved = new HashSet<string>(StringComparer.Ordinal);
        foreach (var original in _originals) reserved.Add(original.SpriteId);
        foreach (var candidate in _generated)
            if (!reserved.Add(candidate.SpriteId)) candidate.SpriteId = SpriteSliceData.NewId();
        _replacement = new int[_originals.Length];
        _owner = new int[_generated.Length];
        Array.Fill(_owner, -1);
        Array.Fill(_replacement, Keep);

        var oldRects = Index(_originals);
        var newRects = Index(_generated);
        foreach (var (rect, oldIndex) in oldRects)
        {
            if (oldIndex < 0 || !newRects.TryGetValue(rect, out int next) || next < 0) continue;
            TryReplace(oldIndex, next);
            AutomaticMatches++;
        }
    }

    private static SpriteSliceData[] Copy(IReadOnlyList<SpriteSliceData> input)
    {
        var copies = new SpriteSliceData[input.Count];
        for (int i = 0; i < input.Count; i++)
        {
            var copy = input[i].Snapshot();
            if (string.IsNullOrWhiteSpace(copy.SpriteId)) copy.SpriteId = SpriteSliceData.NewId();
            copies[i] = copy;
        }
        return copies;
    }

    private static Dictionary<(int, int, int, int), int> Index(SpriteSliceData[] slices)
    {
        var index = new Dictionary<(int, int, int, int), int>(slices.Length);
        for (int i = 0; i < slices.Length; i++)
        {
            var r = slices[i].Rect;
            var key = (r.X, r.Y, r.Width, r.Height);
            if (!index.TryAdd(key, i)) index[key] = -1;
        }
        return index;
    }

    /// <summary>Use Keep to keep a separate original, Remove to retire it, or the zero-based replacement index.
    /// Release an occupied rectangle before assigning it to another sprite.</summary>
    public bool TryReplace(int original, int replacement)
    {
        if ((uint)original >= _originals.Length || replacement < Remove || replacement >= _generated.Length) return false;
        if (replacement >= 0 && _owner[replacement] >= 0 && _owner[replacement] != original) return false;
        int before = _replacement[original];
        if (before >= 0) _owner[before] = -1;
        if (replacement >= 0) _owner[replacement] = original;
        if (before == Remove) RemovedCount--;
        if (replacement == Remove) RemovedCount++;
        _replacement[original] = replacement;
        return true;
    }

    /// <summary>Direct, saved asset references known to the editor. Unsaved scene edits are not indexed.</summary>
    public string[] References(Guid texture, int original)
        => References(texture, _originals[original].SpriteId);

    internal static string[] References(Guid texture, string spriteId)
    {
        if (texture == Guid.Empty || string.IsNullOrWhiteSpace(spriteId) || EditorAssetBackend.Instance is not { } db)
            return [];
        var owners = db.Dependencies.GetDependents(AssetEntry.DeriveSubAssetGuid(texture, spriteId));
        var paths = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var id in owners) paths.Add(db.GuidToPathIncludingSubAssets(id) ?? id.ToString());
        var result = new string[paths.Count];
        paths.CopyTo(result);
        return result;
    }

    /// <summary>Build a fresh draft. Unassigned originals stay in the result unless explicitly removed.</summary>
    public List<SpriteSliceData> Resolve()
    {
        var slices = new List<SpriteSliceData>(_generated.Length);
        for (int i = 0; i < _generated.Length; i++)
        {
            var generated = _generated[i];
            int owner = _owner[i];
            var result = owner < 0 ? generated.Snapshot() : _originals[owner].Snapshot();
            result.Rect = generated.Rect;
            slices.Add(result);
        }
        for (int i = 0; i < _replacement.Length; i++)
            if (_replacement[i] == Keep) slices.Add(_originals[i].Snapshot());
        return slices;
    }
}
