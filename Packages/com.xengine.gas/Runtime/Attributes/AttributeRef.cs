// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Echo;
using XEngine.Runtime;

namespace XEngine.GAS;

/// <summary>
/// Serializable identifier targeting a specific attribute inside a named <see cref="AttributeSet"/>
/// (e.g. <c>Combat.Health</c>). Persisted cleanly in Echo text.
/// </summary>
[InlineProperty]
public struct AttributeRef : IEquatable<AttributeRef>, ISerializable
{
    public string SetName;
    public string AttributeName;

    public AttributeRef(string setName, string attributeName)
    {
        SetName = setName ?? string.Empty;
        AttributeName = attributeName ?? string.Empty;
    }

    public readonly bool IsValid => !string.IsNullOrEmpty(SetName) && !string.IsNullOrEmpty(AttributeName);

    public readonly string FullName => IsValid ? $"{SetName}.{AttributeName}" : string.Empty;

    public static AttributeRef Parse(string? fullName)
    {
        if (string.IsNullOrWhiteSpace(fullName))
            return default;
        int dot = fullName.IndexOf('.');
        if (dot <= 0 || dot >= fullName.Length - 1)
            return default;
        return new AttributeRef(fullName.Substring(0, dot).Trim(), fullName.Substring(dot + 1).Trim());
    }

    public readonly bool Equals(AttributeRef other)
    {
        return string.Equals(SetName, other.SetName, StringComparison.OrdinalIgnoreCase)
            && string.Equals(AttributeName, other.AttributeName, StringComparison.OrdinalIgnoreCase);
    }

    public readonly override bool Equals(object? obj) => obj is AttributeRef other && Equals(other);

    public readonly override int GetHashCode()
    {
        int h1 = SetName != null ? StringComparer.OrdinalIgnoreCase.GetHashCode(SetName) : 0;
        int h2 = AttributeName != null ? StringComparer.OrdinalIgnoreCase.GetHashCode(AttributeName) : 0;
        return HashCode.Combine(h1, h2);
    }

    public readonly override string ToString() => IsValid ? FullName : "(None)";

    public static bool operator ==(AttributeRef left, AttributeRef right) => left.Equals(right);
    public static bool operator !=(AttributeRef left, AttributeRef right) => !left.Equals(right);

    public void Serialize(ref EchoObject value, SerializationContext ctx)
    {
        value.Add("Set", new EchoObject(SetName ?? string.Empty));
        value.Add("Attr", new EchoObject(AttributeName ?? string.Empty));
    }

    public void Deserialize(EchoObject value, SerializationContext ctx)
    {
        SetName = value.TryGet("Set", out EchoObject? s) && s is not null ? s.StringValue : string.Empty;
        AttributeName = value.TryGet("Attr", out EchoObject? a) && a is not null ? a.StringValue : string.Empty;
    }
}
