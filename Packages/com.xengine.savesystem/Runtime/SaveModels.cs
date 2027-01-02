// This file is part of the XEngine Game Engine (com.xengine.savesystem package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

namespace XEngine.SaveSystem;

/// <summary>Version marker aligned with <c>package.json</c>.</summary>
public static class SaveSystemRuntime
{
    public const string PackageName = "com.xengine.savesystem";
    public const string Version = "0.1.0";
}

/// <summary>Wire serialization format for a save slot.</summary>
public enum SaveFormat : byte
{
    Json = 0,
    Binary = 1,
}

/// <summary>Distinct outcome codes returned by save-slot operations.</summary>
public enum SaveStatus : byte
{
    Ok = 0,
    NotFound = 1,
    Corrupted = 2,
    IncompatibleVersion = 3,
    IoError = 4,
    InvalidSlot = 5,
}

/// <summary>Structured result wrapper preserving failure reason without destroying existing save data.</summary>
public readonly struct SaveResult<T>
{
    public SaveStatus Status { get; }
    public T? Value { get; }
    public int DetectedVersion { get; }
    public string Error { get; }
    public bool IsOk => Status == SaveStatus.Ok;

    private SaveResult(SaveStatus status, T? value, int detectedVersion, string error)
    {
        Status = status;
        Value = value;
        DetectedVersion = detectedVersion;
        Error = error;
    }

    public static SaveResult<T> Ok(T value, int version) => new(SaveStatus.Ok, value, version, string.Empty);
    public static SaveResult<T> Fail(SaveStatus status, string error, int detectedVersion = 0)
        => new(status, default, detectedVersion, error ?? string.Empty);
}

/// <summary>Lightweight summary metadata for one save slot.</summary>
public sealed class SaveSlotInfo
{
    public string SlotId { get; }
    public string DisplayName { get; }
    public SaveFormat Format { get; }
    public int FormatVersion { get; }
    public long UpdatedAtUtcTicks { get; }
    public int SizeBytes { get; }

    public SaveSlotInfo(
        string slotId,
        string displayName,
        SaveFormat format,
        int formatVersion,
        long updatedAtUtcTicks,
        int sizeBytes)
    {
        SlotId = slotId;
        DisplayName = displayName;
        Format = format;
        FormatVersion = formatVersion;
        UpdatedAtUtcTicks = updatedAtUtcTicks;
        SizeBytes = sizeBytes;
    }
}

/// <summary>Raw envelope bytes returned by an <see cref="ISaveStorage"/> backend.</summary>
public readonly struct SaveStorageReadResult
{
    public SaveStatus Status { get; }
    public byte[]? Data { get; }
    public SaveFormat? FormatHint { get; }
    public string Error { get; }

    private SaveStorageReadResult(SaveStatus status, byte[]? data, SaveFormat? formatHint, string error)
    {
        Status = status;
        Data = data;
        FormatHint = formatHint;
        Error = error;
    }

    public static SaveStorageReadResult Ok(byte[] data, SaveFormat? formatHint = null)
        => new(SaveStatus.Ok, data, formatHint, string.Empty);
    public static SaveStorageReadResult Fail(SaveStatus status, string error)
        => new(status, null, null, error ?? string.Empty);
}

/// <summary>
/// Pluggable persistence backend for <see cref="SaveSlotManager"/>.
/// Default implementation is <see cref="FileSaveStorage"/>; projects using
/// <c>com.xengine.localsql</c> can opt into <c>LocalSqlSaveStorage</c>.
/// </summary>
public interface ISaveStorage
{
    bool Exists(string slotId);
    IReadOnlyList<string> ListSlotIds();
    SaveStatus Write(string slotId, byte[] data, SaveFormat format, string displayName, int formatVersion, long updatedAtUtcTicks, out string error);
    SaveStorageReadResult Read(string slotId);
    SaveStatus Delete(string slotId, out string error);
}

/// <summary>Typed value kinds supported inside a zero-reflection <see cref="SaveDocument"/>.</summary>
public enum SaveValueKind : byte
{
    Null = 0,
    Int32 = 1,
    Int64 = 2,
    Float = 3,
    Double = 4,
    Boolean = 5,
    String = 6,
    Bytes = 7,
    Int32Array = 8,
    StringArray = 9,
    Object = 10,
}

/// <summary>Tagged union value stored inside <see cref="SaveDocument"/>.</summary>
public sealed class SaveValue
{
    public SaveValueKind Kind { get; }
    public object? Raw { get; }

    public SaveValue(SaveValueKind kind, object? raw)
    {
        Kind = kind;
        Raw = raw;
    }

    public static SaveValue FromInt(int v) => new(SaveValueKind.Int32, v);
    public static SaveValue FromLong(long v) => new(SaveValueKind.Int64, v);
    public static SaveValue FromFloat(float v) => new(SaveValueKind.Float, v);
    public static SaveValue FromDouble(double v) => new(SaveValueKind.Double, v);
    public static SaveValue FromBool(bool v) => new(SaveValueKind.Boolean, v);
    public static SaveValue FromString(string? v) => new(SaveValueKind.String, v ?? string.Empty);
    public static SaveValue FromBytes(byte[]? v) => new(SaveValueKind.Bytes, v ?? Array.Empty<byte>());
    public static SaveValue FromIntArray(int[]? v) => new(SaveValueKind.Int32Array, v ?? Array.Empty<int>());
    public static SaveValue FromStringArray(string[]? v) => new(SaveValueKind.StringArray, v ?? Array.Empty<string>());
    public static SaveValue FromObject(SaveDocument? v) => new(SaveValueKind.Object, v ?? new SaveDocument());
}

/// <summary>
/// Schema-flexible, reflection-free state bag serialized identically to both JSON and Binary formats.
/// </summary>
public sealed class SaveDocument
{
    private readonly Dictionary<string, SaveValue> _entries = new(StringComparer.Ordinal);

    public int Count => _entries.Count;

    public SaveDocument SetInt(string key, int value) { _entries[key] = SaveValue.FromInt(value); return this; }
    public SaveDocument SetLong(string key, long value) { _entries[key] = SaveValue.FromLong(value); return this; }
    public SaveDocument SetFloat(string key, float value) { _entries[key] = SaveValue.FromFloat(value); return this; }
    public SaveDocument SetDouble(string key, double value) { _entries[key] = SaveValue.FromDouble(value); return this; }
    public SaveDocument SetBool(string key, bool value) { _entries[key] = SaveValue.FromBool(value); return this; }
    public SaveDocument SetString(string key, string? value) { _entries[key] = SaveValue.FromString(value); return this; }
    public SaveDocument SetBytes(string key, byte[]? value) { _entries[key] = SaveValue.FromBytes(value); return this; }
    public SaveDocument SetIntArray(string key, int[]? value) { _entries[key] = SaveValue.FromIntArray(value); return this; }
    public SaveDocument SetStringArray(string key, string[]? value) { _entries[key] = SaveValue.FromStringArray(value); return this; }
    public SaveDocument SetObject(string key, SaveDocument value) { _entries[key] = SaveValue.FromObject(value); return this; }
    public SaveDocument SetValue(string key, SaveValue value) { _entries[key] = value; return this; }

    public bool TryGetValue(string key, out SaveValue value) => _entries.TryGetValue(key, out value!);

    public bool TryGetInt(string key, out int value)
    {
        if (_entries.TryGetValue(key, out SaveValue? sv) && sv.Kind == SaveValueKind.Int32)
        {
            value = (int)sv.Raw!;
            return true;
        }
        value = 0;
        return false;
    }

    public bool TryGetLong(string key, out long value)
    {
        if (_entries.TryGetValue(key, out SaveValue? sv) && sv.Kind == SaveValueKind.Int64)
        {
            value = (long)sv.Raw!;
            return true;
        }
        value = 0L;
        return false;
    }

    public bool TryGetFloat(string key, out float value)
    {
        if (_entries.TryGetValue(key, out SaveValue? sv) && sv.Kind == SaveValueKind.Float)
        {
            value = (float)sv.Raw!;
            return true;
        }
        value = 0f;
        return false;
    }

    public bool TryGetDouble(string key, out double value)
    {
        if (_entries.TryGetValue(key, out SaveValue? sv) && sv.Kind == SaveValueKind.Double)
        {
            value = (double)sv.Raw!;
            return true;
        }
        value = 0d;
        return false;
    }

    public bool TryGetBool(string key, out bool value)
    {
        if (_entries.TryGetValue(key, out SaveValue? sv) && sv.Kind == SaveValueKind.Boolean)
        {
            value = (bool)sv.Raw!;
            return true;
        }
        value = false;
        return false;
    }

    public bool TryGetString(string key, out string value)
    {
        if (_entries.TryGetValue(key, out SaveValue? sv) && sv.Kind == SaveValueKind.String)
        {
            value = (string)sv.Raw!;
            return true;
        }
        value = string.Empty;
        return false;
    }

    public bool TryGetBytes(string key, out byte[] value)
    {
        if (_entries.TryGetValue(key, out SaveValue? sv) && sv.Kind == SaveValueKind.Bytes)
        {
            value = (byte[])sv.Raw!;
            return true;
        }
        value = Array.Empty<byte>();
        return false;
    }

    public bool TryGetIntArray(string key, out int[] value)
    {
        if (_entries.TryGetValue(key, out SaveValue? sv) && sv.Kind == SaveValueKind.Int32Array)
        {
            value = (int[])sv.Raw!;
            return true;
        }
        value = Array.Empty<int>();
        return false;
    }

    public bool TryGetStringArray(string key, out string[] value)
    {
        if (_entries.TryGetValue(key, out SaveValue? sv) && sv.Kind == SaveValueKind.StringArray)
        {
            value = (string[])sv.Raw!;
            return true;
        }
        value = Array.Empty<string>();
        return false;
    }

    public bool TryGetObject(string key, out SaveDocument value)
    {
        if (_entries.TryGetValue(key, out SaveValue? sv) && sv.Kind == SaveValueKind.Object)
        {
            value = (SaveDocument)sv.Raw!;
            return true;
        }
        value = new SaveDocument();
        return false;
    }

    /// <summary>Returns keys sorted in ordinal order for deterministic serialization.</summary>
    public List<string> GetSortedKeys()
    {
        var keys = new List<string>(_entries.Count);
        foreach (string k in _entries.Keys)
            keys.Add(k);
        keys.Sort(StringComparer.Ordinal);
        return keys;
    }
}

/// <summary>
/// Full logical save payload stored inside a slot: metadata, player state, and scene entity states
/// keyed by <c>(entityId, componentKey)</c>.
/// </summary>
public sealed class SavePayload
{
    public string DisplayName { get; set; } = string.Empty;
    public long UpdatedAtUtcTicks { get; set; }
    public SaveDocument PlayerData { get; set; } = new();
    public Dictionary<string, Dictionary<string, SaveDocument>> SceneEntities { get; } = new(StringComparer.Ordinal);

    public SaveDocument GetOrCreateEntityComponent(string entityId, string componentKey)
    {
        if (!SceneEntities.TryGetValue(entityId, out Dictionary<string, SaveDocument>? components))
        {
            components = new Dictionary<string, SaveDocument>(StringComparer.Ordinal);
            SceneEntities[entityId] = components;
        }
        if (!components.TryGetValue(componentKey, out SaveDocument? doc))
        {
            doc = new SaveDocument();
            components[componentKey] = doc;
        }
        return doc;
    }

    public void SetEntityComponent(string entityId, string componentKey, SaveDocument doc)
    {
        if (!SceneEntities.TryGetValue(entityId, out Dictionary<string, SaveDocument>? components))
        {
            components = new Dictionary<string, SaveDocument>(StringComparer.Ordinal);
            SceneEntities[entityId] = components;
        }
        components[componentKey] = doc;
    }

    public bool TryGetEntityComponent(string entityId, string componentKey, out SaveDocument doc)
    {
        if (SceneEntities.TryGetValue(entityId, out Dictionary<string, SaveDocument>? components)
            && components.TryGetValue(componentKey, out SaveDocument? found))
        {
            doc = found;
            return true;
        }
        doc = new SaveDocument();
        return false;
    }
}
