// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Security;
using System.Text.Json;

namespace XEngine.Runtime;

/// <summary>
/// Default file-backed <see cref="IPlayerPrefsStore"/> stored under <see cref="Application.PersistentDataPath"/>.
/// Uses an explicit AOT-safe UTF-8 JSON format with atomic temp-file replacement and strict type tags.
/// Editor and Player sessions write to separate files so editor debugging never overwrites player saves.
/// </summary>
internal sealed class FilePlayerPrefsStore : IPlayerPrefsStore
{
    private const int FormatVersion = 1;
    private const string PlayerFileName = "playerprefs.json";
    private const string EditorFileName = "playerprefs.editor.json";

    private enum PrefsValueType : byte
    {
        Int = 1,
        Float = 2,
        String = 3,
    }

    private readonly struct PrefsEntry
    {
        public readonly PrefsValueType Type;
        public readonly int IntValue;
        public readonly float FloatValue;
        public readonly string StringValue;

        private PrefsEntry(PrefsValueType type, int intValue, float floatValue, string stringValue)
        {
            Type = type;
            IntValue = intValue;
            FloatValue = floatValue;
            StringValue = stringValue;
        }

        public static PrefsEntry FromInt(int value) => new(PrefsValueType.Int, value, 0f, string.Empty);
        public static PrefsEntry FromFloat(float value) => new(PrefsValueType.Float, 0, value, string.Empty);
        public static PrefsEntry FromString(string value) => new(PrefsValueType.String, 0, 0f, value);
    }

    private readonly Dictionary<string, PrefsEntry> _entries = new(StringComparer.Ordinal);
    private string? _loadedFilePath;
    private bool _dirty;

    internal static string ResolveDefaultFilePath() =>
        Path.Combine(Application.PersistentDataPath, Application.IsEditor ? EditorFileName : PlayerFileName);

    public void SetInt(string key, int value)
    {
        EnsureLoaded();
        _entries[key] = PrefsEntry.FromInt(value);
        _dirty = true;
    }

    public int GetInt(string key, int defaultValue)
    {
        EnsureLoaded();
        return _entries.TryGetValue(key, out PrefsEntry entry) && entry.Type == PrefsValueType.Int
            ? entry.IntValue
            : defaultValue;
    }

    public void SetFloat(string key, float value)
    {
        EnsureLoaded();
        _entries[key] = PrefsEntry.FromFloat(value);
        _dirty = true;
    }

    public float GetFloat(string key, float defaultValue)
    {
        EnsureLoaded();
        return _entries.TryGetValue(key, out PrefsEntry entry) && entry.Type == PrefsValueType.Float
            ? entry.FloatValue
            : defaultValue;
    }

    public void SetString(string key, string value)
    {
        EnsureLoaded();
        _entries[key] = PrefsEntry.FromString(value);
        _dirty = true;
    }

    public string GetString(string key, string defaultValue)
    {
        EnsureLoaded();
        return _entries.TryGetValue(key, out PrefsEntry entry) && entry.Type == PrefsValueType.String
            ? entry.StringValue
            : defaultValue;
    }

    public bool HasKey(string key)
    {
        EnsureLoaded();
        return _entries.ContainsKey(key);
    }

    public void DeleteKey(string key)
    {
        EnsureLoaded();
        if (_entries.Remove(key))
            _dirty = true;
    }

    public void DeleteAll()
    {
        EnsureLoaded();
        if (_entries.Count == 0 && !File.Exists(_loadedFilePath))
            return;

        _entries.Clear();
        _dirty = true;
    }

    public void Save()
    {
        string targetPath = EnsureLoaded();
        if (!_dirty)
            return;

        string? directory = Path.GetDirectoryName(targetPath);
        string tempPath = targetPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
                {
                    writer.WriteStartObject();
                    writer.WriteNumber("version", FormatVersion);
                    writer.WritePropertyName("entries");
                    writer.WriteStartArray();
                    foreach (KeyValuePair<string, PrefsEntry> pair in _entries)
                    {
                        writer.WriteStartObject();
                        writer.WriteString("key", pair.Key);
                        PrefsEntry entry = pair.Value;
                        switch (entry.Type)
                        {
                            case PrefsValueType.Int:
                                writer.WriteString("type", "int");
                                writer.WriteNumber("value", entry.IntValue);
                                break;
                            case PrefsValueType.Float:
                                // Store IEEE-754 bits so NaN, Infinity, -Infinity, and -0.0f round-trip losslessly.
                                writer.WriteString("type", "float");
                                writer.WriteNumber("bits", BitConverter.SingleToInt32Bits(entry.FloatValue));
                                break;
                            case PrefsValueType.String:
                                writer.WriteString("type", "string");
                                writer.WriteString("value", entry.StringValue);
                                break;
                        }
                        writer.WriteEndObject();
                    }
                    writer.WriteEndArray();
                    writer.WriteEndObject();
                }

                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, targetPath, overwrite: true);
            _dirty = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or NotSupportedException)
        {
            TryDeleteTempFile(tempPath);
            throw new PlayerPrefsException($"Failed to save PlayerPrefs to '{targetPath}': {ex.Message}", ex);
        }
        catch
        {
            TryDeleteTempFile(tempPath);
            throw;
        }
    }

    internal void ResetCache()
    {
        _entries.Clear();
        _loadedFilePath = null;
        _dirty = false;
    }

    private string EnsureLoaded()
    {
        string targetPath = ResolveDefaultFilePath();
        if (string.Equals(_loadedFilePath, targetPath, StringComparison.Ordinal))
            return targetPath;

        _entries.Clear();
        _loadedFilePath = targetPath;
        _dirty = false;

        if (!File.Exists(targetPath))
            return targetPath;

        try
        {
            byte[] jsonBytes = File.ReadAllBytes(targetPath);
            if (jsonBytes.Length == 0)
                return targetPath;

            using JsonDocument document = JsonDocument.Parse(jsonBytes);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                Debug.LogWarning($"[PlayerPrefs] Ignoring invalid root in '{targetPath}'; starting empty.");
                return targetPath;
            }

            if (root.TryGetProperty("version", out JsonElement versionElement) &&
                versionElement.ValueKind == JsonValueKind.Number &&
                versionElement.TryGetInt32(out int version) &&
                version != FormatVersion)
            {
                Debug.LogWarning($"[PlayerPrefs] Unsupported format version {version} in '{targetPath}'; starting empty.");
                return targetPath;
            }

            if (!root.TryGetProperty("entries", out JsonElement entriesElement) ||
                entriesElement.ValueKind != JsonValueKind.Array)
            {
                return targetPath;
            }

            foreach (JsonElement item in entriesElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    continue;
                if (!item.TryGetProperty("key", out JsonElement keyElement) || keyElement.ValueKind != JsonValueKind.String)
                    continue;
                if (!item.TryGetProperty("type", out JsonElement typeElement) || typeElement.ValueKind != JsonValueKind.String)
                    continue;

                string? key = keyElement.GetString();
                string? type = typeElement.GetString();
                if (key is null || type is null)
                    continue;

                switch (type)
                {
                    case "int":
                        if (item.TryGetProperty("value", out JsonElement intVal) &&
                            intVal.ValueKind == JsonValueKind.Number &&
                            intVal.TryGetInt32(out int i))
                        {
                            _entries[key] = PrefsEntry.FromInt(i);
                        }
                        break;
                    case "float":
                        if (item.TryGetProperty("bits", out JsonElement bitsVal) &&
                            bitsVal.ValueKind == JsonValueKind.Number &&
                            bitsVal.TryGetInt32(out int bits))
                        {
                            _entries[key] = PrefsEntry.FromFloat(BitConverter.Int32BitsToSingle(bits));
                        }
                        else if (item.TryGetProperty("value", out JsonElement floatVal) &&
                                 floatVal.ValueKind == JsonValueKind.Number &&
                                 floatVal.TryGetSingle(out float f))
                        {
                            _entries[key] = PrefsEntry.FromFloat(f);
                        }
                        break;
                    case "string":
                        if (item.TryGetProperty("value", out JsonElement strVal) &&
                            strVal.ValueKind == JsonValueKind.String)
                        {
                            _entries[key] = PrefsEntry.FromString(strVal.GetString() ?? string.Empty);
                        }
                        break;
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or SecurityException)
        {
            _entries.Clear();
            Debug.LogWarning($"[PlayerPrefs] Failed to load '{targetPath}': {ex.Message}. Starting empty.");
        }

        return targetPath;
    }

    private static void TryDeleteTempFile(string tempPath)
    {
        try
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }
}
