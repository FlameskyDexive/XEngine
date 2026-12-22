using System;
using System.Collections.Generic;
using System.Collections.Frozen;
using System.IO;

namespace XEngine.Editor;

/// <summary>Read-only preflight for a complete source snapshot. Does not read files, register
/// assets, mint identities, or import anything. The publisher must still revalidate its snapshot.</summary>
internal sealed class AssetCopyIdentityMap
{
    private readonly FrozenDictionary<Guid, Guid> _map;
    private readonly FrozenSet<Guid> _mainSources;
    internal IReadOnlyDictionary<Guid, Guid> Mappings => _map;

    private AssetCopyIdentityMap(Dictionary<Guid, Guid> map, HashSet<Guid> mainSources)
    {
        _map = map.ToFrozenDictionary();
        _mainSources = mainSources.ToFrozenSet();
    }

    internal bool TryMap(Guid source, out Guid destination) => _map.TryGetValue(source, out destination);
    internal Guid MapMain(Guid source) => _mainSources.Contains(source) ? _map[source]
        : throw new InvalidDataException("The companion does not belong to a copied main asset or folder.");

    internal static AssetCopyIdentityMap Create(IReadOnlyList<AssetEntry> sources,
        IReadOnlyList<Guid> destinations, IReadOnlySet<Guid> occupied)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(destinations);
        ArgumentNullException.ThrowIfNull(occupied);
        if (sources.Count == 0 || sources.Count != destinations.Count)
            throw new InvalidDataException("Every source family requires exactly one destination identity.");

        var sourceIds = new HashSet<Guid>();
        var mains = new HashSet<Guid>();
        var map = new Dictionary<Guid, Guid>();
        // Validate every old identity first: a new child may not alias a later source family.
        foreach (var source in sources)
        {
            if (source == null || source.Guid == Guid.Empty || !sourceIds.Add(source.Guid))
                throw new InvalidDataException("Empty or duplicate source identity.");
            mains.Add(source.Guid);
            if (source.SubAssets == null || (source.IsFolder && source.SubAssets.Length != 0))
                throw new InvalidDataException("Invalid source subasset snapshot.");
            var stableIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var child in source.SubAssets)
            {
                if (child == null || string.IsNullOrWhiteSpace(child.StableSourceId))
                    throw new InvalidDataException("Unknown subasset source identity. Reimport the original, then take a new snapshot.");
                if (!stableIds.Add(child.StableSourceId) || child.Guid == Guid.Empty
                    || child.Guid != AssetEntry.DeriveSubAssetGuid(source.Guid, child.StableSourceId)
                    || !sourceIds.Add(child.Guid))
                    throw new InvalidDataException("Duplicate or inconsistent subasset source identity.");
            }
        }

        var targets = new HashSet<Guid>();
        for (int i = 0; i < sources.Count; i++)
        {
            var source = sources[i];
            Add(source.Guid, destinations[i]);
            foreach (var child in source.SubAssets)
                Add(child.Guid, AssetEntry.DeriveSubAssetGuid(destinations[i], child.StableSourceId));
        }
        return new AssetCopyIdentityMap(map, mains);

        void Add(Guid source, Guid target)
        {
            if (target == Guid.Empty || sourceIds.Contains(target) || occupied.Contains(target) || !targets.Add(target))
                throw new InvalidDataException("The destination identity collides with an existing or copied asset.");
            map.Add(source, target);
        }
    }
}
