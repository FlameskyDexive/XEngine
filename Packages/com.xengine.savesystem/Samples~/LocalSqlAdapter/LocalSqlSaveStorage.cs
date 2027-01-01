// This file is part of the XEngine Game Engine (com.xengine.savesystem package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.LocalSql;

namespace XEngine.SaveSystem.LocalSql;

/// <summary>
/// Optional <see cref="ISaveStorage"/> adapter backed by <c>com.xengine.localsql</c> (<see cref="LocalDatabase"/>).
/// Enables ACID transactional slot writes, optional SQLite3 Multiple Ciphers whole-database encryption,
/// and inspection through <c>LocalSqlBrowserWindow</c>.
/// </summary>
public sealed class LocalSqlSaveStorage : ISaveStorage
{
    private readonly LocalDatabase _db;
    private readonly string _tableName;

    public LocalSqlSaveStorage(LocalDatabase database, string tableName = "save_slots")
    {
        ArgumentNullException.ThrowIfNull(database);
        if (string.IsNullOrWhiteSpace(tableName))
            throw new ArgumentException("Table name cannot be empty.", nameof(tableName));

        _db = database;
        _tableName = tableName;
        EnsureSchema();
    }

    public void EnsureSchema()
    {
        _db.Execute($"""
            CREATE TABLE IF NOT EXISTS "{_tableName}" (
                slot_id TEXT PRIMARY KEY,
                format INTEGER NOT NULL,
                format_version INTEGER NOT NULL,
                display_name TEXT NOT NULL,
                updated_at_ticks INTEGER NOT NULL,
                data BLOB NOT NULL
            );
            """);
    }

    public bool Exists(string slotId)
    {
        long count = _db.ExecuteScalar<long>($"SELECT COUNT(1) FROM \"{_tableName}\" WHERE slot_id = ?;", slotId);
        return count > 0;
    }

    public IReadOnlyList<string> ListSlotIds()
    {
        SqlResultTable table = _db.QueryTable($"SELECT slot_id FROM \"{_tableName}\" ORDER BY slot_id ASC;");
        var ids = new List<string>(table.RowCount);
        for (int i = 0; i < table.RowCount; i++)
            ids.Add(table.Rows[i][0].AsString());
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
        try
        {
            _db.RunInTransaction(() =>
            {
                _db.Execute($"""
                    INSERT INTO "{_tableName}" (slot_id, format, format_version, display_name, updated_at_ticks, data)
                    VALUES (?, ?, ?, ?, ?, ?)
                    ON CONFLICT(slot_id) DO UPDATE SET
                        format = excluded.format,
                        format_version = excluded.format_version,
                        display_name = excluded.display_name,
                        updated_at_ticks = excluded.updated_at_ticks,
                        data = excluded.data;
                    """,
                    slotId,
                    (int)format,
                    formatVersion,
                    displayName ?? string.Empty,
                    updatedAtUtcTicks,
                    data);
            });
            return SaveStatus.Ok;
        }
        catch (SqlException ex)
        {
            error = ex.Message;
            return SaveStatus.IoError;
        }
    }

    public SaveStorageReadResult Read(string slotId)
    {
        try
        {
            SqlResultTable table = _db.QueryTable(
                $"SELECT format, data FROM \"{_tableName}\" WHERE slot_id = ?;", slotId);
            if (table.RowCount == 0)
                return SaveStorageReadResult.Fail(SaveStatus.NotFound, $"Save slot '{slotId}' does not exist.");

            SqlRow row = table.Rows[0];
            var hint = (SaveFormat)row[0].AsInt32();
            byte[]? bytes = row[1].AsBytes();
            if (bytes == null)
                return SaveStorageReadResult.Fail(SaveStatus.Corrupted, $"Save slot '{slotId}' has NULL payload.");

            return SaveStorageReadResult.Ok(bytes, hint);
        }
        catch (SqlException ex)
        {
            return SaveStorageReadResult.Fail(SaveStatus.IoError, ex.Message);
        }
    }

    public SaveStatus Delete(string slotId, out string error)
    {
        error = string.Empty;
        try
        {
            SqlExecutionResult result = _db.Execute($"DELETE FROM \"{_tableName}\" WHERE slot_id = ?;", slotId);
            if (result.AffectedRows == 0)
            {
                error = $"Save slot '{slotId}' does not exist.";
                return SaveStatus.NotFound;
            }
            return SaveStatus.Ok;
        }
        catch (SqlException ex)
        {
            error = ex.Message;
            return SaveStatus.IoError;
        }
    }
}
