// This file is part of the XEngine Game Engine (com.xengine.localsql package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.LocalSql;

/// <summary>
/// Resolves writable working-directory paths and atomically deploys <c>.bytes</c>
/// <see cref="TextAsset"/> template databases without ever mutating project assets.
/// </summary>
public static class LocalDatabasePathResolver
{
    public static string ResolveWorkingPath(string defaultFileName, LocalDatabaseDeployOptions? deployOptions)
    {
        if (string.IsNullOrWhiteSpace(defaultFileName))
            throw new ArgumentException("Database file name cannot be empty.", nameof(defaultFileName));

        string fileName = !string.IsNullOrWhiteSpace(deployOptions?.WorkingFileName)
            ? deployOptions.WorkingFileName.Trim()
            : defaultFileName.Trim();

        if (!fileName.Contains('.', StringComparison.Ordinal))
            fileName += ".db";

        string baseDir;
        if (deployOptions != null && !string.IsNullOrWhiteSpace(deployOptions.OverrideBasePath))
        {
            string overridePath = deployOptions.OverrideBasePath.Trim();
            baseDir = deployOptions.PathMode == LocalDatabasePathMode.Absolute
                ? Path.GetFullPath(overridePath)
                : Path.Combine(Application.PersistentDataPath, overridePath);
        }
        else
        {
            baseDir = Application.PersistentDataPath;
        }

        return Path.Combine(baseDir, fileName);
    }

    public static string DeployTemplate(TextAsset templateDatabase, LocalDatabaseDeployOptions? deployOptions = null)
    {
        ArgumentNullException.ThrowIfNull(templateDatabase);
        string fallbackName = string.IsNullOrWhiteSpace(templateDatabase.Name) ? "database.db" : templateDatabase.Name;
        string workingPath = ResolveWorkingPath(fallbackName, deployOptions);

        bool shouldWrite = (deployOptions?.OverwriteIfExists == true) || !File.Exists(workingPath);
        if (!shouldWrite)
            return workingPath;

        string? directory = Path.GetDirectoryName(workingPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        // Atomic write via temp file so a crash or kill never leaves a half-copied database.
        string tempPath = workingPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            byte[] bytes = templateDatabase.Bytes;
            using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (bytes.Length > 0)
                    fs.Write(bytes, 0, bytes.Length);
                fs.Flush(flushToDisk: true);
            }
            File.Move(tempPath, workingPath, overwrite: true);

            // Clear stale WAL/SHM sidecars if overwriting an existing DB.
            TryDeleteSidecar(workingPath + "-wal");
            TryDeleteSidecar(workingPath + "-shm");
        }
        catch
        {
            TryDeleteSidecar(tempPath);
            throw;
        }

        return workingPath;
    }

    private static void TryDeleteSidecar(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Best-effort cleanup.
        }
    }
}
