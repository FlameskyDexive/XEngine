// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Echo;
using XEngine.Runtime.Resources;

namespace XEngine.Runtime;

/// <summary>Serializable, build-visible category/label to sprite mappings.</summary>
[CreateAssetMenu("2D/Sprite Library", Extension = ".asset", Order = 70)]
public sealed class SpriteLibrary : ScriptableObject
{
    public sealed class Entry
    {
        public string Category = "";
        public string Label = "";
        public AssetRef<Sprite> Sprite;
        [HideInInspector] public string LegacyId = "";
    }

    public List<Entry> Entries = [];
    public uint Version { get; private set; }

    private Entry? Find(string category, string label)
    {
        for (int i = Entries.Count - 1; i >= 0; i--)
            if (Entries[i] is { } entry && entry.Category == category && entry.Label == label) return entry;
        return null;
    }

    public void Add(string category, string label, string spriteId)
    {
        Add(category, label, Guid.TryParse(spriteId, out var id) ? new AssetRef<Sprite>(id) : default(AssetRef<Sprite>));
        Find(category, label)!.LegacyId = spriteId;
    }

    public void Add(string category, string label, AssetRef<Sprite> sprite)
    {
        var entry = Find(category, label);
        if (entry == null) Entries.Add(entry = new() { Category = category, Label = label });
        entry.Sprite = sprite;
        entry.LegacyId = "";
        Refresh();
    }

    /// <summary>Call after modifying Entries directly at runtime.</summary>
    public void Refresh() => Version++;
    public override void OnValidate() => Refresh();

    public string? Get(string category, string label)
    {
        var entry = Find(category, label);
        return entry == null ? null : !string.IsNullOrEmpty(entry.LegacyId) ? entry.LegacyId : entry.Sprite.AssetID.ToString();
    }

    public bool TryResolve(string category, string label, out AssetRef<Sprite> sprite)
    {
        sprite = Find(category, label)?.Sprite ?? default;
        return !sprite.IsExplicitNull;
    }
}
