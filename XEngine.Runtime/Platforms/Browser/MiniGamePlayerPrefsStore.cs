// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Globalization;

namespace XEngine.Runtime.Platforms.Browser;

/// <summary>
/// <see cref="IPlayerPrefsStore"/> implementation for WeChat and Douyin mini-games.
/// Persists typed keys through <see cref="MiniGameHostBridge"/> (<c>wx.setStorageSync</c> /
/// <c>tt.setStorageSync</c>) and mirrors small string entries into <see cref="MiniGameSettingsStore"/>.
/// </summary>
public sealed class MiniGamePlayerPrefsStore : IPlayerPrefsStore
{
    public const string StorageKeyPrefix = MiniGameSettingsStore.KeyPrefix + "prefs.";

    private enum ValueKind : byte
    {
        Int,
        Float,
        String,
    }

    private readonly record struct Entry(ValueKind Kind, int IntValue, float FloatValue, string StringValue);

    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly HashSet<string> _dirtyKeys = new(StringComparer.Ordinal);
    private readonly HashSet<string> _deletedKeys = new(StringComparer.Ordinal);
    private bool _cleared;

    public static MiniGamePlayerPrefsStore Shared { get; } = new();

    public static IDisposable Install() => PlayerPrefs.ConfigureStore(Shared);

    public void SetInt(string key, int value)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (_gate)
        {
            _entries[key] = new Entry(ValueKind.Int, value, 0f, string.Empty);
            _deletedKeys.Remove(key);
            _dirtyKeys.Add(key);
        }
    }

    public int GetInt(string key, int defaultValue)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (_gate)
        {
            return _entries.TryGetValue(key, out Entry entry) && entry.Kind == ValueKind.Int
                ? entry.IntValue
                : defaultValue;
        }
    }

    public void SetFloat(string key, float value)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (_gate)
        {
            _entries[key] = new Entry(ValueKind.Float, 0, value, string.Empty);
            _deletedKeys.Remove(key);
            _dirtyKeys.Add(key);
        }
    }

    public float GetFloat(string key, float defaultValue)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (_gate)
        {
            return _entries.TryGetValue(key, out Entry entry) && entry.Kind == ValueKind.Float
                ? entry.FloatValue
                : defaultValue;
        }
    }

    public void SetString(string key, string value)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (_gate)
        {
            _entries[key] = new Entry(ValueKind.String, 0, 0f, value ?? string.Empty);
            _deletedKeys.Remove(key);
            _dirtyKeys.Add(key);
        }
    }

    public string GetString(string key, string defaultValue)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (_gate)
        {
            return _entries.TryGetValue(key, out Entry entry) && entry.Kind == ValueKind.String
                ? entry.StringValue
                : defaultValue;
        }
    }

    public bool HasKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (_gate)
            return _entries.ContainsKey(key);
    }

    public void DeleteKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (_gate)
        {
            _entries.Remove(key);
            _dirtyKeys.Remove(key);
            _deletedKeys.Add(key);
        }
    }

    public void DeleteAll()
    {
        lock (_gate)
        {
            _entries.Clear();
            _dirtyKeys.Clear();
            _deletedKeys.Clear();
            _cleared = true;
        }
    }

    public void Save()
    {
        List<(string FullKey, string Encoded)> writes;
        List<string> deletes;
        bool cleared;

        lock (_gate)
        {
            cleared = _cleared;
            _cleared = false;
            writes = new List<(string, string)>(_dirtyKeys.Count);
            foreach (string key in _dirtyKeys)
            {
                if (_entries.TryGetValue(key, out Entry entry))
                    writes.Add((StorageKeyPrefix + key, Encode(entry)));
            }
            _dirtyKeys.Clear();

            deletes = new List<string>(_deletedKeys.Count);
            foreach (string key in _deletedKeys)
                deletes.Add(StorageKeyPrefix + key);
            _deletedKeys.Clear();
        }

        if (cleared)
            MiniGameHostBridge.DispatchCommand("storage.clear", StorageKeyPrefix);

        for (int i = 0; i < deletes.Count; i++)
            MiniGameHostBridge.DispatchCommand("storage.remove", deletes[i]);

        for (int i = 0; i < writes.Count; i++)
        {
            (string fullKey, string encoded) = writes[i];
            MiniGameSettingsStore.TrySet(fullKey, encoded);
            MiniGameHostBridge.DispatchCommand("storage.set", fullKey + "\n" + encoded);
        }
    }

    /// <summary>Hydrates a stored entry read from <c>wx.getStorageSync</c> / <c>tt.getStorageSync</c>.</summary>
    public bool HydrateFromStorage(string storageKey, string encodedValue)
    {
        if (string.IsNullOrEmpty(storageKey) || !storageKey.StartsWith(StorageKeyPrefix, StringComparison.Ordinal))
            return false;
        string key = storageKey[StorageKeyPrefix.Length..];
        if (!TryDecode(encodedValue, out Entry entry))
            return false;

        lock (_gate)
            _entries[key] = entry;
        return true;
    }

    /// <summary>
    /// Synchronously loads every persisted <see cref="PlayerPrefs"/> entry from mini-game local
    /// storage (<c>wx.getStorageInfoSync</c>/<c>wx.getStorageSync</c> or <c>tt.*</c>) before the
    /// initial scene starts so <c>PlayerPrefs.HasKey</c> and <c>Get*</c> observe existing saves.
    /// </summary>
    public int HydrateAllFromHost()
    {
        if (!MiniGameHostBridge.TryReadAllStorage(StorageKeyPrefix, out Dictionary<string, string>? stored) || stored == null)
            return 0;

        int hydrated = 0;
        foreach (KeyValuePair<string, string> kv in stored)
        {
            if (HydrateFromStorage(kv.Key, kv.Value))
                hydrated++;
        }

        Debug.Log("[MiniGame] Hydrated " + hydrated.ToString(CultureInfo.InvariantCulture) + " PlayerPrefs entries from local storage.");
        return hydrated;
    }

    public void ResetForTests()
    {
        lock (_gate)
        {
            _entries.Clear();
            _dirtyKeys.Clear();
            _deletedKeys.Clear();
            _cleared = false;
        }
    }

    private static string Encode(Entry entry) => entry.Kind switch
    {
        ValueKind.Int => "i:" + entry.IntValue.ToString(CultureInfo.InvariantCulture),
        ValueKind.Float => "f:" + entry.FloatValue.ToString("R", CultureInfo.InvariantCulture),
        _ => "s:" + entry.StringValue,
    };

    private static bool TryDecode(string? raw, out Entry entry)
    {
        entry = default;
        if (string.IsNullOrEmpty(raw) || raw.Length < 2 || raw[1] != ':')
            return false;

        string payload = raw[2..];
        switch (raw[0])
        {
            case 'i':
                if (int.TryParse(payload, NumberStyles.Integer, CultureInfo.InvariantCulture, out int iVal))
                {
                    entry = new Entry(ValueKind.Int, iVal, 0f, string.Empty);
                    return true;
                }
                return false;
            case 'f':
                if (float.TryParse(payload, NumberStyles.Float, CultureInfo.InvariantCulture, out float fVal))
                {
                    entry = new Entry(ValueKind.Float, 0, fVal, string.Empty);
                    return true;
                }
                return false;
            case 's':
                entry = new Entry(ValueKind.String, 0, 0f, payload);
                return true;
            default:
                return false;
        }
    }
}
