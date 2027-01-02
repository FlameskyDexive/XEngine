// This file is part of the XEngine Game Engine (com.xengine.savesystem package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

namespace XEngine.SaveSystem;

/// <summary>
/// High-level multi-slot save manager supporting create, list, overwrite, load, and delete.
/// Distinguishes missing, corrupted, and version-incompatible saves while preserving original data on failure.
/// </summary>
public sealed class SaveSlotManager
{
    private readonly ISaveStorage _storage;
    public int CurrentFormatVersion { get; }
    public int MinSupportedFormatVersion { get; }
    public SaveFormat DefaultFormat { get; set; }

    public SaveSlotManager(
        ISaveStorage storage,
        int currentFormatVersion = 1,
        int minSupportedFormatVersion = 1,
        SaveFormat defaultFormat = SaveFormat.Json)
    {
        ArgumentNullException.ThrowIfNull(storage);
        if (currentFormatVersion <= 0)
            throw new ArgumentOutOfRangeException(nameof(currentFormatVersion));
        if (minSupportedFormatVersion <= 0 || minSupportedFormatVersion > currentFormatVersion)
            throw new ArgumentOutOfRangeException(nameof(minSupportedFormatVersion));

        _storage = storage;
        CurrentFormatVersion = currentFormatVersion;
        MinSupportedFormatVersion = minSupportedFormatVersion;
        DefaultFormat = defaultFormat;
    }

    public bool Exists(string slotId)
        => IsValidSlotId(slotId) && _storage.Exists(slotId);

    public IReadOnlyList<SaveSlotInfo> ListSlots()
    {
        IReadOnlyList<string> ids = _storage.ListSlotIds();
        var list = new List<SaveSlotInfo>(ids.Count);
        for (int i = 0; i < ids.Count; i++)
        {
            string id = ids[i];
            SaveStorageReadResult read = _storage.Read(id);
            if (read.Status != SaveStatus.Ok || read.Data == null)
                continue;

            SaveResult<SaveSlotInfo> header = SaveSerializer.ReadHeader(id, read.Data, read.FormatHint);
            if (header.IsOk && header.Value != null)
                list.Add(header.Value);
        }
        return list;
    }

    /// <summary>Creates a new save slot; returns <see cref="SaveStatus.InvalidSlot"/> if it already exists.</summary>
    public SaveResult<SaveSlotInfo> Create(string slotId, SavePayload payload, SaveFormat? format = null)
    {
        if (!IsValidSlotId(slotId))
            return SaveResult<SaveSlotInfo>.Fail(SaveStatus.InvalidSlot, $"Invalid slot id '{slotId}'.");
        if (_storage.Exists(slotId))
            return SaveResult<SaveSlotInfo>.Fail(SaveStatus.InvalidSlot, $"Save slot '{slotId}' already exists; use Save() to overwrite.");

        return Save(slotId, payload, format);
    }

    /// <summary>Creates or atomically overwrites <paramref name="slotId"/>.</summary>
    public SaveResult<SaveSlotInfo> Save(string slotId, SavePayload payload, SaveFormat? format = null)
    {
        if (!IsValidSlotId(slotId))
            return SaveResult<SaveSlotInfo>.Fail(SaveStatus.InvalidSlot, $"Invalid slot id '{slotId}'.");
        ArgumentNullException.ThrowIfNull(payload);

        SaveFormat targetFormat = format ?? DefaultFormat;
        payload.UpdatedAtUtcTicks = DateTime.UtcNow.Ticks;
        byte[] bytes = SaveSerializer.Serialize(payload, targetFormat, CurrentFormatVersion);

        SaveStatus status = _storage.Write(
            slotId,
            bytes,
            targetFormat,
            payload.DisplayName ?? string.Empty,
            CurrentFormatVersion,
            payload.UpdatedAtUtcTicks,
            out string error);

        if (status != SaveStatus.Ok)
            return SaveResult<SaveSlotInfo>.Fail(status, error);

        return SaveResult<SaveSlotInfo>.Ok(
            new SaveSlotInfo(slotId, payload.DisplayName ?? string.Empty, targetFormat, CurrentFormatVersion, payload.UpdatedAtUtcTicks, bytes.Length),
            CurrentFormatVersion);
    }

    /// <summary>Loads and verifies a save slot without modifying or deleting the original data on failure.</summary>
    public SaveResult<SavePayload> Load(string slotId)
    {
        if (!IsValidSlotId(slotId))
            return SaveResult<SavePayload>.Fail(SaveStatus.InvalidSlot, $"Invalid slot id '{slotId}'.");

        SaveStorageReadResult read = _storage.Read(slotId);
        if (read.Status != SaveStatus.Ok || read.Data == null)
            return SaveResult<SavePayload>.Fail(read.Status, read.Error);

        return SaveSerializer.Deserialize(read.Data, MinSupportedFormatVersion, CurrentFormatVersion, read.FormatHint);
    }

    public SaveStatus Delete(string slotId)
    {
        if (!IsValidSlotId(slotId))
            return SaveStatus.InvalidSlot;
        return _storage.Delete(slotId, out _);
    }

    private static bool IsValidSlotId(string? slotId)
    {
        if (string.IsNullOrWhiteSpace(slotId))
            return false;
        for (int i = 0; i < slotId.Length; i++)
        {
            char c = slotId[i];
            bool ok = (c >= 'a' && c <= 'z')
                || (c >= 'A' && c <= 'Z')
                || (c >= '0' && c <= '9')
                || c is '_' or '-' or '.';
            if (!ok) return false;
        }
        return !slotId.Contains("..", StringComparison.Ordinal);
    }
}
