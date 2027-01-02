// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine;
using XEngine.Echo;

namespace XEngine.GAS;

/// <summary>
/// Read-only / authored tag set backed by a compact <see cref="GameplayTag"/> array.
/// All query operations are allocation-free indexed loops suitable for hot paths.
/// </summary>
public struct GameplayTagSet : ISerializable
{
    public static readonly GameplayTagSet Empty = new(Array.Empty<GameplayTag>());

    [SerializeField]
    private GameplayTag[]? _tags;

    public GameplayTagSet(params GameplayTag[]? tags)
    {
        if (tags == null || tags.Length == 0)
        {
            _tags = Array.Empty<GameplayTag>();
            return;
        }

        // Compact out invalid tags and duplicates while preserving order.
        int validCount = 0;
        for (int i = 0; i < tags.Length; i++)
        {
            if (!tags[i].IsValid)
                continue;
            bool dup = false;
            for (int j = 0; j < i; j++)
            {
                if (tags[j] == tags[i])
                {
                    dup = true;
                    break;
                }
            }
            if (!dup)
                validCount++;
        }

        if (validCount == 0)
        {
            _tags = Array.Empty<GameplayTag>();
            return;
        }

        var compacted = new GameplayTag[validCount];
        int write = 0;
        for (int i = 0; i < tags.Length; i++)
        {
            if (!tags[i].IsValid)
                continue;
            bool dup = false;
            for (int j = 0; j < write; j++)
            {
                if (compacted[j] == tags[i])
                {
                    dup = true;
                    break;
                }
            }
            if (!dup)
                compacted[write++] = tags[i];
        }
        _tags = compacted;
    }

    public GameplayTagSet(IReadOnlyList<GameplayTag>? tags)
    {
        if (tags == null || tags.Count == 0)
        {
            _tags = Array.Empty<GameplayTag>();
            return;
        }

        var copy = new GameplayTag[tags.Count];
        for (int i = 0; i < tags.Count; i++)
            copy[i] = tags[i];
        this = new GameplayTagSet(copy);
    }

    public GameplayTagSet(params string[]? tagNames)
    {
        if (tagNames == null || tagNames.Length == 0)
        {
            _tags = Array.Empty<GameplayTag>();
            return;
        }

        var arr = new GameplayTag[tagNames.Length];
        for (int i = 0; i < tagNames.Length; i++)
            arr[i] = new GameplayTag(tagNames[i]);
        this = new GameplayTagSet(arr);
    }

    public readonly GameplayTag[] Tags => _tags ?? Array.Empty<GameplayTag>();

    public readonly int Count => _tags?.Length ?? 0;

    public readonly bool IsEmpty => _tags == null || _tags.Length == 0;

    public readonly GameplayTag this[int index] => Tags[index];

    [HotPath]
    public readonly bool HasTag(GameplayTag tag)
    {
        GameplayTag[]? tags = _tags;
        if (tags == null || !tag.IsValid)
            return false;
        for (int i = 0; i < tags.Length; i++)
        {
            if (tags[i].HasTag(tag))
                return true;
        }
        return false;
    }

    [HotPath]
    public readonly bool HasTagExact(GameplayTag tag)
    {
        GameplayTag[]? tags = _tags;
        if (tags == null || !tag.IsValid)
            return false;
        for (int i = 0; i < tags.Length; i++)
        {
            if (tags[i].HasTagExact(tag))
                return true;
        }
        return false;
    }

    [HotPath]
    public readonly bool HasAll(in GameplayTagSet other)
    {
        GameplayTag[]? required = other._tags;
        if (required == null || required.Length == 0)
            return true;
        for (int i = 0; i < required.Length; i++)
        {
            if (!HasTag(required[i]))
                return false;
        }
        return true;
    }

    [HotPath]
    public readonly bool HasAllExact(in GameplayTagSet other)
    {
        GameplayTag[]? required = other._tags;
        if (required == null || required.Length == 0)
            return true;
        for (int i = 0; i < required.Length; i++)
        {
            if (!HasTagExact(required[i]))
                return false;
        }
        return true;
    }

    [HotPath]
    public readonly bool HasAny(in GameplayTagSet other)
    {
        GameplayTag[]? queries = other._tags;
        if (queries == null || queries.Length == 0 || _tags == null || _tags.Length == 0)
            return false;
        for (int i = 0; i < queries.Length; i++)
        {
            if (HasTag(queries[i]))
                return true;
        }
        return false;
    }

    [HotPath]
    public readonly bool HasAnyExact(in GameplayTagSet other)
    {
        GameplayTag[]? queries = other._tags;
        if (queries == null || queries.Length == 0 || _tags == null || _tags.Length == 0)
            return false;
        for (int i = 0; i < queries.Length; i++)
        {
            if (HasTagExact(queries[i]))
                return true;
        }
        return false;
    }

    [HotPath]
    public readonly bool HasNone(in GameplayTagSet other) => !HasAny(in other);

    public void Serialize(ref EchoObject value, SerializationContext ctx)
    {
        var list = EchoObject.NewList();
        GameplayTag[]? tags = _tags;
        if (tags != null)
        {
            for (int i = 0; i < tags.Length; i++)
            {
                if (tags[i].IsValid)
                    list.ListAdd(new EchoObject(tags[i].Name));
            }
        }
        value.Add("Tags", list);
    }

    public void Deserialize(EchoObject value, SerializationContext ctx)
    {
        if (value.TryGet("Tags", out EchoObject? listObj) && listObj is not null && listObj.TagType == EchoType.List)
        {
            var raw = listObj.List;
            if (raw.Count == 0)
            {
                _tags = Array.Empty<GameplayTag>();
                return;
            }
            var parsed = new GameplayTag[raw.Count];
            for (int i = 0; i < raw.Count; i++)
                parsed[i] = new GameplayTag(raw[i].StringValue);
            this = new GameplayTagSet(parsed);
        }
        else
        {
            _tags = Array.Empty<GameplayTag>();
        }
    }
}
