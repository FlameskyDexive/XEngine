// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Text;

namespace XEngine.Runtime.I18n;

/// <summary>A single named string table for one locale (supporting singular entries and CLDR plural variants).</summary>
public sealed class StringTable
{
    private readonly Dictionary<string, string> _entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, string>> _plurals = new(StringComparer.Ordinal);

    public string Name { get; }
    public string Locale { get; }
    public int EntryCount => _entries.Count;
    public int PluralEntryCount => _plurals.Count;

    public StringTable(string name, string locale)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("String table name cannot be empty.", nameof(name));
        if (string.IsNullOrWhiteSpace(locale))
            throw new ArgumentException("Locale cannot be empty.", nameof(locale));
        Name = name;
        Locale = locale;
    }

    public void Set(string key, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        _entries[key] = value ?? string.Empty;
    }

    public bool TryGet(string key, out string value)
    {
        if (_entries.TryGetValue(key, out string? found))
        {
            value = found;
            return true;
        }
        value = string.Empty;
        return false;
    }

    public void SetPlural(string key, string category, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentException.ThrowIfNullOrEmpty(category);
        if (!_plurals.TryGetValue(key, out Dictionary<string, string>? forms))
        {
            forms = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            _plurals[key] = forms;
        }
        forms[category] = value ?? string.Empty;
    }

    public bool TryGetPlural(string key, string category, out string value)
    {
        if (_plurals.TryGetValue(key, out Dictionary<string, string>? forms))
        {
            if (forms.TryGetValue(category, out string? exact))
            {
                value = exact;
                return true;
            }
            if (forms.TryGetValue("other", out string? other))
            {
                value = other;
                return true;
            }
        }

        // Also support Rosetta-style dotted keys ("key.one", "key.other") stored in flat entries.
        if (_entries.TryGetValue(key + "." + category, out string? dotted))
        {
            value = dotted;
            return true;
        }
        if (_entries.TryGetValue(key + ".other", out string? dottedOther))
        {
            value = dottedOther;
            return true;
        }

        value = string.Empty;
        return false;
    }

    internal void CopyFrom(StringTable source)
    {
        foreach (KeyValuePair<string, string> kv in source._entries)
            _entries[kv.Key] = kv.Value;
        foreach (KeyValuePair<string, Dictionary<string, string>> pk in source._plurals)
        {
            foreach (KeyValuePair<string, string> form in pk.Value)
                SetPlural(pk.Key, form.Key, form.Value);
        }
    }

    /// <summary>Exports flat entries (including dotted plural forms) for interop with Rosetta or XUI catalogs.</summary>
    public Dictionary<string, string> ExportFlatDictionary()
    {
        var result = new Dictionary<string, string>(_entries.Count, StringComparer.Ordinal);
        foreach (KeyValuePair<string, string> kv in _entries)
            result[kv.Key] = kv.Value;
        foreach (KeyValuePair<string, Dictionary<string, string>> pk in _plurals)
        {
            foreach (KeyValuePair<string, string> form in pk.Value)
                result[pk.Key + "." + form.Key] = form.Value;
        }
        return result;
    }
}

/// <summary>
/// Parses standard gettext <c>.po</c> content into <see cref="StringTable"/> instances.
/// Mapping convention (compatible with XUI <c>PoCatalog</c>):
/// <list type="bullet">
/// <item><c>msgctxt</c> maps to the table name (supports <c>TableName</c> or <c>TableName:SubContext</c>; empty uses <c>defaultTableName</c>).</item>
/// <item><c>msgid</c> maps to the entry key; <c>msgstr</c> maps to the localized text (empty falls back to missing-key resolution).</item>
/// <item><c>msgid_plural</c> + <c>msgstr[n]</c> map to CLDR plural categories per <paramref name="locale"/>.</item>
/// <item>Obsolete entries (<c>#~</c>) are skipped.</item>
/// </list>
/// </summary>
public static class PoStringTableParser
{
    public static List<StringTable> Parse(string poText, string locale, string defaultTableName = "Default")
    {
        var tables = new Dictionary<string, StringTable>(StringComparer.Ordinal);
        StringTable GetOrCreate(string name)
        {
            if (!tables.TryGetValue(name, out StringTable? table))
            {
                table = new StringTable(name, locale);
                tables[name] = table;
            }
            return table;
        }

        string[] pluralCategories = LocalizationFormatter.GetGettextPluralCategories(locale);
        string[] lines = (poText ?? string.Empty).Replace("\r\n", "\n").Split('\n');

        string? context = null;
        string? msgid = null;
        string? msgidPlural = null;
        string? msgstr = null;
        Dictionary<int, string>? msgstrPlurals = null;
        bool obsolete = false;
        char section = '\0'; // 'c' context, 'i' msgid, 'p' msgid_plural, 's' msgstr, 'n' msgstr[n]
        int pluralIndex = -1;

        void Commit()
        {
            if (obsolete || msgid == null || msgid.Length == 0)
            {
                Reset();
                return;
            }

            (string tableName, string key) = ResolveTableAndKey(context, msgid, defaultTableName);
            if (msgidPlural != null && msgstrPlurals != null && msgstrPlurals.Count > 0)
            {
                StringTable table = GetOrCreate(tableName);
                foreach (KeyValuePair<int, string> kv in msgstrPlurals)
                {
                    if (string.IsNullOrEmpty(kv.Value)) continue;
                    string cat = kv.Key >= 0 && kv.Key < pluralCategories.Length
                        ? pluralCategories[kv.Key]
                        : "other";
                    table.SetPlural(key, cat, kv.Value);
                }
            }
            else if (!string.IsNullOrEmpty(msgstr))
            {
                GetOrCreate(tableName).Set(key, msgstr);
            }

            Reset();
        }

        void Reset()
        {
            context = null;
            msgid = null;
            msgidPlural = null;
            msgstr = null;
            msgstrPlurals = null;
            obsolete = false;
            section = '\0';
            pluralIndex = -1;
        }

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length == 0)
            {
                Commit();
                continue;
            }

            if (line.StartsWith("#~", StringComparison.Ordinal))
            {
                obsolete = true;
                continue;
            }
            if (line[0] == '#')
                continue;

            if (line.StartsWith("msgctxt ", StringComparison.Ordinal))
            {
                if (msgid != null) Commit();
                context = UnquotePo(line.Substring(8));
                section = 'c';
            }
            else if (line.StartsWith("msgid_plural ", StringComparison.Ordinal))
            {
                msgidPlural = UnquotePo(line.Substring(13));
                section = 'p';
            }
            else if (line.StartsWith("msgid ", StringComparison.Ordinal))
            {
                if (msgid != null) Commit();
                msgid = UnquotePo(line.Substring(6));
                section = 'i';
            }
            else if (line.StartsWith("msgstr[", StringComparison.Ordinal))
            {
                int close = line.IndexOf(']');
                if (close > 7 && int.TryParse(line.Substring(7, close - 7), out int idx))
                {
                    pluralIndex = idx;
                    msgstrPlurals ??= new Dictionary<int, string>();
                    int q = line.IndexOf('"', close + 1);
                    msgstrPlurals[idx] = q >= 0 ? UnquotePo(line.Substring(q)) : string.Empty;
                    section = 'n';
                }
            }
            else if (line.StartsWith("msgstr ", StringComparison.Ordinal))
            {
                msgstr = UnquotePo(line.Substring(7));
                section = 's';
            }
            else if (line[0] == '"')
            {
                string extra = UnquotePo(line);
                switch (section)
                {
                    case 'c': context = (context ?? string.Empty) + extra; break;
                    case 'i': msgid = (msgid ?? string.Empty) + extra; break;
                    case 'p': msgidPlural = (msgidPlural ?? string.Empty) + extra; break;
                    case 's': msgstr = (msgstr ?? string.Empty) + extra; break;
                    case 'n':
                        if (msgstrPlurals != null && pluralIndex >= 0)
                            msgstrPlurals[pluralIndex] = (msgstrPlurals.TryGetValue(pluralIndex, out string? cur) ? cur : string.Empty) + extra;
                        break;
                }
            }
        }

        Commit();

        var list = new List<StringTable>(tables.Count);
        foreach (StringTable t in tables.Values)
            list.Add(t);
        return list;
    }

    private static (string TableName, string Key) ResolveTableAndKey(string? context, string msgid, string defaultTableName)
    {
        if (string.IsNullOrWhiteSpace(context))
            return (defaultTableName, msgid);

        int colon = context.IndexOf(':');
        if (colon > 0 && colon + 1 < context.Length)
            return (context.Substring(0, colon), context.Substring(colon + 1) + ":" + msgid);

        return (context, msgid);
    }

    private static string UnquotePo(string raw)
    {
        string s = raw.Trim();
        if (s.Length >= 2 && s[0] == '"' && s[^1] == '"')
            s = s.Substring(1, s.Length - 2);

        if (s.IndexOf('\\') < 0)
            return s;

        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char ch = s[i];
            if (ch == '\\' && i + 1 < s.Length)
            {
                char next = s[++i];
                sb.Append(next switch
                {
                    'n' => '\n',
                    'r' => '\r',
                    't' => '\t',
                    '"' => '"',
                    '\\' => '\\',
                    _ => next,
                });
            }
            else
            {
                sb.Append(ch);
            }
        }
        return sb.ToString();
    }
}
