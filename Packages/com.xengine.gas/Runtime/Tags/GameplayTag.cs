// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine;
using XEngine.Echo;

namespace XEngine.GAS;

/// <summary>
/// Hierarchical dot-separated gameplay tag value type (e.g. <c>State.Debuff.Stun</c>).
/// Backed by an interned dense ID in <see cref="GameplayTagRegistry"/> for O(1) allocation-free
/// equality and hierarchy checks; persists cleanly as its canonical string in Echo text assets.
/// </summary>
public struct GameplayTag : IEquatable<GameplayTag>, IComparable<GameplayTag>, ISerializable
{
    public static readonly GameplayTag None = default;

    private int _id;

    public GameplayTag(string? name)
    {
        _id = GameplayTagRegistry.GetOrRegister(name);
    }

    private GameplayTag(int id)
    {
        _id = id;
    }

    internal static GameplayTag FromIdUnsafe(int id) => new(id);

    /// <summary>Interned dense integer ID (0 means invalid / <see cref="None"/>).</summary>
    public readonly int Id => _id;

    /// <summary>True when this tag resolves to a valid registered tag.</summary>
    public readonly bool IsValid => _id > GameplayTagRegistry.InvalidId;

    /// <summary>Canonical dot-separated tag path (empty when invalid).</summary>
    public readonly string Name => GameplayTagRegistry.GetName(_id);

    /// <summary>Leaf segment of the tag path (e.g. <c>"Stun"</c> for <c>"State.Debuff.Stun"</c>).</summary>
    public readonly string ShortName => GameplayTagRegistry.GetShortName(_id);

    /// <summary>Deterministic 64-bit FNV-1a hash of the canonical tag path.</summary>
    public readonly ulong Hash64 => GameplayTagRegistry.GetHash64(_id);

    /// <summary>Immediate parent tag, or <see cref="None"/> if this is a root tag.</summary>
    public readonly GameplayTag Parent => new(GameplayTagRegistry.GetParentId(_id));

    /// <summary>True when this tag is valid and has no parent.</summary>
    public readonly bool IsRoot => IsValid && GameplayTagRegistry.GetParentId(_id) == GameplayTagRegistry.InvalidId;

    /// <summary>Zero-based hierarchy depth (-1 when invalid).</summary>
    public readonly int Depth => GameplayTagRegistry.GetDepth(_id);

    /// <summary>
    /// Hierarchical match: returns true if this tag equals <paramref name="other"/> OR is a
    /// descendant of <paramref name="other"/> (e.g. <c>State.Debuff.Stun.HasTag(State.Debuff)</c> is true).
    /// </summary>
    [HotPath]
    public readonly bool HasTag(GameplayTag other) => GameplayTagRegistry.HasTag(_id, other._id);

    /// <summary>Exact match only: returns true iff both tags are valid and have the exact same identity.</summary>
    [HotPath]
    public readonly bool HasTagExact(GameplayTag other) => _id > GameplayTagRegistry.InvalidId && _id == other._id;

    /// <summary>Returns true iff this tag is a strict descendant of <paramref name="ancestor"/>.</summary>
    [HotPath]
    public readonly bool IsDescendantOf(GameplayTag ancestor) => GameplayTagRegistry.IsDescendantOf(_id, ancestor._id);

    [HotPath]
    public readonly bool Equals(GameplayTag other) => _id == other._id;

    public readonly override bool Equals(object? obj) => obj is GameplayTag other && _id == other._id;

    [HotPath]
    public readonly override int GetHashCode() => _id;

    public readonly int CompareTo(GameplayTag other)
    {
        if (_id == other._id)
            return 0;
        return string.Compare(Name, other.Name, StringComparison.OrdinalIgnoreCase);
    }

    public readonly override string ToString() => IsValid ? Name : "(None)";

    [HotPath]
    public static bool operator ==(GameplayTag left, GameplayTag right) => left._id == right._id;

    [HotPath]
    public static bool operator !=(GameplayTag left, GameplayTag right) => left._id != right._id;

    public static implicit operator GameplayTag(string? name) => new(name);

    public void Serialize(ref EchoObject value, SerializationContext ctx)
    {
        value.Add("Name", new EchoObject(Name));
    }

    public void Deserialize(EchoObject value, SerializationContext ctx)
    {
        if (value.TryGet("Name", out EchoObject? nameObj) && nameObj is not null)
            _id = GameplayTagRegistry.GetOrRegister(nameObj.StringValue);
        else
            _id = GameplayTagRegistry.InvalidId;
    }
}
