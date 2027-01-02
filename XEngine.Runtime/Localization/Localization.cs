// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Runtime.Resources;
using XEngine.Runtime.UI;
using XEngine.Scribe;

namespace XEngine.Runtime.I18n;

/// <summary>Policy applied when a requested localization entry is missing.</summary>
public enum MissingTranslationBehavior : byte
{
    ReturnFallback = 0,
    ReturnKey = 1,
    Throw = 2,
}

/// <summary>Diagnostic record emitted when a translation lookup misses the requested locale.</summary>
public readonly record struct MissingTranslationRecord(string Locale, string Table, string Key);

/// <summary>
/// Engine-level localization hub shared by gameplay scripts, <see cref="LocalizedText"/>, and UI frameworks.
/// Supports table/key/locale lookup, gettext <c>.po</c> import, named parameters, CLDR pluralization,
/// fallback chains, missing-key diagnostics, RTL direction detection, and per-locale font fallback lists.
/// </summary>
public static class Localization
{
    // tableName -> (locale -> StringTable)
    private static readonly Dictionary<string, Dictionary<string, StringTable>> s_tables = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, FontAsset?> s_localeFonts = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, FontAsset[]> s_localeFallbacks = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<MissingTranslationRecord> s_missingKeys = new();
    private static readonly HashSet<MissingTranslationRecord> s_missingSet = new();

    private static string s_currentLocale = "en";
    private static string s_fallbackLocale = "en";
    private static MissingTranslationBehavior s_missingBehavior = MissingTranslationBehavior.ReturnFallback;
    private static TextDirection s_directionOverride = TextDirection.Auto;

    /// <summary>Active BCP-47 locale tag (e.g. <c>en</c>, <c>zh-CN</c>, <c>ar</c>).</summary>
    public static string CurrentLocale => s_currentLocale;

    /// <summary>Default fallback locale consulted after region subtag fallback (e.g. <c>zh-TW</c> → <c>zh</c> → <c>en</c>).</summary>
    public static string FallbackLocale
    {
        get => s_fallbackLocale;
        set => s_fallbackLocale = string.IsNullOrWhiteSpace(value) ? "en" : value;
    }

    /// <summary>Behavior when an entry cannot be found in the active locale.</summary>
    public static MissingTranslationBehavior MissingKeyBehavior
    {
        get => s_missingBehavior;
        set => s_missingBehavior = value;
    }

    /// <summary>Explicit text direction override; <see cref="TextDirection.Auto"/> derives from <see cref="CurrentLocale"/>.</summary>
    public static TextDirection DirectionOverride
    {
        get => s_directionOverride;
        set => s_directionOverride = value;
    }

    /// <summary>True if the current locale (or direction override) renders right-to-left.</summary>
    public static bool IsCurrentRightToLeft => s_directionOverride switch
    {
        TextDirection.RightToLeft => true,
        TextDirection.LeftToRight => false,
        _ => BidiText.IsRtlLocale(s_currentLocale),
    };

    /// <summary>Fired whenever <see cref="SetLocale"/> switches languages. Args: <c>(oldLocale, newLocale)</c>.</summary>
    public static event Action<string, string>? LocaleChanged;

    /// <summary>Fired when a lookup misses in the requested locale. Args: <c>(locale, table, key)</c>.</summary>
    public static event Action<string, string, string>? MissingKey;

    /// <summary>Returns true if <paramref name="locale"/> is a right-to-left language tag.</summary>
    public static bool IsRtlLocale(string locale) => BidiText.IsRtlLocale(locale);

    /// <summary>Switches the active locale, applies its font fallback chain, and notifies listeners.</summary>
    public static void SetLocale(string locale)
    {
        if (string.IsNullOrWhiteSpace(locale))
            throw new ArgumentException("Locale cannot be empty.", nameof(locale));

        if (string.Equals(s_currentLocale, locale, StringComparison.OrdinalIgnoreCase))
            return;

        string old = s_currentLocale;
        s_currentLocale = locale;
        ApplyActiveLocaleFallbacks();
        LocaleChanged?.Invoke(old, locale);
    }

    // ───────────────────────── Tables & .po Import ─────────────────────────

    public static void RegisterTable(StringTable table)
    {
        ArgumentNullException.ThrowIfNull(table);
        if (!s_tables.TryGetValue(table.Name, out Dictionary<string, StringTable>? byLocale))
        {
            byLocale = new Dictionary<string, StringTable>(StringComparer.OrdinalIgnoreCase);
            s_tables[table.Name] = byLocale;
        }
        byLocale[table.Locale] = table;
    }

    public static StringTable GetOrCreateTable(string tableName, string locale)
    {
        if (!s_tables.TryGetValue(tableName, out Dictionary<string, StringTable>? byLocale))
        {
            byLocale = new Dictionary<string, StringTable>(StringComparer.OrdinalIgnoreCase);
            s_tables[tableName] = byLocale;
        }
        if (!byLocale.TryGetValue(locale, out StringTable? table))
        {
            table = new StringTable(tableName, locale);
            byLocale[locale] = table;
        }
        return table;
    }

    /// <summary>Parses a gettext <c>.po</c> file and registers every resulting table for <paramref name="locale"/>.</summary>
    public static IReadOnlyList<StringTable> LoadPo(string poText, string locale, string defaultTableName = "Default")
    {
        List<StringTable> parsed = PoStringTableParser.Parse(poText, locale, defaultTableName);
        for (int i = 0; i < parsed.Count; i++)
        {
            StringTable incoming = parsed[i];
            StringTable target = GetOrCreateTable(incoming.Name, locale);
            target.CopyFrom(incoming);
        }
        return parsed;
    }

    // ───────────────────────── Lookup & Formatting ─────────────────────────

    public static bool TryGet(string table, string key, out string value, string? locale = null)
        => TryResolveSingular(table, key, locale ?? s_currentLocale, out value, recordMissing: false);

    public static string Get(string table, string key, string? locale = null)
        => ResolveSingular(table, key, locale ?? s_currentLocale);

    public static string Get(string table, string key, object? args, string? locale = null)
    {
        string targetLocale = locale ?? s_currentLocale;
        string raw = ResolveSingular(table, key, targetLocale);
        return LocalizationFormatter.Format(raw, args, targetLocale);
    }

    public static string GetPlural(string table, string key, int count, object? args = null, string? locale = null)
    {
        string targetLocale = locale ?? s_currentLocale;
        string raw = ResolvePlural(table, key, count, targetLocale);
        Dictionary<string, object?> merged = LocalizationFormatter.MergeCountArg(count, args);
        return LocalizationFormatter.Format(raw, merged, targetLocale);
    }

    // ───────────────────────── Per-Locale Fonts & Fallbacks ─────────────────────────

    public static void SetLocaleFont(string locale, FontAsset? primaryFont)
    {
        if (string.IsNullOrWhiteSpace(locale)) return;
        s_localeFonts[locale] = primaryFont;
    }

    public static FontAsset? GetLocaleFont(string? locale = null)
    {
        string target = locale ?? s_currentLocale;
        if (s_localeFonts.TryGetValue(target, out FontAsset? exact) && exact != null)
            return exact;
        string lang = LocalizationFormatter.ExtractPrimaryLanguage(target);
        if (s_localeFonts.TryGetValue(lang, out FontAsset? baseFont) && baseFont != null)
            return baseFont;
        return null;
    }

    public static void SetLocaleFontFallbacks(string locale, IReadOnlyList<FontAsset> fallbacks)
    {
        if (string.IsNullOrWhiteSpace(locale)) return;
        if (fallbacks == null || fallbacks.Count == 0)
        {
            s_localeFallbacks.Remove(locale);
        }
        else
        {
            var copy = new FontAsset[fallbacks.Count];
            for (int i = 0; i < fallbacks.Count; i++)
                copy[i] = fallbacks[i];
            s_localeFallbacks[locale] = copy;
        }

        if (string.Equals(locale, s_currentLocale, StringComparison.OrdinalIgnoreCase)
            || string.Equals(locale, LocalizationFormatter.ExtractPrimaryLanguage(s_currentLocale), StringComparison.OrdinalIgnoreCase))
            ApplyActiveLocaleFallbacks();
    }

    public static IReadOnlyList<FontAsset> GetLocaleFontFallbacks(string? locale = null)
    {
        string target = locale ?? s_currentLocale;
        if (s_localeFallbacks.TryGetValue(target, out FontAsset[]? exact))
            return exact;
        string lang = LocalizationFormatter.ExtractPrimaryLanguage(target);
        if (s_localeFallbacks.TryGetValue(lang, out FontAsset[]? baseChain))
            return baseChain;
        return Array.Empty<FontAsset>();
    }

    /// <summary>Applies the active locale's fallback font chain to <see cref="UIFontSystem"/> (if initialized/graphics ready).</summary>
    public static void ApplyActiveLocaleFallbacks()
    {
        if (Application.IsHeadless || Graphics.Device == null)
            return;
        UIFontSystem.ApplyLocaleFallbackFonts(GetLocaleFontFallbacks(s_currentLocale));
    }

    // ───────────────────────── Missing-Key Diagnostics ─────────────────────────

    public static IReadOnlyList<MissingTranslationRecord> GetMissingKeys()
        => s_missingKeys.ToArray();

    public static void ClearMissingKeys()
    {
        s_missingKeys.Clear();
        s_missingSet.Clear();
    }

    [OnAssemblyUnload]
    public static void ResetForTests()
    {
        s_tables.Clear();
        s_localeFonts.Clear();
        s_localeFallbacks.Clear();
        s_missingKeys.Clear();
        s_missingSet.Clear();
        s_currentLocale = "en";
        s_fallbackLocale = "en";
        s_missingBehavior = MissingTranslationBehavior.ReturnFallback;
        s_directionOverride = TextDirection.Auto;
        LocaleChanged = null;
        MissingKey = null;
    }

    // ───────────────────────── Resolution Helpers ─────────────────────────

    private static string ResolveSingular(string table, string key, string locale)
    {
        if (TryResolveSingular(table, key, locale, out string value, recordMissing: true))
            return value;

        if (s_missingBehavior == MissingTranslationBehavior.Throw)
            throw new KeyNotFoundException($"Missing localization entry: table='{table}', key='{key}', locale='{locale}'.");
        return key;
    }

    private static bool TryResolveSingular(string table, string key, string locale, out string value, bool recordMissing)
    {
        value = key;
        if (!s_tables.TryGetValue(table, out Dictionary<string, StringTable>? byLocale))
        {
            if (recordMissing) RecordMissing(locale, table, key);
            return false;
        }

        // Exact locale
        if (byLocale.TryGetValue(locale, out StringTable? exact) && exact.TryGet(key, out string exactVal))
        {
            value = exactVal;
            return true;
        }

        if (s_missingBehavior == MissingTranslationBehavior.ReturnFallback)
        {
            // Language subtag (e.g. zh-TW -> zh)
            string lang = LocalizationFormatter.ExtractPrimaryLanguage(locale);
            if (!string.Equals(lang, locale, StringComparison.OrdinalIgnoreCase)
                && byLocale.TryGetValue(lang, out StringTable? baseTable)
                && baseTable.TryGet(key, out string baseVal))
            {
                if (recordMissing) RecordMissing(locale, table, key);
                value = baseVal;
                return true;
            }

            // Global fallback locale (e.g. en)
            if (!string.Equals(s_fallbackLocale, locale, StringComparison.OrdinalIgnoreCase)
                && byLocale.TryGetValue(s_fallbackLocale, out StringTable? fbTable)
                && fbTable.TryGet(key, out string fbVal))
            {
                if (recordMissing) RecordMissing(locale, table, key);
                value = fbVal;
                return true;
            }
        }

        if (recordMissing) RecordMissing(locale, table, key);
        return false;
    }

    private static string ResolvePlural(string table, string key, int count, string locale)
    {
        if (s_tables.TryGetValue(table, out Dictionary<string, StringTable>? byLocale))
        {
            string cat = LocalizationFormatter.GetPluralCategoryName(locale, count);
            if (byLocale.TryGetValue(locale, out StringTable? exact) && exact.TryGetPlural(key, cat, out string exactVal))
                return exactVal;

            if (s_missingBehavior == MissingTranslationBehavior.ReturnFallback)
            {
                string lang = LocalizationFormatter.ExtractPrimaryLanguage(locale);
                if (!string.Equals(lang, locale, StringComparison.OrdinalIgnoreCase)
                    && byLocale.TryGetValue(lang, out StringTable? baseTable)
                    && baseTable.TryGetPlural(key, LocalizationFormatter.GetPluralCategoryName(lang, count), out string baseVal))
                {
                    RecordMissing(locale, table, key + "." + cat);
                    return baseVal;
                }

                if (!string.Equals(s_fallbackLocale, locale, StringComparison.OrdinalIgnoreCase)
                    && byLocale.TryGetValue(s_fallbackLocale, out StringTable? fbTable)
                    && fbTable.TryGetPlural(key, LocalizationFormatter.GetPluralCategoryName(s_fallbackLocale, count), out string fbVal))
                {
                    RecordMissing(locale, table, key + "." + cat);
                    return fbVal;
                }
            }
        }

        RecordMissing(locale, table, key);
        if (s_missingBehavior == MissingTranslationBehavior.Throw)
            throw new KeyNotFoundException($"Missing plural localization entry: table='{table}', key='{key}', count={count}, locale='{locale}'.");
        return key;
    }

    private static void RecordMissing(string locale, string table, string key)
    {
        var rec = new MissingTranslationRecord(locale, table, key);
        if (s_missingSet.Add(rec))
            s_missingKeys.Add(rec);
        MissingKey?.Invoke(locale, table, key);
    }
}
