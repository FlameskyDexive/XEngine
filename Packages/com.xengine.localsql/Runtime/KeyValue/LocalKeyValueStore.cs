// This file is part of the XEngine Game Engine (com.xengine.localsql package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace XEngine.LocalSql;

/// <summary>
/// Typed key-value store layered on top of <see cref="LocalDatabase"/>.
/// Automatically inherits whole-database encryption, WAL durability, and transactions.
/// </summary>
public sealed class LocalKeyValueStore
{
    private const string TableSql =
        "CREATE TABLE IF NOT EXISTS _xengine_kv (" +
        "ns TEXT NOT NULL, " +
        "key TEXT NOT NULL, " +
        "type INTEGER NOT NULL, " +
        "val_int INTEGER, " +
        "val_real REAL, " +
        "val_text TEXT, " +
        "val_blob BLOB, " +
        "expires_utc INTEGER, " +
        "updated_utc INTEGER NOT NULL, " +
        "PRIMARY KEY (ns, key));";

    private enum ValueType : int
    {
        Int64 = 1,
        Double = 2,
        Bool = 3,
        String = 4,
        Bytes = 5,
        Json = 6,
    }

    private readonly LocalDatabase _db;
    private readonly string _defaultNamespace;
    private readonly Func<DateTimeOffset> _utcNow;

    public LocalKeyValueStore(
        LocalDatabase database,
        string defaultNamespace = "default",
        Func<DateTimeOffset>? utcNowProvider = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        _db = database;
        _defaultNamespace = string.IsNullOrWhiteSpace(defaultNamespace) ? "default" : defaultNamespace;
        _utcNow = utcNowProvider ?? (() => DateTimeOffset.UtcNow);
        _db.Execute(TableSql);
    }

    public void SetInt(string key, int value, string? ns = null, TimeSpan? ttl = null)
        => SetInt64(key, value, ns, ttl);

    public int GetInt(string key, int defaultValue = 0, string? ns = null)
        => (int)GetInt64(key, defaultValue, ns);

    public void SetInt64(string key, long value, string? ns = null, TimeSpan? ttl = null)
        => Upsert(ns, key, ValueType.Int64, value, null, null, null, ttl);

    public long GetInt64(string key, long defaultValue = 0, string? ns = null)
    {
        SqlRow? row = ReadValidRow(ns, key);
        if (row == null || (ValueType)row[0].AsInt32() != ValueType.Int64)
            return defaultValue;
        return row[1].AsInt64(defaultValue);
    }

    public void SetFloat(string key, float value, string? ns = null, TimeSpan? ttl = null)
        => SetDouble(key, value, ns, ttl);

    public float GetFloat(string key, float defaultValue = 0f, string? ns = null)
        => (float)GetDouble(key, defaultValue, ns);

    public void SetDouble(string key, double value, string? ns = null, TimeSpan? ttl = null)
        => Upsert(ns, key, ValueType.Double, null, value, null, null, ttl);

    public double GetDouble(string key, double defaultValue = 0d, string? ns = null)
    {
        SqlRow? row = ReadValidRow(ns, key);
        if (row == null || (ValueType)row[0].AsInt32() != ValueType.Double)
            return defaultValue;
        return row[2].AsDouble(defaultValue);
    }

    public void SetBool(string key, bool value, string? ns = null, TimeSpan? ttl = null)
        => Upsert(ns, key, ValueType.Bool, value ? 1L : 0L, null, null, null, ttl);

    public bool GetBool(string key, bool defaultValue = false, string? ns = null)
    {
        SqlRow? row = ReadValidRow(ns, key);
        if (row == null || (ValueType)row[0].AsInt32() != ValueType.Bool)
            return defaultValue;
        return row[1].AsInt64() != 0;
    }

    public void SetString(string key, string value, string? ns = null, TimeSpan? ttl = null)
        => Upsert(ns, key, ValueType.String, null, null, value ?? string.Empty, null, ttl);

    public string GetString(string key, string defaultValue = "", string? ns = null)
    {
        SqlRow? row = ReadValidRow(ns, key);
        if (row == null || (ValueType)row[0].AsInt32() != ValueType.String)
            return defaultValue;
        return row[3].AsString(defaultValue);
    }

    public void SetBytes(string key, ReadOnlySpan<byte> value, string? ns = null, TimeSpan? ttl = null)
        => Upsert(ns, key, ValueType.Bytes, null, null, null, value.ToArray(), ttl);

    public byte[]? GetBytes(string key, string? ns = null)
    {
        SqlRow? row = ReadValidRow(ns, key);
        if (row == null || (ValueType)row[0].AsInt32() != ValueType.Bytes)
            return null;
        return row[4].AsBytes();
    }

    public void SetJson<T>(string key, T value, JsonTypeInfo<T> jsonTypeInfo, string? ns = null, TimeSpan? ttl = null)
    {
        ArgumentNullException.ThrowIfNull(jsonTypeInfo);
        string json = JsonSerializer.Serialize(value, jsonTypeInfo);
        Upsert(ns, key, ValueType.Json, null, null, json, null, ttl);
    }

    public T? GetJson<T>(string key, JsonTypeInfo<T> jsonTypeInfo, string? ns = null)
    {
        ArgumentNullException.ThrowIfNull(jsonTypeInfo);
        SqlRow? row = ReadValidRow(ns, key);
        if (row == null || (ValueType)row[0].AsInt32() != ValueType.Json)
            return default;
        string json = row[3].AsString();
        return string.IsNullOrEmpty(json) ? default : JsonSerializer.Deserialize(json, jsonTypeInfo);
    }

    public bool HasKey(string key, string? ns = null) => ReadValidRow(ns, key) != null;

    public void DeleteKey(string key, string? ns = null)
    {
        ArgumentNullException.ThrowIfNull(key);
        _db.Execute("DELETE FROM _xengine_kv WHERE ns = ? AND key = ?;", ResolveNs(ns), key);
    }

    public void ClearNamespace(string? ns = null)
        => _db.Execute("DELETE FROM _xengine_kv WHERE ns = ?;", ResolveNs(ns));

    public int PurgeExpired()
    {
        long nowTicks = _utcNow().UtcTicks;
        return _db.Execute("DELETE FROM _xengine_kv WHERE expires_utc IS NOT NULL AND expires_utc <= ?;", nowTicks).AffectedRows;
    }

    private void Upsert(
        string? ns,
        string key,
        ValueType type,
        long? intVal,
        double? realVal,
        string? textVal,
        byte[]? blobVal,
        TimeSpan? ttl)
    {
        ArgumentNullException.ThrowIfNull(key);
        long nowTicks = _utcNow().UtcTicks;
        long? expiresTicks = ttl.HasValue ? nowTicks + ttl.Value.Ticks : null;

        _db.Execute(
            "INSERT OR REPLACE INTO _xengine_kv (ns, key, type, val_int, val_real, val_text, val_blob, expires_utc, updated_utc) " +
            "VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?);",
            ResolveNs(ns), key, (int)type, intVal, realVal, textVal, blobVal, expiresTicks, nowTicks);
    }

    private SqlRow? ReadValidRow(string? ns, string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        string resolvedNs = ResolveNs(ns);
        SqlResultTable table = _db.QueryTable(
            "SELECT type, val_int, val_real, val_text, val_blob, expires_utc FROM _xengine_kv WHERE ns = ? AND key = ?;",
            resolvedNs, key);
        if (table.RowCount == 0)
            return null;

        SqlRow row = table.Rows[0];
        if (!row[5].IsNull && row[5].AsInt64() <= _utcNow().UtcTicks)
        {
            _db.Execute("DELETE FROM _xengine_kv WHERE ns = ? AND key = ?;", resolvedNs, key);
            return null;
        }
        return row;
    }

    private string ResolveNs(string? ns) => string.IsNullOrWhiteSpace(ns) ? _defaultNamespace : ns;
}
