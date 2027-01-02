// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;

using XEngine.Runtime.Resources;

namespace XEngine.Runtime.ConfigTables;

/// <summary>Common contract implemented by generated strongly-typed configuration records.</summary>
public interface IConfigRecord<out TKey> where TKey : notnull
{
    TKey Id { get; }
}

/// <summary>
/// Read-only, O(1) indexed configuration table populated from exported JSON data.
/// Zero LINQ and reflection-free for NativeAOT, WASM, and mobile trimming compatibility.
/// </summary>
public sealed class ConfigTable<TKey, TRecord>
    where TKey : notnull
    where TRecord : class, IConfigRecord<TKey>
{
    private readonly TRecord[] _rows;
    private readonly Dictionary<TKey, TRecord> _byId;

    public string Name { get; }
    public int Count => _rows.Length;
    public IReadOnlyList<TRecord> All => _rows;

    public ConfigTable(string name, TRecord[] rows, IEqualityComparer<TKey>? comparer = null)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Table name cannot be empty.", nameof(name));
        ArgumentNullException.ThrowIfNull(rows);

        Name = name;
        _rows = rows;
        _byId = new Dictionary<TKey, TRecord>(rows.Length, comparer);
        for (int i = 0; i < rows.Length; i++)
        {
            TRecord row = rows[i];
            if (!_byId.TryAdd(row.Id, row))
                throw new InvalidOperationException($"[{name}] Duplicate primary key '{row.Id}'.");
        }
    }

    public bool ContainsKey(TKey id) => _byId.ContainsKey(id);

    public bool TryGet(TKey id, out TRecord record) => _byId.TryGetValue(id, out record!);

    public TRecord Get(TKey id)
    {
        if (_byId.TryGetValue(id, out TRecord? record))
            return record;
        throw new KeyNotFoundException($"[{Name}] Config record not found for key '{id}'.");
    }
}

/// <summary>
/// Reflection-free, NativeAOT-safe JSON helpers used by generated configuration loaders.
/// </summary>
public static class ConfigTableJson
{
    /// <summary>Reads UTF-8 JSON text from a <see cref="TextAsset"/> (stripping optional UTF-8 BOM).</summary>
    public static string ReadText(TextAsset? asset, string tableName)
    {
        if (asset == null)
            throw new ArgumentNullException(nameof(asset), $"[{tableName}] Missing TextAsset payload.");
        return asset.Text;
    }

    /// <summary>Reads UTF-8 JSON text from raw bytes (stripping optional UTF-8 BOM).</summary>
    public static string ReadText(byte[] bytes)
    {
        if (bytes == null || bytes.Length == 0)
            return string.Empty;
        int offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        return Encoding.UTF8.GetString(bytes, offset, bytes.Length - offset);
    }

    public static JsonDocument ParseDocument(string json, string tableName)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new FormatException($"[{tableName}] Config JSON payload is empty.");
        return JsonDocument.Parse(json);
    }

    public static int GetInt32(JsonElement obj, string field)
        => obj.GetProperty(field).GetInt32();

    public static long GetInt64(JsonElement obj, string field)
        => obj.GetProperty(field).GetInt64();

    public static float GetSingle(JsonElement obj, string field)
        => obj.GetProperty(field).GetSingle();

    public static double GetDouble(JsonElement obj, string field)
        => obj.GetProperty(field).GetDouble();

    public static bool GetBoolean(JsonElement obj, string field)
        => obj.GetProperty(field).GetBoolean();

    public static string GetString(JsonElement obj, string field)
        => obj.GetProperty(field).GetString() ?? string.Empty;

    public static int[] GetInt32Array(JsonElement obj, string field)
    {
        JsonElement arr = obj.GetProperty(field);
        int len = arr.GetArrayLength();
        if (len == 0) return Array.Empty<int>();
        var result = new int[len];
        int i = 0;
        foreach (JsonElement item in arr.EnumerateArray())
            result[i++] = item.GetInt32();
        return result;
    }

    public static long[] GetInt64Array(JsonElement obj, string field)
    {
        JsonElement arr = obj.GetProperty(field);
        int len = arr.GetArrayLength();
        if (len == 0) return Array.Empty<long>();
        var result = new long[len];
        int i = 0;
        foreach (JsonElement item in arr.EnumerateArray())
            result[i++] = item.GetInt64();
        return result;
    }

    public static float[] GetSingleArray(JsonElement obj, string field)
    {
        JsonElement arr = obj.GetProperty(field);
        int len = arr.GetArrayLength();
        if (len == 0) return Array.Empty<float>();
        var result = new float[len];
        int i = 0;
        foreach (JsonElement item in arr.EnumerateArray())
            result[i++] = item.GetSingle();
        return result;
    }

    public static double[] GetDoubleArray(JsonElement obj, string field)
    {
        JsonElement arr = obj.GetProperty(field);
        int len = arr.GetArrayLength();
        if (len == 0) return Array.Empty<double>();
        var result = new double[len];
        int i = 0;
        foreach (JsonElement item in arr.EnumerateArray())
            result[i++] = item.GetDouble();
        return result;
    }

    public static bool[] GetBooleanArray(JsonElement obj, string field)
    {
        JsonElement arr = obj.GetProperty(field);
        int len = arr.GetArrayLength();
        if (len == 0) return Array.Empty<bool>();
        var result = new bool[len];
        int i = 0;
        foreach (JsonElement item in arr.EnumerateArray())
            result[i++] = item.GetBoolean();
        return result;
    }

    public static string[] GetStringArray(JsonElement obj, string field)
    {
        JsonElement arr = obj.GetProperty(field);
        int len = arr.GetArrayLength();
        if (len == 0) return Array.Empty<string>();
        var result = new string[len];
        int i = 0;
        foreach (JsonElement item in arr.EnumerateArray())
            result[i++] = item.GetString() ?? string.Empty;
        return result;
    }
}
