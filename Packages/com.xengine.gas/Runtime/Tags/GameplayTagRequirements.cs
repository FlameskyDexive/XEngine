// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine;
using XEngine.Runtime;

namespace XEngine.GAS;

/// <summary>Boolean operator for a <see cref="GameplayTagQueryNode"/>.</summary>
public enum GameplayTagQueryOp : byte
{
    AnyTagsMatch = 0,
    AllTagsMatch = 1,
    NoTagsMatch = 2,
    AnyExprMatch = 3,
    AllExprMatch = 4,
    NoExprMatch = 5,
}

/// <summary>
/// Composable boolean query expression over GameplayTags (UE-style <c>FGameplayTagQuery</c>).
/// Supports nested logical expressions such as <c>(A AND B) AND NOT (C OR D)</c>.
/// </summary>
public sealed class GameplayTagQueryNode
{
    public GameplayTagQueryOp Operator = GameplayTagQueryOp.AllTagsMatch;
    public GameplayTagSet Tags = GameplayTagSet.Empty;
    public bool ExactMatch;
    public List<GameplayTagQueryNode> Children = new();

    public static GameplayTagQueryNode AllTags(params GameplayTag[] tags)
        => new() { Operator = GameplayTagQueryOp.AllTagsMatch, Tags = new GameplayTagSet(tags) };

    public static GameplayTagQueryNode AnyTags(params GameplayTag[] tags)
        => new() { Operator = GameplayTagQueryOp.AnyTagsMatch, Tags = new GameplayTagSet(tags) };

    public static GameplayTagQueryNode NoTags(params GameplayTag[] tags)
        => new() { Operator = GameplayTagQueryOp.NoTagsMatch, Tags = new GameplayTagSet(tags) };

    public static GameplayTagQueryNode AllExpr(params GameplayTagQueryNode[] children)
    {
        var node = new GameplayTagQueryNode { Operator = GameplayTagQueryOp.AllExprMatch };
        for (int i = 0; i < children.Length; i++)
            node.Children.Add(children[i]);
        return node;
    }

    public static GameplayTagQueryNode AnyExpr(params GameplayTagQueryNode[] children)
    {
        var node = new GameplayTagQueryNode { Operator = GameplayTagQueryOp.AnyExprMatch };
        for (int i = 0; i < children.Length; i++)
            node.Children.Add(children[i]);
        return node;
    }

    public static GameplayTagQueryNode NoExpr(params GameplayTagQueryNode[] children)
    {
        var node = new GameplayTagQueryNode { Operator = GameplayTagQueryOp.NoExprMatch };
        for (int i = 0; i < children.Length; i++)
            node.Children.Add(children[i]);
        return node;
    }

    [HotPath]
    public bool Matches(GameplayTagCountContainer container)
    {
        switch (Operator)
        {
            case GameplayTagQueryOp.AllTagsMatch:
                return ExactMatch ? container.HasAllTagsExact(in Tags) : container.HasAllTags(in Tags);
            case GameplayTagQueryOp.AnyTagsMatch:
                return ExactMatch ? container.HasAnyTagsExact(in Tags) : container.HasAnyTags(in Tags);
            case GameplayTagQueryOp.NoTagsMatch:
                return ExactMatch ? !container.HasAnyTagsExact(in Tags) : !container.HasAnyTags(in Tags);
            case GameplayTagQueryOp.AllExprMatch:
                for (int i = 0; i < Children.Count; i++)
                {
                    if (!Children[i].Matches(container))
                        return false;
                }
                return true;
            case GameplayTagQueryOp.AnyExprMatch:
                for (int i = 0; i < Children.Count; i++)
                {
                    if (Children[i].Matches(container))
                        return true;
                }
                return false;
            case GameplayTagQueryOp.NoExprMatch:
                for (int i = 0; i < Children.Count; i++)
                {
                    if (Children[i].Matches(container))
                        return false;
                }
                return true;
            default:
                return false;
        }
    }

    [HotPath]
    public bool Matches(GameplayTagContainer container)
    {
        switch (Operator)
        {
            case GameplayTagQueryOp.AllTagsMatch:
                if (!ExactMatch) return container.HasAll(in Tags);
                for (int i = 0; i < Tags.Count; i++)
                    if (!container.HasTagExact(Tags[i])) return false;
                return true;
            case GameplayTagQueryOp.AnyTagsMatch:
                if (!ExactMatch) return container.HasAny(in Tags);
                for (int i = 0; i < Tags.Count; i++)
                    if (container.HasTagExact(Tags[i])) return true;
                return false;
            case GameplayTagQueryOp.NoTagsMatch:
                if (!ExactMatch) return container.HasNone(in Tags);
                for (int i = 0; i < Tags.Count; i++)
                    if (container.HasTagExact(Tags[i])) return false;
                return true;
            case GameplayTagQueryOp.AllExprMatch:
                for (int i = 0; i < Children.Count; i++)
                    if (!Children[i].Matches(container)) return false;
                return true;
            case GameplayTagQueryOp.AnyExprMatch:
                for (int i = 0; i < Children.Count; i++)
                    if (Children[i].Matches(container)) return true;
                return false;
            case GameplayTagQueryOp.NoExprMatch:
                for (int i = 0; i < Children.Count; i++)
                    if (Children[i].Matches(container)) return false;
                return true;
            default:
                return false;
        }
    }
}

/// <summary>
/// Standard GAS Require/Ignore tag gate with optional advanced <see cref="TagQuery"/>.
/// An empty requirement always passes.
/// </summary>
[InlineProperty]
public struct GameplayTagRequirements
{
    public static readonly GameplayTagRequirements Empty = default;

    public GameplayTagSet RequireTags;
    public GameplayTagSet IgnoreTags;
    public GameplayTagQueryNode? TagQuery;

    public readonly bool IsEmpty => RequireTags.IsEmpty && IgnoreTags.IsEmpty && TagQuery == null;

    [HotPath]
    public readonly bool RequirementsMet(GameplayTagCountContainer container)
    {
        if (!RequireTags.IsEmpty && !container.HasAllTags(in RequireTags))
            return false;
        if (!IgnoreTags.IsEmpty && container.HasAnyTags(in IgnoreTags))
            return false;
        if (TagQuery != null && !TagQuery.Matches(container))
            return false;
        return true;
    }

    [HotPath]
    public readonly bool RequirementsMet(GameplayTagContainer container)
    {
        if (!RequireTags.IsEmpty && !container.HasAll(in RequireTags))
            return false;
        if (!IgnoreTags.IsEmpty && container.HasAny(in IgnoreTags))
            return false;
        if (TagQuery != null && !TagQuery.Matches(container))
            return false;
        return true;
    }
}
