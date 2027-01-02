// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;

namespace XEngine.Runtime.I18n;

/// <summary>CLDR plural categories used for locale-aware plural string selection.</summary>
public enum PluralCategory : byte
{
    Zero = 0,
    One = 1,
    Two = 2,
    Few = 3,
    Many = 4,
    Other = 5,
}

/// <summary>
/// Named parameter interpolation (supports both <c>{name}</c> and <c>{{name}}</c> placeholders)
/// and CLDR plural category selection. Zero LINQ allocations.
/// </summary>
public static class LocalizationFormatter
{
    /// <summary>Resolves the CLDR plural category key name (lowercase: zero, one, two, few, many, other).</summary>
    public static string GetPluralCategoryName(string locale, int count)
        => GetPluralCategory(locale, count) switch
        {
            PluralCategory.Zero => "zero",
            PluralCategory.One => "one",
            PluralCategory.Two => "two",
            PluralCategory.Few => "few",
            PluralCategory.Many => "many",
            _ => "other",
        };

    /// <summary>Resolves the CLDR plural category for <paramref name="count"/> in <paramref name="locale"/>.</summary>
    public static PluralCategory GetPluralCategory(string locale, int count)
    {
        int n = Math.Abs(count);
        string lang = ExtractPrimaryLanguage(locale);

        // East Asian / invariant plural-less languages
        if (lang is "zh" or "ja" or "ko" or "vi" or "th" or "id" or "ms")
            return PluralCategory.Other;

        // Arabic (full 6-category CLDR integer rule)
        if (lang == "ar")
        {
            if (n == 0) return PluralCategory.Zero;
            if (n == 1) return PluralCategory.One;
            if (n == 2) return PluralCategory.Two;
            int mod100 = n % 100;
            if (mod100 is >= 3 and <= 10) return PluralCategory.Few;
            if (mod100 is >= 11 and <= 99) return PluralCategory.Many;
            return PluralCategory.Other;
        }

        // Russian / Ukrainian (East Slavic)
        if (lang is "ru" or "uk")
        {
            int mod10 = n % 10;
            int mod100 = n % 100;
            if (mod10 == 1 && mod100 != 11) return PluralCategory.One;
            if (mod10 is >= 2 and <= 4 && mod100 is < 12 or > 14) return PluralCategory.Few;
            return PluralCategory.Many;
        }

        // Polish
        if (lang == "pl")
        {
            if (n == 1) return PluralCategory.One;
            int mod10 = n % 10;
            int mod100 = n % 100;
            if (mod10 is >= 2 and <= 4 && mod100 is < 12 or > 14) return PluralCategory.Few;
            return PluralCategory.Many;
        }

        // French (0 and 1 share singular in CLDR)
        if (lang == "fr")
            return n is 0 or 1 ? PluralCategory.One : PluralCategory.Other;

        // Default Germanic / Romance (en, de, es, it, pt, nl, tr, ...)
        return n == 1 ? PluralCategory.One : PluralCategory.Other;
    }

    /// <summary>
    /// Maps gettext <c>msgstr[index]</c> slots to CLDR plural category keys for the specified locale.
    /// </summary>
    public static string[] GetGettextPluralCategories(string locale)
    {
        string lang = ExtractPrimaryLanguage(locale);
        return lang switch
        {
            "zh" or "ja" or "ko" or "vi" or "th" or "id" or "ms" => ["other"],
            "ar" => ["zero", "one", "two", "few", "many", "other"],
            "ru" or "uk" or "pl" => ["one", "few", "many", "other"],
            _ => ["one", "other"],
        };
    }

    /// <summary>
    /// Formats <paramref name="template"/> replacing <c>{name}</c> and <c>{{name}}</c> tokens from
    /// either a dictionary or public properties of <paramref name="args"/>. Unmatched placeholders stay intact.
    /// </summary>
    public static string Format(string template, object? args, string? locale = null)
    {
        if (string.IsNullOrEmpty(template) || args == null || template.IndexOf('{') < 0)
            return template;

        if (args is IReadOnlyDictionary<string, object?> roDict)
            return FormatDictionary(template, roDict, locale);

        if (args is Dictionary<string, string> strDict)
            return FormatStringDictionary(template, strDict);

        return FormatDictionary(template, ExtractProperties(args), locale);
    }

    public static string Format(string template, IReadOnlyDictionary<string, object?> args, string? locale = null)
    {
        if (string.IsNullOrEmpty(template) || args.Count == 0 || template.IndexOf('{') < 0)
            return template;
        return FormatDictionary(template, args, locale);
    }

    internal static Dictionary<string, object?> MergeCountArg(int count, object? args)
    {
        Dictionary<string, object?> merged;
        if (args == null)
        {
            merged = new Dictionary<string, object?>(1, StringComparer.Ordinal);
        }
        else if (args is IReadOnlyDictionary<string, object?> roDict)
        {
            merged = new Dictionary<string, object?>(roDict.Count + 1, StringComparer.Ordinal);
            foreach (KeyValuePair<string, object?> kv in roDict)
                merged[kv.Key] = kv.Value;
        }
        else if (args is Dictionary<string, string> strDict)
        {
            merged = new Dictionary<string, object?>(strDict.Count + 1, StringComparer.Ordinal);
            foreach (KeyValuePair<string, string> kv in strDict)
                merged[kv.Key] = kv.Value;
        }
        else
        {
            merged = ExtractProperties(args);
        }

        merged["count"] = count;
        return merged;
    }

    internal static string ExtractPrimaryLanguage(string? locale)
    {
        if (string.IsNullOrEmpty(locale)) return "en";
        int sep = locale.IndexOfAny(['-', '_']);
        string lang = sep > 0 ? locale.Substring(0, sep) : locale;
        return lang.ToLowerInvariant();
    }

    private static string FormatDictionary(
        string template,
        IReadOnlyDictionary<string, object?> values,
        string? locale)
    {
        CultureInfo culture = ResolveCulture(locale);
        var sb = new StringBuilder(template.Length + 16);
        int i = 0;
        int len = template.Length;

        while (i < len)
        {
            char ch = template[i];
            if (ch == '{')
            {
                bool isDouble = i + 1 < len && template[i + 1] == '{';
                int nameStart = isDouble ? i + 2 : i + 1;
                int close = template.IndexOf('}', nameStart);
                if (close > nameStart)
                {
                    bool doubleClose = isDouble && close + 1 < len && template[close + 1] == '}';
                    if (!isDouble || doubleClose)
                    {
                        string token = template.Substring(nameStart, close - nameStart);
                        int colon = token.IndexOf(':');
                        string key = colon >= 0 ? token.Substring(0, colon).Trim() : token.Trim();
                        string? fmt = colon >= 0 ? token.Substring(colon + 1) : null;

                        if (values.TryGetValue(key, out object? val))
                        {
                            if (val is IFormattable formattable && !string.IsNullOrEmpty(fmt))
                                sb.Append(formattable.ToString(fmt, culture));
                            else if (val is IFormattable plainFormattable)
                                sb.Append(plainFormattable.ToString(null, culture));
                            else if (val != null)
                                sb.Append(val);
                        }
                        else
                        {
                            sb.Append(template, i, (doubleClose ? close + 2 : close + 1) - i);
                        }

                        i = doubleClose ? close + 2 : close + 1;
                        continue;
                    }
                }
            }

            sb.Append(ch);
            i++;
        }

        return sb.ToString();
    }

    private static string FormatStringDictionary(string template, Dictionary<string, string> values)
    {
        var converted = new Dictionary<string, object?>(values.Count, StringComparer.Ordinal);
        foreach (KeyValuePair<string, string> kv in values)
            converted[kv.Key] = kv.Value;
        return FormatDictionary(template, converted, locale: null);
    }

    private static Dictionary<string, object?> ExtractProperties(object args)
    {
        PropertyInfo[] props = args.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance);
        var dict = new Dictionary<string, object?>(props.Length + 1, StringComparer.Ordinal);
        for (int i = 0; i < props.Length; i++)
        {
            PropertyInfo p = props[i];
            if (p.GetIndexParameters().Length != 0) continue;
            dict[p.Name] = p.GetValue(args);
        }
        return dict;
    }

    private static CultureInfo ResolveCulture(string? locale)
    {
        if (string.IsNullOrWhiteSpace(locale))
            return CultureInfo.InvariantCulture;
        try { return CultureInfo.GetCultureInfo(locale); }
        catch { return CultureInfo.InvariantCulture; }
    }
}
