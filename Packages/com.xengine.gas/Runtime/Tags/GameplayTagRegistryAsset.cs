// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Runtime;

namespace XEngine.GAS;

/// <summary>Single authored tag declaration inside <see cref="GameplayTagRegistryAsset"/>.</summary>
public sealed class GameplayTagDefinition
{
    [Required]
    public string Name = "";

    public string Description = "";
}

/// <summary>
/// Project-wide authored GameplayTag dictionary persisted as Echo text.
/// Registers all declared tags into <see cref="GameplayTagRegistry"/> on load/validate.
/// </summary>
[CreateAssetMenu("GAS/Gameplay Tag Registry")]
public sealed class GameplayTagRegistryAsset : ScriptableObject
{
    [ListDrawerSettings(ShowItemCount = true, ListElementLabelName = "Name")]
    public List<GameplayTagDefinition> Tags = new();

    protected override void OnEnable()
    {
        GameplayTagRegistry.RegisterFromAsset(this);
    }

    public override void OnValidate()
    {
        Tags ??= new List<GameplayTagDefinition>();
        for (int i = Tags.Count - 1; i >= 0; i--)
        {
            if (Tags[i] == null)
            {
                Tags.RemoveAt(i);
                continue;
            }
            Tags[i].Name = GameplayTagRegistry.NormalizeName(Tags[i].Name);
        }
        GameplayTagRegistry.RegisterFromAsset(this);
    }

    public bool ContainsTag(string tagName)
    {
        string normalized = GameplayTagRegistry.NormalizeName(tagName);
        if (normalized.Length == 0)
            return false;
        for (int i = 0; i < Tags.Count; i++)
        {
            if (string.Equals(Tags[i].Name, normalized, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public bool AddTag(string tagName, string description = "")
    {
        string normalized = GameplayTagRegistry.NormalizeName(tagName);
        if (normalized.Length == 0 || ContainsTag(normalized))
            return false;

        Tags.Add(new GameplayTagDefinition { Name = normalized, Description = description });
        GameplayTagRegistry.GetOrRegister(normalized);
        return true;
    }

    public bool RemoveTag(string tagName, bool removeDescendants = true)
    {
        string normalized = GameplayTagRegistry.NormalizeName(tagName);
        if (normalized.Length == 0)
            return false;

        string prefix = normalized + ".";
        bool removed = false;
        for (int i = Tags.Count - 1; i >= 0; i--)
        {
            string entry = Tags[i].Name;
            if (string.Equals(entry, normalized, StringComparison.OrdinalIgnoreCase)
                || (removeDescendants && entry.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            {
                Tags.RemoveAt(i);
                removed = true;
            }
        }
        return removed;
    }
}
