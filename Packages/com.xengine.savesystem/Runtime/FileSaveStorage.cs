// This file is part of the XEngine Game Engine (com.xengine.savesystem package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;

namespace XEngine.SaveSystem;

/// <summary>
/// Cross-platform, zero-native-dependency file-backed <see cref="ISaveStorage"/>.
/// Uses temp-file writes plus atomic move/replace so interrupted writes cannot corrupt existing slots.
/// </summary>
public sealed class FileSaveStorage : ISaveStorage
{
    public const string FileExtension = ".sav";
    private readonly string _rootDir;

    public string RootDirectory => _rootDir;

    public FileSaveStorage(string rootDirectory)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory))
            throw new ArgumentException("Root directory cannot be empty.", nameof(rootDirectory));
        _rootDir = Path.GetFullPath(rootDirectory);
    }

    public string GetSlotPath(string slotId) => Path.Combine(_rootDir, slotId + FileExtension);

    public bool Exists(string slotId) => File.Exists(GetSlotPath(slotId));

    public IReadOnlyList<string> ListSlotIds()
    {
        if (!Directory.Exists(_rootDir))
            return Array.Empty<string>();

        string[] files = Directory.GetFiles(_rootDir, "*" + FileExtension, SearchOption.TopDirectoryOnly);
        var ids = new List<string>(files.Length);
        for (int i = 0; i < files.Length; i++)
            ids.Add(Path.GetFileNameWithoutExtension(files[i]));
        ids.Sort(StringComparer.Ordinal);
        return ids;
    }

    public SaveStatus Write(
        string slotId,
        byte[] data,
        SaveFormat format,
        string displayName,
        int formatVersion,
        long updatedAtUtcTicks,
        out string error)
    {
        error = string.Empty;
        string targetPath = GetSlotPath(slotId);
        string tempPath = targetPath + ".tmp";
        try
        {
            Directory.CreateDirectory(_rootDir);
            using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fs.Write(data, 0, data.Length);
                fs.Flush(flushToDisk: true);
            }

            File.Move(tempPath, targetPath, overwrite: true);
            return SaveStatus.Ok;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            error = ex.Message;
            return SaveStatus.IoError;
        }
    }

    public SaveStorageReadResult Read(string slotId)
    {
        string path = GetSlotPath(slotId);
        if (!File.Exists(path))
            return SaveStorageReadResult.Fail(SaveStatus.NotFound, $"Save slot '{slotId}' does not exist.");

        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            return SaveStorageReadResult.Ok(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return SaveStorageReadResult.Fail(SaveStatus.IoError, ex.Message);
        }
    }

    public SaveStatus Delete(string slotId, out string error)
    {
        error = string.Empty;
        string path = GetSlotPath(slotId);
        if (!File.Exists(path))
        {
            error = $"Save slot '{slotId}' does not exist.";
            return SaveStatus.NotFound;
        }

        try
        {
            File.Delete(path);
            return SaveStatus.Ok;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
            return SaveStatus.IoError;
        }
    }
}
