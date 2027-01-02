// This file is part of the XEngine Game Engine (com.xengine.savesystem package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace XEngine.SaveSystem;

/// <summary>
/// Dual JSON and Binary envelope serializer with magic header, format version check, and SHA-256 checksum.
/// Completely zero-reflection and zero-LINQ for NativeAOT and WASM compatibility.
/// </summary>
public static class SaveSerializer
{
    public const string MagicText = "XESV";
    private static readonly byte[] MagicBytes = [(byte)'X', (byte)'E', (byte)'S', (byte)'V'];
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonWriterOptions JsonOptions = new()
    {
        Indented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static byte[] Serialize(SavePayload payload, SaveFormat format, int formatVersion)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return format == SaveFormat.Binary
            ? SerializeBinary(payload, formatVersion)
            : SerializeJson(payload, formatVersion);
    }

    public static SaveResult<SaveSlotInfo> ReadHeader(string slotId, byte[] rawBytes, SaveFormat? formatHint = null)
    {
        if (rawBytes == null || rawBytes.Length == 0)
            return SaveResult<SaveSlotInfo>.Fail(SaveStatus.Corrupted, "Save data is empty.");

        SaveFormat detected = DetectFormat(rawBytes, formatHint);
        if (detected == SaveFormat.Binary)
            return ReadBinaryHeader(slotId, rawBytes);
        return ReadJsonHeader(slotId, rawBytes);
    }

    public static SaveResult<SavePayload> Deserialize(
        byte[] rawBytes,
        int minSupportedVersion,
        int maxSupportedVersion,
        SaveFormat? formatHint = null)
    {
        if (rawBytes == null || rawBytes.Length == 0)
            return SaveResult<SavePayload>.Fail(SaveStatus.Corrupted, "Save data is empty.");

        SaveFormat detected = DetectFormat(rawBytes, formatHint);
        return detected == SaveFormat.Binary
            ? DeserializeBinary(rawBytes, minSupportedVersion, maxSupportedVersion)
            : DeserializeJson(rawBytes, minSupportedVersion, maxSupportedVersion);
    }

    public static SaveFormat DetectFormat(byte[] rawBytes, SaveFormat? formatHint = null)
    {
        if (rawBytes.Length >= 4
            && rawBytes[0] == MagicBytes[0]
            && rawBytes[1] == MagicBytes[1]
            && rawBytes[2] == MagicBytes[2]
            && rawBytes[3] == MagicBytes[3])
            return SaveFormat.Binary;

        if (rawBytes.Length > 0 && (rawBytes[0] == (byte)'{' || rawBytes[0] == 0xEF))
            return SaveFormat.Json;

        return formatHint ?? SaveFormat.Json;
    }

    // ───────────────────────── Binary Envelope ─────────────────────────

    private static byte[] SerializeBinary(SavePayload payload, int formatVersion)
    {
        byte[] body;
        using (var bodyStream = new MemoryStream())
        using (var bw = new BinaryWriter(bodyStream, Utf8NoBom, leaveOpen: true))
        {
            WriteDocumentBinary(bw, payload.PlayerData);
            List<string> entityIds = GetSortedKeys(payload.SceneEntities);
            bw.Write(entityIds.Count);
            for (int i = 0; i < entityIds.Count; i++)
            {
                string eid = entityIds[i];
                bw.Write(eid);
                Dictionary<string, SaveDocument> comps = payload.SceneEntities[eid];
                List<string> compKeys = GetSortedKeys(comps);
                bw.Write(compKeys.Count);
                for (int c = 0; c < compKeys.Count; c++)
                {
                    string ck = compKeys[c];
                    bw.Write(ck);
                    WriteDocumentBinary(bw, comps[ck]);
                }
            }
            bw.Flush();
            body = bodyStream.ToArray();
        }

        byte[] hash = SHA256.HashData(body);

        using var outStream = new MemoryStream(64 + body.Length);
        using (var hw = new BinaryWriter(outStream, Utf8NoBom, leaveOpen: true))
        {
            hw.Write(MagicBytes);
            hw.Write(formatVersion);
            hw.Write(payload.DisplayName ?? string.Empty);
            hw.Write(payload.UpdatedAtUtcTicks);
            hw.Write(body.Length);
            hw.Write(hash);
            hw.Write(body);
            hw.Flush();
        }
        return outStream.ToArray();
    }

    private static SaveResult<SaveSlotInfo> ReadBinaryHeader(string slotId, byte[] rawBytes)
    {
        try
        {
            using var ms = new MemoryStream(rawBytes, writable: false);
            using var br = new BinaryReader(ms, Utf8NoBom, leaveOpen: false);
            if (!VerifyBinaryMagic(br))
                return SaveResult<SaveSlotInfo>.Fail(SaveStatus.Corrupted, "Invalid binary save magic header.");

            int version = br.ReadInt32();
            string displayName = br.ReadString();
            long updatedAt = br.ReadInt64();
            int payloadLen = br.ReadInt32();
            if (payloadLen < 0 || ms.Length - ms.Position != 32 + payloadLen)
                return SaveResult<SaveSlotInfo>.Fail(SaveStatus.Corrupted, "Binary save length mismatch.", version);

            return SaveResult<SaveSlotInfo>.Ok(
                new SaveSlotInfo(slotId, displayName, SaveFormat.Binary, version, updatedAt, rawBytes.Length),
                version);
        }
        catch (Exception ex) when (ex is IOException or EndOfStreamException or FormatException)
        {
            return SaveResult<SaveSlotInfo>.Fail(SaveStatus.Corrupted, $"Binary header corrupted: {ex.Message}");
        }
    }

    private static SaveResult<SavePayload> DeserializeBinary(
        byte[] rawBytes, int minSupportedVersion, int maxSupportedVersion)
    {
        try
        {
            using var ms = new MemoryStream(rawBytes, writable: false);
            using var br = new BinaryReader(ms, Utf8NoBom, leaveOpen: false);
            if (!VerifyBinaryMagic(br))
                return SaveResult<SavePayload>.Fail(SaveStatus.Corrupted, "Invalid binary save magic header.");

            int version = br.ReadInt32();
            if (version < minSupportedVersion || version > maxSupportedVersion)
            {
                return SaveResult<SavePayload>.Fail(
                    SaveStatus.IncompatibleVersion,
                    $"Save format version {version} is outside supported range [{minSupportedVersion}..{maxSupportedVersion}].",
                    version);
            }

            string displayName = br.ReadString();
            long updatedAt = br.ReadInt64();
            int payloadLen = br.ReadInt32();
            if (payloadLen < 0 || ms.Length - ms.Position != 32 + payloadLen)
                return SaveResult<SavePayload>.Fail(SaveStatus.Corrupted, "Binary save payload length mismatch.", version);

            byte[] storedHash = br.ReadBytes(32);
            byte[] body = br.ReadBytes(payloadLen);
            byte[] actualHash = SHA256.HashData(body);
            if (!CryptographicOperations.FixedTimeEquals(storedHash, actualHash))
                return SaveResult<SavePayload>.Fail(SaveStatus.Corrupted, "Binary save checksum mismatch.", version);

            var payload = new SavePayload
            {
                DisplayName = displayName,
                UpdatedAtUtcTicks = updatedAt,
            };

            using var bodyStream = new MemoryStream(body, writable: false);
            using var pr = new BinaryReader(bodyStream, Utf8NoBom, leaveOpen: false);
            payload.PlayerData = ReadDocumentBinary(pr);
            int entityCount = pr.ReadInt32();
            for (int i = 0; i < entityCount; i++)
            {
                string eid = pr.ReadString();
                int compCount = pr.ReadInt32();
                for (int c = 0; c < compCount; c++)
                {
                    string ck = pr.ReadString();
                    payload.SetEntityComponent(eid, ck, ReadDocumentBinary(pr));
                }
            }

            return SaveResult<SavePayload>.Ok(payload, version);
        }
        catch (Exception ex) when (ex is IOException or EndOfStreamException or FormatException or ArgumentException)
        {
            return SaveResult<SavePayload>.Fail(SaveStatus.Corrupted, $"Binary save is corrupted: {ex.Message}");
        }
    }

    private static bool VerifyBinaryMagic(BinaryReader br)
    {
        byte[] magic = br.ReadBytes(4);
        return magic.Length == 4
            && magic[0] == MagicBytes[0]
            && magic[1] == MagicBytes[1]
            && magic[2] == MagicBytes[2]
            && magic[3] == MagicBytes[3];
    }

    private static void WriteDocumentBinary(BinaryWriter bw, SaveDocument doc)
    {
        List<string> keys = doc.GetSortedKeys();
        bw.Write(keys.Count);
        for (int i = 0; i < keys.Count; i++)
        {
            string key = keys[i];
            doc.TryGetValue(key, out SaveValue sv);
            bw.Write(key);
            bw.Write((byte)sv.Kind);
            switch (sv.Kind)
            {
                case SaveValueKind.Int32: bw.Write((int)sv.Raw!); break;
                case SaveValueKind.Int64: bw.Write((long)sv.Raw!); break;
                case SaveValueKind.Float: bw.Write((float)sv.Raw!); break;
                case SaveValueKind.Double: bw.Write((double)sv.Raw!); break;
                case SaveValueKind.Boolean: bw.Write((bool)sv.Raw!); break;
                case SaveValueKind.String: bw.Write((string)sv.Raw!); break;
                case SaveValueKind.Bytes:
                    byte[] bytes = (byte[])sv.Raw!;
                    bw.Write(bytes.Length);
                    bw.Write(bytes);
                    break;
                case SaveValueKind.Int32Array:
                    int[] ints = (int[])sv.Raw!;
                    bw.Write(ints.Length);
                    for (int j = 0; j < ints.Length; j++) bw.Write(ints[j]);
                    break;
                case SaveValueKind.StringArray:
                    string[] strs = (string[])sv.Raw!;
                    bw.Write(strs.Length);
                    for (int j = 0; j < strs.Length; j++) bw.Write(strs[j]);
                    break;
                case SaveValueKind.Object:
                    WriteDocumentBinary(bw, (SaveDocument)sv.Raw!);
                    break;
            }
        }
    }

    private static SaveDocument ReadDocumentBinary(BinaryReader br)
    {
        var doc = new SaveDocument();
        int count = br.ReadInt32();
        if (count < 0) throw new FormatException("Negative document entry count.");
        for (int i = 0; i < count; i++)
        {
            string key = br.ReadString();
            var kind = (SaveValueKind)br.ReadByte();
            switch (kind)
            {
                case SaveValueKind.Null:
                    doc.SetValue(key, new SaveValue(SaveValueKind.Null, null));
                    break;
                case SaveValueKind.Int32: doc.SetInt(key, br.ReadInt32()); break;
                case SaveValueKind.Int64: doc.SetLong(key, br.ReadInt64()); break;
                case SaveValueKind.Float: doc.SetFloat(key, br.ReadSingle()); break;
                case SaveValueKind.Double: doc.SetDouble(key, br.ReadDouble()); break;
                case SaveValueKind.Boolean: doc.SetBool(key, br.ReadBoolean()); break;
                case SaveValueKind.String: doc.SetString(key, br.ReadString()); break;
                case SaveValueKind.Bytes:
                    int bLen = br.ReadInt32();
                    if (bLen < 0) throw new FormatException("Negative byte array length.");
                    doc.SetBytes(key, br.ReadBytes(bLen));
                    break;
                case SaveValueKind.Int32Array:
                    int iLen = br.ReadInt32();
                    if (iLen < 0) throw new FormatException("Negative int array length.");
                    var ints = new int[iLen];
                    for (int j = 0; j < iLen; j++) ints[j] = br.ReadInt32();
                    doc.SetIntArray(key, ints);
                    break;
                case SaveValueKind.StringArray:
                    int sLen = br.ReadInt32();
                    if (sLen < 0) throw new FormatException("Negative string array length.");
                    var strs = new string[sLen];
                    for (int j = 0; j < sLen; j++) strs[j] = br.ReadString();
                    doc.SetStringArray(key, strs);
                    break;
                case SaveValueKind.Object:
                    doc.SetObject(key, ReadDocumentBinary(br));
                    break;
                default:
                    throw new FormatException($"Unknown SaveValueKind {(byte)kind}.");
            }
        }
        return doc;
    }

    // ───────────────────────── JSON Envelope ─────────────────────────

    private static byte[] SerializeJson(SavePayload payload, int formatVersion)
    {
        byte[] payloadBytes;
        using (var payloadMs = new MemoryStream())
        {
            using (var pw = new Utf8JsonWriter(payloadMs, JsonOptions))
            {
                pw.WriteStartObject();
                pw.WritePropertyName("playerData");
                WriteDocumentJson(pw, payload.PlayerData);
                pw.WritePropertyName("sceneEntities");
                pw.WriteStartObject();
                List<string> entityIds = GetSortedKeys(payload.SceneEntities);
                for (int i = 0; i < entityIds.Count; i++)
                {
                    string eid = entityIds[i];
                    pw.WritePropertyName(eid);
                    pw.WriteStartObject();
                    Dictionary<string, SaveDocument> comps = payload.SceneEntities[eid];
                    List<string> compKeys = GetSortedKeys(comps);
                    for (int c = 0; c < compKeys.Count; c++)
                    {
                        string ck = compKeys[c];
                        pw.WritePropertyName(ck);
                        WriteDocumentJson(pw, comps[ck]);
                    }
                    pw.WriteEndObject();
                }
                pw.WriteEndObject();
                pw.WriteEndObject();
            }
            payloadBytes = payloadMs.ToArray();
        }

        string checksumHex = Convert.ToHexString(SHA256.HashData(payloadBytes));
        string payloadRaw = Utf8NoBom.GetString(payloadBytes);

        using var outMs = new MemoryStream();
        using (var ew = new Utf8JsonWriter(outMs, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            ew.WriteStartObject();
            ew.WriteString("magic", MagicText);
            ew.WriteNumber("formatVersion", formatVersion);
            ew.WriteString("displayName", payload.DisplayName ?? string.Empty);
            ew.WriteNumber("updatedAtUtcTicks", payload.UpdatedAtUtcTicks);
            ew.WriteString("checksum", checksumHex);
            ew.WriteString("payload", payloadRaw);
            ew.WriteEndObject();
        }
        return outMs.ToArray();
    }

    private static SaveResult<SaveSlotInfo> ReadJsonHeader(string slotId, byte[] rawBytes)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(StripBom(rawBytes));
            JsonElement root = doc.RootElement;
            if (!root.TryGetProperty("magic", out JsonElement magicEl) || magicEl.GetString() != MagicText)
                return SaveResult<SaveSlotInfo>.Fail(SaveStatus.Corrupted, "Invalid JSON save magic header.");

            int version = root.GetProperty("formatVersion").GetInt32();
            string displayName = root.TryGetProperty("displayName", out JsonElement dn) ? dn.GetString() ?? string.Empty : string.Empty;
            long updatedAt = root.TryGetProperty("updatedAtUtcTicks", out JsonElement ut) ? ut.GetInt64() : 0L;

            return SaveResult<SaveSlotInfo>.Ok(
                new SaveSlotInfo(slotId, displayName, SaveFormat.Json, version, updatedAt, rawBytes.Length),
                version);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return SaveResult<SaveSlotInfo>.Fail(SaveStatus.Corrupted, $"JSON save header is corrupted: {ex.Message}");
        }
    }

    private static SaveResult<SavePayload> DeserializeJson(
        byte[] rawBytes, int minSupportedVersion, int maxSupportedVersion)
    {
        try
        {
            using JsonDocument envDoc = JsonDocument.Parse(StripBom(rawBytes));
            JsonElement root = envDoc.RootElement;
            if (!root.TryGetProperty("magic", out JsonElement magicEl) || magicEl.GetString() != MagicText)
                return SaveResult<SavePayload>.Fail(SaveStatus.Corrupted, "Invalid JSON save magic header.");

            int version = root.GetProperty("formatVersion").GetInt32();
            if (version < minSupportedVersion || version > maxSupportedVersion)
            {
                return SaveResult<SavePayload>.Fail(
                    SaveStatus.IncompatibleVersion,
                    $"Save format version {version} is outside supported range [{minSupportedVersion}..{maxSupportedVersion}].",
                    version);
            }

            string storedChecksum = root.GetProperty("checksum").GetString() ?? string.Empty;
            string payloadRaw = root.GetProperty("payload").GetString() ?? string.Empty;
            byte[] payloadBytes = Utf8NoBom.GetBytes(payloadRaw);
            string actualChecksum = Convert.ToHexString(SHA256.HashData(payloadBytes));
            if (!CryptographicOperations.FixedTimeEquals(
                    Utf8NoBom.GetBytes(storedChecksum.ToUpperInvariant()),
                    Utf8NoBom.GetBytes(actualChecksum)))
            {
                return SaveResult<SavePayload>.Fail(SaveStatus.Corrupted, "JSON save checksum mismatch.", version);
            }

            var payload = new SavePayload
            {
                DisplayName = root.TryGetProperty("displayName", out JsonElement dn) ? dn.GetString() ?? string.Empty : string.Empty,
                UpdatedAtUtcTicks = root.TryGetProperty("updatedAtUtcTicks", out JsonElement ut) ? ut.GetInt64() : 0L,
            };

            using JsonDocument payloadDoc = JsonDocument.Parse(payloadBytes);
            JsonElement pRoot = payloadDoc.RootElement;
            payload.PlayerData = ReadDocumentJson(pRoot.GetProperty("playerData"));
            if (pRoot.TryGetProperty("sceneEntities", out JsonElement entities))
            {
                foreach (JsonProperty entityProp in entities.EnumerateObject())
                {
                    foreach (JsonProperty compProp in entityProp.Value.EnumerateObject())
                        payload.SetEntityComponent(entityProp.Name, compProp.Name, ReadDocumentJson(compProp.Value));
                }
            }

            return SaveResult<SavePayload>.Ok(payload, version);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return SaveResult<SavePayload>.Fail(SaveStatus.Corrupted, $"JSON save is corrupted: {ex.Message}");
        }
    }

    private static void WriteDocumentJson(Utf8JsonWriter w, SaveDocument doc)
    {
        w.WriteStartObject();
        List<string> keys = doc.GetSortedKeys();
        for (int i = 0; i < keys.Count; i++)
        {
            string key = keys[i];
            doc.TryGetValue(key, out SaveValue sv);
            w.WritePropertyName(key);
            w.WriteStartObject();
            w.WriteNumber("t", (byte)sv.Kind);
            w.WritePropertyName("v");
            switch (sv.Kind)
            {
                case SaveValueKind.Null: w.WriteNullValue(); break;
                case SaveValueKind.Int32: w.WriteNumberValue((int)sv.Raw!); break;
                case SaveValueKind.Int64: w.WriteNumberValue((long)sv.Raw!); break;
                case SaveValueKind.Float: w.WriteNumberValue((float)sv.Raw!); break;
                case SaveValueKind.Double: w.WriteNumberValue((double)sv.Raw!); break;
                case SaveValueKind.Boolean: w.WriteBooleanValue((bool)sv.Raw!); break;
                case SaveValueKind.String: w.WriteStringValue((string)sv.Raw!); break;
                case SaveValueKind.Bytes: w.WriteStringValue(Convert.ToBase64String((byte[])sv.Raw!)); break;
                case SaveValueKind.Int32Array:
                    w.WriteStartArray();
                    int[] ints = (int[])sv.Raw!;
                    for (int j = 0; j < ints.Length; j++) w.WriteNumberValue(ints[j]);
                    w.WriteEndArray();
                    break;
                case SaveValueKind.StringArray:
                    w.WriteStartArray();
                    string[] strs = (string[])sv.Raw!;
                    for (int j = 0; j < strs.Length; j++) w.WriteStringValue(strs[j]);
                    w.WriteEndArray();
                    break;
                case SaveValueKind.Object:
                    WriteDocumentJson(w, (SaveDocument)sv.Raw!);
                    break;
            }
            w.WriteEndObject();
        }
        w.WriteEndObject();
    }

    private static SaveDocument ReadDocumentJson(JsonElement obj)
    {
        var doc = new SaveDocument();
        foreach (JsonProperty prop in obj.EnumerateObject())
        {
            var kind = (SaveValueKind)prop.Value.GetProperty("t").GetByte();
            JsonElement v = prop.Value.GetProperty("v");
            switch (kind)
            {
                case SaveValueKind.Null:
                    doc.SetValue(prop.Name, new SaveValue(SaveValueKind.Null, null));
                    break;
                case SaveValueKind.Int32: doc.SetInt(prop.Name, v.GetInt32()); break;
                case SaveValueKind.Int64: doc.SetLong(prop.Name, v.GetInt64()); break;
                case SaveValueKind.Float: doc.SetFloat(prop.Name, v.GetSingle()); break;
                case SaveValueKind.Double: doc.SetDouble(prop.Name, v.GetDouble()); break;
                case SaveValueKind.Boolean: doc.SetBool(prop.Name, v.GetBoolean()); break;
                case SaveValueKind.String: doc.SetString(prop.Name, v.GetString()); break;
                case SaveValueKind.Bytes: doc.SetBytes(prop.Name, Convert.FromBase64String(v.GetString() ?? string.Empty)); break;
                case SaveValueKind.Int32Array:
                    var ints = new int[v.GetArrayLength()];
                    int ii = 0;
                    foreach (JsonElement el in v.EnumerateArray()) ints[ii++] = el.GetInt32();
                    doc.SetIntArray(prop.Name, ints);
                    break;
                case SaveValueKind.StringArray:
                    var strs = new string[v.GetArrayLength()];
                    int si = 0;
                    foreach (JsonElement el in v.EnumerateArray()) strs[si++] = el.GetString() ?? string.Empty;
                    doc.SetStringArray(prop.Name, strs);
                    break;
                case SaveValueKind.Object:
                    doc.SetObject(prop.Name, ReadDocumentJson(v));
                    break;
                default:
                    throw new FormatException($"Unknown SaveValueKind {(byte)kind}.");
            }
        }
        return doc;
    }

    private static ReadOnlyMemory<byte> StripBom(byte[] bytes)
        => bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF
            ? bytes.AsMemory(3)
            : bytes.AsMemory();

    private static List<string> GetSortedKeys<T>(Dictionary<string, T> dict)
    {
        var keys = new List<string>(dict.Count);
        foreach (string k in dict.Keys)
            keys.Add(k);
        keys.Sort(StringComparer.Ordinal);
        return keys;
    }
}
