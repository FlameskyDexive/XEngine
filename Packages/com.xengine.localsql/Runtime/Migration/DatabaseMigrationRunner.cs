// This file is part of the XEngine Game Engine (com.xengine.localsql package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;

namespace XEngine.LocalSql;

/// <summary>A single ordered schema/data migration step tracked via <c>PRAGMA user_version</c>.</summary>
public interface IDatabaseMigration
{
    int TargetVersion { get; }
    void Apply(LocalDatabase database);
}

/// <summary>
/// Applies ordered <see cref="IDatabaseMigration"/> steps inside per-step transactions.
/// Optionally creates an encrypted-safe <c>.bak</c> copy before applying pending migrations.
/// </summary>
public static class DatabaseMigrationRunner
{
    public static int MigrateToLatest(
        LocalDatabase database,
        IReadOnlyList<IDatabaseMigration> migrations,
        bool createBackupBeforeUpgrade = true)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(migrations);

        int currentVersion = database.UserVersion;
        var sorted = new List<IDatabaseMigration>(migrations.Count);
        for (int i = 0; i < migrations.Count; i++)
        {
            if (migrations[i] != null)
                sorted.Add(migrations[i]);
        }
        sorted.Sort(static (a, b) => a.TargetVersion.CompareTo(b.TargetVersion));

        int pendingCount = 0;
        for (int i = 0; i < sorted.Count; i++)
        {
            if (sorted[i].TargetVersion > currentVersion)
                pendingCount++;
        }
        if (pendingCount == 0)
            return 0;

        if (createBackupBeforeUpgrade &&
            !string.Equals(database.WorkingPath, ":memory:", StringComparison.Ordinal) &&
            File.Exists(database.WorkingPath))
        {
            string backupPath = database.WorkingPath + ".v" + currentVersion + ".bak";
            File.Copy(database.WorkingPath, backupPath, overwrite: true);
        }

        int applied = 0;
        for (int i = 0; i < sorted.Count; i++)
        {
            IDatabaseMigration migration = sorted[i];
            if (migration.TargetVersion <= currentVersion)
                continue;

            database.RunInTransaction(() =>
            {
                migration.Apply(database);
                database.UserVersion = migration.TargetVersion;
            });
            currentVersion = migration.TargetVersion;
            applied++;
        }

        return applied;
    }
}
