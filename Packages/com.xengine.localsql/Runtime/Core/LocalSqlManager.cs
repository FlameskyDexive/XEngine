// This file is part of the XEngine Game Engine (com.xengine.localsql package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.LocalSql;

/// <summary>
/// Scene component managing one <see cref="LocalDatabase"/> instance deployed from a
/// <c>.bytes</c> <see cref="TextAsset"/> template (or opened directly by working filename).
/// Multiple managers may coexist in a scene to separate static read-only configuration databases
/// from dynamic player save databases.
/// </summary>
public sealed class LocalSqlManager : MonoBehaviour
{
    private static readonly object s_registryLock = new();
    private static readonly List<LocalSqlManager> s_activeManagers = new();

    public TextAsset? DatabaseAsset;
    public string OverrideBasePath = string.Empty;
    public LocalDatabasePathMode PathMode = LocalDatabasePathMode.RelativeToPersistentData;
    public bool ChangeWorkingName;
    public string WorkingName = string.Empty;
    public bool OverwriteIfExists;
    public bool EnableWal = true;
    public bool EnableForeignKeys = true;
    public int BusyTimeoutMs = 5000;
    public bool DebugTrace;
    public bool AutoOpenOnStart = true;

    /// <summary>
    /// Runtime callback supplying whole-database encryption options without storing plain
    /// passphrases inside serialized scene files.
    /// </summary>
    [NonSerialized]
    public Func<SqlEncryptionOptions?>? EncryptionKeyProvider;

    private LocalDatabase? _database;

    public LocalDatabase? Database => _database;
    public bool IsDatabaseOpen => _database != null && _database.IsOpen;

    public string ResolveWorkingPath()
    {
        string defaultName = DatabaseAsset is not null && !string.IsNullOrWhiteSpace(DatabaseAsset.Name)
            ? DatabaseAsset.Name
            : (string.IsNullOrWhiteSpace(WorkingName) ? "local.db" : WorkingName);

        var deploy = new LocalDatabaseDeployOptions
        {
            WorkingFileName = ChangeWorkingName ? WorkingName : string.Empty,
            OverrideBasePath = OverrideBasePath,
            PathMode = PathMode,
            OverwriteIfExists = OverwriteIfExists,
        };
        return LocalDatabasePathResolver.ResolveWorkingPath(defaultName, deploy);
    }

    public override void OnAddedToScene()
    {
        base.OnAddedToScene();
        if (AutoOpenOnStart && Application.IsPlaying && (DatabaseAsset is not null || (ChangeWorkingName && !string.IsNullOrWhiteSpace(WorkingName))))
            Open();
    }

    public LocalDatabase Open(SqlEncryptionOptions? encryptionOverride = null)
    {
        Close();

        var deploy = new LocalDatabaseDeployOptions
        {
            WorkingFileName = ChangeWorkingName ? WorkingName : string.Empty,
            OverrideBasePath = OverrideBasePath,
            PathMode = PathMode,
            OverwriteIfExists = OverwriteIfExists,
        };

        var options = new LocalDatabaseOptions
        {
            EnableWal = EnableWal,
            EnableForeignKeys = EnableForeignKeys,
            BusyTimeoutMs = BusyTimeoutMs,
            DebugTrace = DebugTrace,
            Encryption = encryptionOverride ?? EncryptionKeyProvider?.Invoke(),
        };

        _database = DatabaseAsset is not null
            ? LocalDatabase.OpenFromTemplate(DatabaseAsset, deploy, options)
            : LocalDatabase.Open(ResolveWorkingPath(), options);

        lock (s_registryLock)
        {
            if (!s_activeManagers.Contains(this))
                s_activeManagers.Add(this);
        }
        return _database;
    }

    public void Close()
    {
        LocalDatabase? db = _database;
        _database = null;
        if (db != null)
            db.Dispose();

        lock (s_registryLock)
            s_activeManagers.Remove(this);
    }

    public override void OnRemovedFromScene()
    {
        Close();
        base.OnRemovedFromScene();
    }

    public override void OnApplicationQuit()
    {
        Close();
        base.OnApplicationQuit();
    }

    [OnAssemblyUnload]
    internal static void CloseAllOnAssemblyUnload()
    {
        List<LocalSqlManager> snapshot;
        lock (s_registryLock)
        {
            snapshot = new List<LocalSqlManager>(s_activeManagers);
            s_activeManagers.Clear();
        }
        for (int i = 0; i < snapshot.Count; i++)
        {
            try { snapshot[i].Close(); }
            catch { /* teardown safety */ }
        }
    }
}
