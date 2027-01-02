// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine;

namespace XEngine.GAS;

/// <summary>
/// Mutable runtime container of distinct <see cref="GameplayTag"/>s.
/// Suitable for transient tag snapshots, GameplayEffectContext tags, and set operations.
/// </summary>
public sealed class GameplayTagContainer
{
    private readonly List<GameplayTag> _tags;

    public GameplayTagContainer(int capacity = 8)
    {
        _tags = new List<GameplayTag>(capacity);
    }

    public int Count => _tags.Count;
    public bool IsEmpty => _tags.Count == 0;
    public IReadOnlyList<GameplayTag> Tags => _tags;
    public GameplayTag this[int index] => _tags[index];

    public bool AddTag(GameplayTag tag)
    {
        if (!tag.IsValid)
            return false;
        for (int i = 0; i < _tags.Count; i++)
        {
            if (_tags[i] == tag)
                return false;
        }
        _tags.Add(tag);
        return true;
    }

    public void AddTags(in GameplayTagSet set)
    {
        GameplayTag[] tags = set.Tags;
        for (int i = 0; i < tags.Length; i++)
            AddTag(tags[i]);
    }

    public void AddTags(GameplayTagContainer? other)
    {
        if (other == null)
            return;
        for (int i = 0; i < other._tags.Count; i++)
            AddTag(other._tags[i]);
    }

    public bool RemoveTag(GameplayTag tag)
    {
        for (int i = 0; i < _tags.Count; i++)
        {
            if (_tags[i] == tag)
            {
                _tags.RemoveAt(i);
                return true;
            }
        }
        return false;
    }

    public void RemoveTags(in GameplayTagSet set)
    {
        GameplayTag[] tags = set.Tags;
        for (int i = 0; i < tags.Length; i++)
            RemoveTag(tags[i]);
    }

    public void Clear() => _tags.Clear();

    [HotPath]
    public bool HasTag(GameplayTag tag)
    {
        if (!tag.IsValid)
            return false;
        for (int i = 0; i < _tags.Count; i++)
        {
            if (_tags[i].HasTag(tag))
                return true;
        }
        return false;
    }

    [HotPath]
    public bool HasTagExact(GameplayTag tag)
    {
        if (!tag.IsValid)
            return false;
        for (int i = 0; i < _tags.Count; i++)
        {
            if (_tags[i].HasTagExact(tag))
                return true;
        }
        return false;
    }

    [HotPath]
    public bool HasAll(in GameplayTagSet required)
    {
        GameplayTag[] tags = required.Tags;
        for (int i = 0; i < tags.Length; i++)
        {
            if (!HasTag(tags[i]))
                return false;
        }
        return true;
    }

    [HotPath]
    public bool HasAny(in GameplayTagSet queries)
    {
        GameplayTag[] tags = queries.Tags;
        for (int i = 0; i < tags.Length; i++)
        {
            if (HasTag(tags[i]))
                return true;
        }
        return false;
    }

    [HotPath]
    public bool HasNone(in GameplayTagSet blocked) => !HasAny(in blocked);

    public GameplayTagSet ToTagSet() => new(_tags);
}
