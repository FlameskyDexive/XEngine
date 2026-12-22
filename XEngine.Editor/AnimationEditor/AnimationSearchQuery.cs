using System;
using System.Collections.Generic;
using System.Text;

namespace XEngine.Editor.AnimationEditor;

/// <summary>The Animation window's small query language; parsed only when its text changes.</summary>
internal sealed class AnimationSearchQuery
{
    internal enum TermKind { Type, Property, Name }
    internal readonly record struct Term(TermKind Kind, string Value, int Start, int Length, bool Quoted, bool Complete);
    internal const int MaxLength = 4096, MaxTerms = 128;
    private static readonly char[] Separators = { ' ', '\t', ',', '*', '?' };
    internal readonly List<string> Components = new(), Properties = new(), Names = new();
    internal readonly List<Term> Terms = new();
    internal bool IsActive => IsTruncated || Components.Count + Properties.Count + Names.Count != 0;
    internal bool IsTruncated { get; }

    internal AnimationSearchQuery(string text)
    {
        IsTruncated = text.Length > MaxLength;
        int length = Math.Min(text.Length, MaxLength);
        var buffer = new StringBuilder(length); var offsets = new List<int>(length + 1);
        // Retain original source positions while applying the installed one-space rewrite.
        // The document consumer can then edit one token without rewriting an untouched query.
        for (int i = 0; i < length; i++)
        {
            offsets.Add(i); buffer.Append(text[i]);
            if (text[i] == '=' && i + 1 < length && text[i + 1] == ' ') i++;
        }
        offsets.Add(length); string source = buffer.ToString();
        int start = 0, terms = 0;
        while (start < source.Length && Array.IndexOf(Separators, source[start]) >= 0) start++;
        while (start < source.Length)
        {
            if (terms == MaxTerms) { IsTruncated = true; break; }
            int end = source.IndexOfAny(Separators, start);
            int q1 = source.IndexOf('"', start), q2 = -1;
            // Installed Animation searches for quotes beyond the first separator, too.
            if (q1 >= 0) { q2 = source.IndexOf('"', q1 + 1); end = q2 < 0 ? -1 : source.IndexOfAny(Separators, q2); }
            if (end < 0) end = source.Length;
            if (end > start)
            {
                string token = source[start..end]; q1 -= start; q2 -= start;
                if (token.StartsWith("animation:", StringComparison.Ordinal))
                {
                    token = token[10..];
                    // Unity computes these offsets before removing the provider. Keep ordinary
                    // tokenization, but make provider + quoted property/name safe and useful.
                    if (q1 >= 0) q1 -= 10;
                    if (q2 >= 0) q2 -= 10;
                }
                int typeOffset = token.StartsWith("t=", StringComparison.OrdinalIgnoreCase) ? 2
                    : token.StartsWith("type=", StringComparison.OrdinalIgnoreCase) ? 5 : 0;
                int propertyOffset = token.StartsWith("p=", StringComparison.Ordinal) ? 2
                    : token.StartsWith("property=", StringComparison.Ordinal) ? 9 : 0;
                string value; TermKind kind;
                if (typeOffset != 0) { value = token[typeOffset..]; Components.Add(value); kind = TermKind.Type; }
                else
                {
                    value = q1 >= 0 && q2 > q1 && q2 < token.Length ? token[(q1 + 1)..q2] : token[propertyOffset..];
                    (propertyOffset == 0 ? Names : Properties).Add(value);
                    kind = propertyOffset == 0 ? TermKind.Name : TermKind.Property;
                }
                Terms.Add(new(kind, value, offsets[start], offsets[end] - offsets[start], q1 >= 0,
                    source.IndexOf('"', start) < 0 || q2 > q1));
                terms++;
            }
            start = end + 1;
        }
    }

    internal bool Matches(string objectName, string type, string property, string group, string niceName,
        string alias = "", string aliasGroup = "")
    {
        // Oversized input must fail closed, never broaden a destructive operation's scope.
        if (IsTruncated) return false;
        if (Components.Count > 0 && !ContainsEqual(Components, type)) return false;
        if (Properties.Count > 0 && !ContainsEqual(Properties, property) && !ContainsEqual(Properties, group)
            && (alias.Length == 0 || !ContainsEqual(Properties, alias))
            && (aliasGroup.Length == 0 || !ContainsEqual(Properties, aliasGroup))) return false;
        for (int i = 0; i < Names.Count; i++)
            if (!objectName.Contains(Names[i], StringComparison.OrdinalIgnoreCase)
                && !niceName.Contains(Names[i], StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    private static bool ContainsEqual(List<string> values, string candidate)
    {
        for (int i = 0; i < values.Count; i++) if (string.Equals(values[i], candidate, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    internal static string ShortType(string name) => name[(Math.Max(name.LastIndexOf('.'), name.LastIndexOf('+')) + 1)..];
    internal static string Group(string property) => property.Length >= 2 && property[^2] == '.' && "xyzwrgba".Contains(property[^1]) ? property[..^2] : property;
    internal static string Nicify(string name)
    {
        if (name.StartsWith("m_", StringComparison.Ordinal)) name = name[2..];
        var result = new StringBuilder(name.Length + 8);
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (c == '_') { result.Append(' '); continue; }
            if (i > 0 && char.IsUpper(c) && (char.IsLower(name[i - 1]) || char.IsDigit(name[i - 1])
                || (char.IsUpper(name[i - 1]) && i + 1 < name.Length && char.IsLower(name[i + 1])))) result.Append(' ');
            result.Append(i == 0 ? char.ToUpperInvariant(c) : c);
        }
        return result.ToString();
    }
}
