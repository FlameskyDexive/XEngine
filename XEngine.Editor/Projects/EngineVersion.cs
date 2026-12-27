// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Text;

namespace XEngine.Editor.Projects;

/// <summary>
/// Normalized XEngine semantic version with release-stage precedence matching XHub
/// (<c>a &lt; b &lt; rc &lt; f &lt; release</c> with numeric sequence ordering such as <c>a2 &lt; a10</c>).
/// Accepts canonical semver (<c>1.2.5-f1</c>), display (<c>V1.2.5f1</c>), and build-metadata forms.
/// </summary>
public sealed record EngineVersion : IComparable<EngineVersion?>
{
    public int Major { get; private init; }
    public int Minor { get; private init; }
    public int Patch { get; private init; }

    /// <summary>Normalized prerelease/stage token (e.g. "a1", "b2", "f1", "rc1"), or "" for bare release.</summary>
    public string Prerelease { get; private init; } = "";

    /// <summary>Original text supplied at parse time (e.g. "V1.2.5f1").</summary>
    public string Display { get; private init; } = "";

    public bool IsAlpha => IsNumberedStage('a');
    public bool IsBeta => IsNumberedStage('b');
    public bool IsFinal => IsNumberedStage('f');
    public bool IsRelease => Prerelease.Length == 0;
    public bool IsPreview => Prerelease.Length > 0 && !IsFinal;
    public string Channel => IsPreview ? "preview" : "stable";

    public string LifecycleStage =>
        IsAlpha ? "alpha" :
        IsBeta ? "beta" :
        IsFinal ? "final" :
        IsRelease ? "release" :
        "legacy-preview";

    public int LifecycleSequence =>
        (IsAlpha || IsBeta || IsFinal) && int.TryParse(Prerelease[1..], out int sequence) ? sequence : 0;

    public string Canonical =>
        Prerelease.Length > 0 ? $"{Major}.{Minor}.{Patch}-{Prerelease}" : $"{Major}.{Minor}.{Patch}";

    public override string ToString() => string.IsNullOrEmpty(Display) ? Canonical : Display;

    private bool IsNumberedStage(char stage) =>
        Prerelease.Length > 1 && Prerelease[0] == stage && int.TryParse(Prerelease[1..], out int sequence) && sequence > 0;

    public static EngineVersion Current =>
        TryParse(Core.EditorApplication.CanonicalEngineVersion, out var parsed)
            ? parsed
            : new EngineVersion { Major = 0, Minor = 0, Patch = 1, Display = "0.0.1" };

    public static EngineVersion Parse(string text)
    {
        if (TryParse(text, out var version))
            return version;
        throw new FormatException($"'{text}' is not a valid XEngine version.");
    }

    public static bool TryParse(string? text, out EngineVersion version)
    {
        version = null!;
        if (string.IsNullOrWhiteSpace(text)) return false;

        string input = text.Trim();
        if (input.Length >= 2 && (input[0] is 'v' or 'V') && char.IsAsciiDigit(input[1]))
            input = input[1..];

        int plus = input.IndexOf('+');
        if (plus >= 0) input = input[..plus];

        string corePart;
        string prerelease = "";
        int dash = input.IndexOf('-');
        if (dash >= 0)
        {
            corePart = input[..dash];
            prerelease = input[(dash + 1)..].Trim();
            if (prerelease.Length == 0) return false;
        }
        else
        {
            corePart = input;
        }

        string[] segments = corePart.Split('.');
        if (segments.Length is < 1 or > 3) return false;

        int major = 0, minor = 0, patch = 0;
        for (int i = 0; i < segments.Length; i++)
        {
            bool isLast = i == segments.Length - 1;
            if (!TryParseNumericSegment(segments[i].Trim(), isLast, out int number, out string? suffix))
                return false;

            switch (i)
            {
                case 0: major = number; break;
                case 1: minor = number; break;
                case 2: patch = number; break;
            }
            if (suffix != null)
                prerelease = suffix;
        }

        if (!TryNormalizePrerelease(prerelease, out string normalized))
            return false;

        version = new EngineVersion
        {
            Major = major,
            Minor = minor,
            Patch = patch,
            Prerelease = normalized,
            Display = text.Trim(),
        };
        return true;
    }

    private static bool TryParseNumericSegment(string segment, bool allowSuffix, out int number, out string? suffix)
    {
        number = 0;
        suffix = null;
        if (segment.Length == 0) return false;

        int i = 0;
        while (i < segment.Length && char.IsAsciiDigit(segment[i])) i++;
        if (i == 0) return false;
        if (!int.TryParse(segment[..i], out number)) return false;

        if (i == segment.Length) return true;
        if (!allowSuffix) return false;

        string rest = segment[i..];
        int j = 0;
        while (j < rest.Length && char.IsAsciiLetter(rest[j])) j++;
        if (j == 0) return false;
        while (j < rest.Length && char.IsAsciiDigit(rest[j])) j++;
        if (j != rest.Length) return false;

        suffix = rest;
        return true;
    }

    private static bool TryNormalizePrerelease(string prerelease, out string normalized)
    {
        if (prerelease.Length == 0)
        {
            normalized = "";
            return true;
        }

        string[] tokens = prerelease.Split('.');
        var mapped = new List<string>(tokens.Length);
        for (int i = 0; i < tokens.Length; i++)
        {
            string token = tokens[i].Trim().ToLowerInvariant();
            if (token.Length == 0)
            {
                normalized = "";
                return false;
            }
            mapped.Add(token switch
            {
                "alpha" => "a",
                "beta" => "b",
                _ => token,
            });
        }

        var builder = new StringBuilder();
        for (int i = 0; i < mapped.Count; i++)
        {
            if (i > 0) builder.Append('.');
            builder.Append(mapped[i]);
        }
        normalized = builder.ToString();
        return true;
    }

    public int CompareTo(EngineVersion? other)
    {
        if (other is null) return 1;
        int byCore = Major.CompareTo(other.Major);
        if (byCore != 0) return byCore;
        byCore = Minor.CompareTo(other.Minor);
        if (byCore != 0) return byCore;
        byCore = Patch.CompareTo(other.Patch);
        if (byCore != 0) return byCore;

        if (Prerelease.Length == 0 && other.Prerelease.Length == 0) return 0;
        if (Prerelease.Length == 0) return 1;
        if (other.Prerelease.Length == 0) return -1;

        string[] mine = Prerelease.Split('.');
        string[] theirs = other.Prerelease.Split('.');
        int count = Math.Max(mine.Length, theirs.Length);
        for (int i = 0; i < count; i++)
        {
            string a = i < mine.Length ? mine[i] : "";
            string b = i < theirs.Length ? theirs[i] : "";
            int byToken = ComparePrereleaseToken(a, b);
            if (byToken != 0) return byToken;
        }
        return 0;
    }

    public bool Equals(EngineVersion? other) => other is not null && CompareTo(other) == 0;

    public override int GetHashCode() => HashCode.Combine(Major, Minor, Patch, Prerelease);

    public static bool operator <(EngineVersion a, EngineVersion b) => a.CompareTo(b) < 0;
    public static bool operator >(EngineVersion a, EngineVersion b) => a.CompareTo(b) > 0;
    public static bool operator <=(EngineVersion a, EngineVersion b) => a.CompareTo(b) <= 0;
    public static bool operator >=(EngineVersion a, EngineVersion b) => a.CompareTo(b) >= 0;

    /// <summary>True when <paramref name="current"/> is strictly older than <paramref name="exported"/>.</summary>
    public static bool IsDowngrade(EngineVersion exported, EngineVersion current) =>
        current.CompareTo(exported) < 0;

    private static int ComparePrereleaseToken(string a, string b)
    {
        if (string.Equals(a, b, StringComparison.Ordinal)) return 0;
        bool aNumeric = IsNumeric(a);
        bool bNumeric = IsNumeric(b);
        if (aNumeric && bNumeric) return int.Parse(a).CompareTo(int.Parse(b));
        if (aNumeric) return -1;
        if (bNumeric) return 1;

        (char letterA, int numA) = SplitLetterToken(a);
        (char letterB, int numB) = SplitLetterToken(b);
        int byRank = PrereleaseRank(letterA).CompareTo(PrereleaseRank(letterB));
        if (byRank != 0) return byRank;
        if (letterA != letterB) return letterA.CompareTo(letterB);
        return numA.CompareTo(numB);
    }

    private static bool IsNumeric(string token)
    {
        if (token.Length == 0) return false;
        for (int i = 0; i < token.Length; i++)
            if (!char.IsAsciiDigit(token[i])) return false;
        return true;
    }

    private static (char Letter, int Number) SplitLetterToken(string token)
    {
        int i = 0;
        while (i < token.Length && char.IsAsciiLetter(token[i])) i++;
        int number = i < token.Length && int.TryParse(token[i..], out int n) ? n : 0;
        return (token.Length > 0 ? token[0] : '\0', number);
    }

    private static int PrereleaseRank(char letter) => letter switch
    {
        'a' => 1,
        'b' => 2,
        'c' or 'r' => 3,
        'f' => 4,
        _ => 5,
    };
}
