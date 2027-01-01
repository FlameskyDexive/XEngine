// This file is part of the XEngine Game Engine (com.xengine.localsql package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

namespace XEngine.LocalSql;

/// <summary>Base directory mode when resolving a template database working path.</summary>
public enum LocalDatabasePathMode
{
    /// <summary>Resolve relative to <see cref="XEngine.Runtime.Application.PersistentDataPath"/>.</summary>
    RelativeToPersistentData = 0,
    /// <summary>Treat <see cref="LocalDatabaseDeployOptions.OverrideBasePath"/> as an OS-absolute directory path.</summary>
    Absolute = 1,
}

/// <summary>Options for deploying a project <c>.bytes</c> template database into a writable location.</summary>
public sealed class LocalDatabaseDeployOptions
{
    public string WorkingFileName { get; set; } = string.Empty;
    public string OverrideBasePath { get; set; } = string.Empty;
    public LocalDatabasePathMode PathMode { get; set; } = LocalDatabasePathMode.RelativeToPersistentData;
    /// <summary>
    /// When true, replaces an existing working file with the template bytes on open.
    /// Use only for static read-only configuration databases; dynamic player saves must leave this false.
    /// </summary>
    public bool OverwriteIfExists { get; set; }
}

/// <summary>Runtime configuration applied when opening a <see cref="LocalDatabase"/>.</summary>
public sealed class LocalDatabaseOptions
{
    public bool ReadOnly { get; set; }
    public bool CreateIfMissing { get; set; } = true;
    public bool EnableWal { get; set; } = true;
    public bool EnableForeignKeys { get; set; } = true;
    public int BusyTimeoutMs { get; set; } = 5000;
    public int CacheSizeKiB { get; set; } = 4096;
    public int PreparedStatementCacheCapacity { get; set; } = 64;
    public bool DebugTrace { get; set; }

    /// <summary>Optional whole-database encryption configuration (SQLite3 Multiple Ciphers).</summary>
    public SqlEncryptionOptions? Encryption { get; set; }

    /// <summary>Optional custom backend factory (used for tests or Web/WASM backends).</summary>
    public ILocalDatabaseBackend? CustomBackend { get; set; }
}
