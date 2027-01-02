// This file is part of the XEngine Game Engine (com.xengine.localsql package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using XEngine.LocalSql.Native;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.LocalSql;

/// <summary>
/// Thread-safe SQLite3 Multiple Ciphers connection providing whole-database encryption,
/// prepared-statement caching, transactions/savepoints, ATTACH DATABASE, FTS5/R-Tree/JSON,
/// dual-track ORM mapping, and <c>XTask</c> async helpers.
/// </summary>
public sealed partial class LocalDatabase : IDisposable
{
    private readonly object _gate = new();
    private readonly ILocalDatabaseBackend _backend;
    private SqlEncryptionOptions? _currentEncryption;
    private int _transactionDepth;
    private bool _disposed;

    public string WorkingPath { get; }
    public bool DebugTrace { get; set; }
    public bool IsOpen => !_disposed && _backend.IsOpen;
    public bool IsInTransaction { get { lock (_gate) return _transactionDepth > 0; } }

    /// <summary>SQLite engine version string (e.g. <c>3.54.1</c>).</summary>
    public string LibraryVersion { get { lock (_gate) return _backend.GetLibraryVersion(); } }

    /// <summary>SQLite3 Multiple Ciphers version string (e.g. <c>SQLite3 Multiple Ciphers 2.8.0</c>).</summary>
    public string CipherVersion { get { lock (_gate) return _backend.GetCipherVersion(); } }

    /// <summary>Gets or sets the schema version stored in <c>PRAGMA user_version</c>.</summary>
    public int UserVersion
    {
        get => ExecuteScalar<int>("PRAGMA user_version;");
        set => Execute($"PRAGMA user_version = {value.ToString(CultureInfo.InvariantCulture)};");
    }

    private LocalDatabase(string workingPath, ILocalDatabaseBackend backend, bool debugTrace, SqlEncryptionOptions? encryption)
    {
        WorkingPath = workingPath;
        _backend = backend;
        DebugTrace = debugTrace;
        _currentEncryption = CloneEncryption(encryption);
    }

    public static LocalDatabase Open(string filePath, LocalDatabaseOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("Database file path cannot be empty.", nameof(filePath));

        LocalDatabaseOptions resolvedOptions = options ?? new LocalDatabaseOptions();
        ILocalDatabaseBackend backend = resolvedOptions.CustomBackend ?? new SqliteMcNativeBackend();
        backend.Open(filePath, resolvedOptions);
        return new LocalDatabase(filePath, backend, resolvedOptions.DebugTrace, resolvedOptions.Encryption);
    }

    public static LocalDatabase OpenInMemory(LocalDatabaseOptions? options = null)
    {
        LocalDatabaseOptions resolvedOptions = options ?? new LocalDatabaseOptions { EnableWal = false };
        resolvedOptions.EnableWal = false;
        return Open(":memory:", resolvedOptions);
    }

    public static LocalDatabase OpenFromTemplate(
        TextAsset templateDatabase,
        LocalDatabaseDeployOptions? deployOptions = null,
        LocalDatabaseOptions? databaseOptions = null)
    {
        string workingPath = LocalDatabasePathResolver.DeployTemplate(templateDatabase, deployOptions);
        return Open(workingPath, databaseOptions);
    }

    // ================================================================
    //  Raw SQL Execution & Tabular Queries
    // ================================================================

    public SqlExecutionResult Execute(string sql, params object?[] args)
        => Execute(sql, (IReadOnlyList<object?>)(args ?? Array.Empty<object?>()));

    public SqlExecutionResult Execute(string sql, IReadOnlyList<object?> args)
    {
        lock (_gate)
        {
            EnsureOpen();
            Trace(sql);

            if (args == null || args.Count == 0)
            {
                SqliteResultCode rc = _backend.ExecuteNonQuery(sql, out string err);
                if (rc != SqliteResultCode.Ok)
                    throw new SqlException(rc, $"SQL execution failed: {err}\nSQL: {sql}", _backend.LastExtendedErrorCode);
                return new SqlExecutionResult(rc, 0, _backend.Changes, _backend.LastInsertRowId, string.Empty);
            }

            ISqlStatement stmt = _backend.RentStatement(sql);
            try
            {
                BindPositionalParameters(stmt, args);
                SqliteResultCode stepRc = stmt.Step();
                while (stepRc == SqliteResultCode.Row)
                    stepRc = stmt.Step();

                if (stepRc != SqliteResultCode.Done && stepRc != SqliteResultCode.Ok)
                    throw new SqlException(stepRc, $"SQL execution failed: {_backend.LastErrorMessage}\nSQL: {sql}", _backend.LastExtendedErrorCode);

                return new SqlExecutionResult(SqliteResultCode.Ok, 0, _backend.Changes, _backend.LastInsertRowId, string.Empty);
            }
            finally
            {
                _backend.ReturnStatement(sql, stmt);
            }
        }
    }

    public SqlExecutionResult ExecuteWithResults(
        string sql,
        out SqliteResultCode resultCode,
        out string errorMessage,
        params object?[] args)
    {
        try
        {
            SqlExecutionResult result = Execute(sql, args);
            resultCode = result.ResultCode;
            errorMessage = string.Empty;
            return result;
        }
        catch (SqlException ex)
        {
            resultCode = ex.ResultCode;
            errorMessage = ex.Message;
            return new SqlExecutionResult(ex.ResultCode, ex.ExtendedResultCode, 0, 0, ex.Message);
        }
    }

    public T? ExecuteScalar<T>(string sql, params object?[] args)
        => ExecuteScalar<T>(sql, (IReadOnlyList<object?>)(args ?? Array.Empty<object?>()));

    public T? ExecuteScalar<T>(string sql, IReadOnlyList<object?> args)
    {
        lock (_gate)
        {
            EnsureOpen();
            Trace(sql);
            ISqlStatement stmt = _backend.RentStatement(sql);
            try
            {
                if (args != null && args.Count > 0)
                    BindPositionalParameters(stmt, args);

                SqliteResultCode rc = stmt.Step();
                if (rc == SqliteResultCode.Done)
                    return default;
                if (rc != SqliteResultCode.Row)
                    throw new SqlException(rc, $"SQL scalar query failed: {_backend.LastErrorMessage}\nSQL: {sql}", _backend.LastExtendedErrorCode);

                return ConvertColumnValue<T>(stmt, 0);
            }
            finally
            {
                _backend.ReturnStatement(sql, stmt);
            }
        }
    }

    /// <summary>Executes a query and returns a lightweight System.Data-free <see cref="SqlResultTable"/>.</summary>
    public SqlResultTable QueryTable(string sql, params object?[] args)
        => QueryTable(sql, (IReadOnlyList<object?>)(args ?? Array.Empty<object?>()));

    public SqlResultTable QueryTable(string sql, IReadOnlyList<object?> args)
    {
        lock (_gate)
        {
            EnsureOpen();
            Trace(sql);
            ISqlStatement stmt = _backend.RentStatement(sql);
            try
            {
                if (args != null && args.Count > 0)
                    BindPositionalParameters(stmt, args);

                int colCount = stmt.ColumnCount;
                string[] columns = new string[colCount];
                var columnMap = new Dictionary<string, int>(colCount, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < colCount; i++)
                {
                    string name = stmt.GetColumnName(i);
                    columns[i] = name;
                    if (!columnMap.ContainsKey(name))
                        columnMap[name] = i;
                }

                var rows = new List<SqlRow>();
                while (true)
                {
                    SqliteResultCode rc = stmt.Step();
                    if (rc == SqliteResultCode.Done)
                        break;
                    if (rc != SqliteResultCode.Row)
                        throw new SqlException(rc, $"SQL query failed: {_backend.LastErrorMessage}\nSQL: {sql}", _backend.LastExtendedErrorCode);

                    var values = new SqlValue[colCount];
                    for (int i = 0; i < colCount; i++)
                    {
                        values[i] = stmt.GetColumnKind(i) switch
                        {
                            SqlValueKind.Integer => SqlValue.FromInt64(stmt.GetInt64(i)),
                            SqlValueKind.Real => SqlValue.FromDouble(stmt.GetDouble(i)),
                            SqlValueKind.Text => SqlValue.FromText(stmt.GetText(i)),
                            SqlValueKind.Blob => SqlValue.FromBlob(stmt.GetBlob(i)),
                            _ => SqlValue.Null,
                        };
                    }
                    rows.Add(new SqlRow(values, columnMap));
                }

                return new SqlResultTable(columns, rows, columnMap);
            }
            finally
            {
                _backend.ReturnStatement(sql, stmt);
            }
        }
    }

    // ================================================================
    //  Encryption, Rekey, Export & Multi-DB Attach
    // ================================================================

    /// <summary>Encrypts a plaintext DB, rotates passphrase/cipher on an encrypted DB, or decrypts when passed null.</summary>
    public void Rekey(SqlEncryptionOptions? newEncryption)
    {
        lock (_gate)
        {
            EnsureOpen();
            _backend.Rekey(newEncryption);
            _currentEncryption = CloneEncryption(newEncryption);
        }
    }

    /// <summary>
    /// Exports the current <c>main</c> database to <paramref name="targetFilePath"/> using optional
    /// target encryption settings (ideal for encrypting plaintext <c>.bytes</c> templates offline,
    /// rotating ciphers, or producing decrypted backups).
    /// </summary>
    public void ExportEncrypted(string targetFilePath, SqlEncryptionOptions? targetEncryption)
    {
        if (string.IsNullOrWhiteSpace(targetFilePath))
            throw new ArgumentException("Target file path cannot be empty.", nameof(targetFilePath));

        lock (_gate)
        {
            EnsureOpen();
            string fullTarget = Path.GetFullPath(targetFilePath);
            string? dir = Path.GetDirectoryName(fullTarget);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            string tempPath = fullTarget + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                string escapedTemp = tempPath.Replace("'", "''", StringComparison.Ordinal);
                Execute($"VACUUM INTO '{escapedTemp}';");

                using (LocalDatabase copy = Open(tempPath, new LocalDatabaseOptions
                {
                    EnableWal = false,
                    EnableForeignKeys = false,
                    Encryption = _currentEncryption,
                }))
                {
                    copy.Rekey(targetEncryption);
                }

                File.Move(tempPath, fullTarget, overwrite: true);
                TryDeleteFile(fullTarget + "-wal");
                TryDeleteFile(fullTarget + "-shm");
            }
            catch
            {
                TryDeleteFile(tempPath);
                TryDeleteFile(tempPath + "-wal");
                TryDeleteFile(tempPath + "-shm");
                throw;
            }
        }
    }

    private static SqlEncryptionOptions? CloneEncryption(SqlEncryptionOptions? source)
    {
        if (source == null || !source.HasKey)
            return null;
        byte[]? rawCopy = null;
        if (source.RawKey != null && source.RawKey.Length > 0)
        {
            rawCopy = new byte[source.RawKey.Length];
            Buffer.BlockCopy(source.RawKey, 0, rawCopy, 0, source.RawKey.Length);
        }
        return new SqlEncryptionOptions
        {
            Passphrase = source.Passphrase,
            RawKey = rawCopy,
            Algorithm = source.Algorithm,
            SqlCipherLegacy = source.SqlCipherLegacy,
            KdfIterations = source.KdfIterations,
        };
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    public SqlExecutionResult AttachDatabase(string alias, string filePath, SqlEncryptionOptions? encryption = null)
    {
        if (string.IsNullOrWhiteSpace(alias))
            throw new ArgumentException("Database alias cannot be empty.", nameof(alias));
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("Database file path cannot be empty.", nameof(filePath));

        lock (_gate)
        {
            EnsureOpen();
            _backend.ClearStatementCache();
            string sql = BuildAttachSql(alias, filePath, encryption);
            Trace($"ATTACH DATABASE '{filePath}' AS {alias}");
            SqliteResultCode rc = _backend.ExecuteNonQuery(sql, out string err);
            if (rc != SqliteResultCode.Ok)
                throw new SqlException(rc, $"Failed to attach database '{alias}': {err}", _backend.LastExtendedErrorCode);
            return SqlExecutionResult.Ok();
        }
    }

    public SqlExecutionResult AttachTemplateDatabase(
        string alias,
        TextAsset templateDatabase,
        LocalDatabaseDeployOptions? deployOptions = null,
        SqlEncryptionOptions? encryption = null)
    {
        string path = LocalDatabasePathResolver.DeployTemplate(templateDatabase, deployOptions);
        return AttachDatabase(alias, path, encryption);
    }

    public SqlExecutionResult DetachDatabase(string alias)
    {
        if (string.IsNullOrWhiteSpace(alias))
            throw new ArgumentException("Database alias cannot be empty.", nameof(alias));

        lock (_gate)
        {
            EnsureOpen();
            _backend.ClearStatementCache();
            return Execute($"DETACH DATABASE {QuoteIdentifier(alias)};");
        }
    }

    // ================================================================
    //  Transactions & Savepoints
    // ================================================================

    public void BeginTransaction()
    {
        lock (_gate)
        {
            EnsureOpen();
            if (_transactionDepth == 0)
            {
                Execute("BEGIN IMMEDIATE;");
                _transactionDepth = 1;
            }
            else
            {
                int sp = _transactionDepth;
                Execute($"SAVEPOINT _xe_sp_{sp.ToString(CultureInfo.InvariantCulture)};");
                _transactionDepth++;
            }
        }
    }

    public void Commit()
    {
        lock (_gate)
        {
            EnsureOpen();
            if (_transactionDepth <= 0)
                throw new InvalidOperationException("No active transaction to commit.");

            if (_transactionDepth == 1)
            {
                Execute("COMMIT;");
                _transactionDepth = 0;
            }
            else
            {
                _transactionDepth--;
                Execute($"RELEASE SAVEPOINT _xe_sp_{_transactionDepth.ToString(CultureInfo.InvariantCulture)};");
            }
        }
    }

    public void Rollback()
    {
        lock (_gate)
        {
            EnsureOpen();
            if (_transactionDepth <= 0)
                return;

            if (_transactionDepth == 1)
            {
                Execute("ROLLBACK;");
                _transactionDepth = 0;
            }
            else
            {
                _transactionDepth--;
                string name = "_xe_sp_" + _transactionDepth.ToString(CultureInfo.InvariantCulture);
                Execute($"ROLLBACK TO SAVEPOINT {name};");
                Execute($"RELEASE SAVEPOINT {name};");
            }
        }
    }

    public void RunInTransaction(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        lock (_gate)
        {
            BeginTransaction();
            try
            {
                action();
                Commit();
            }
            catch
            {
                Rollback();
                throw;
            }
        }
    }

    public T RunInTransaction<T>(Func<T> func)
    {
        ArgumentNullException.ThrowIfNull(func);
        lock (_gate)
        {
            BeginTransaction();
            try
            {
                T value = func();
                Commit();
                return value;
            }
            catch
            {
                Rollback();
                throw;
            }
        }
    }

    // ================================================================
    //  Maintenance & Introspection
    // ================================================================

    public SqlExecutionResult Vacuum() => Execute("VACUUM;");

    public bool IntegrityCheck(out string details)
    {
        SqlResultTable table = QueryTable("PRAGMA integrity_check;");
        if (table.RowCount == 1 && table.ColumnCount >= 1)
        {
            string msg = table.Rows[0][0].AsString();
            details = msg;
            return string.Equals(msg, "ok", StringComparison.OrdinalIgnoreCase);
        }

        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < table.RowCount; i++)
        {
            if (i > 0) sb.AppendLine();
            sb.Append(table.Rows[i][0].AsString());
        }
        details = sb.ToString();
        return false;
    }

    public List<string> GetTableNames()
    {
        SqlResultTable table = QueryTable(
            "SELECT name FROM sqlite_master WHERE type IN ('table', 'view') AND name NOT LIKE 'sqlite_%' ORDER BY name;");
        var result = new List<string>(table.RowCount);
        for (int i = 0; i < table.RowCount; i++)
            result.Add(table.Rows[i][0].AsString());
        return result;
    }

    // ================================================================
    //  ORM CRUD
    // ================================================================

    public SqlExecutionResult CreateTable<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] T>()
    {
        ISqlTableDescriptor<T> desc = SqlMapperRegistry.GetDescriptor<T>();
        lock (_gate)
        {
            EnsureOpen();
            string createSql = SqlSchemaBuilder.BuildCreateTableSql(desc);
            SqlExecutionResult result = Execute(createSql);
            List<string> indexSqls = SqlSchemaBuilder.BuildCreateIndexSqls(desc);
            for (int i = 0; i < indexSqls.Count; i++)
                Execute(indexSqls[i]);
            return result;
        }
    }

    public SqlExecutionResult DropTable<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] T>()
    {
        ISqlTableDescriptor<T> desc = SqlMapperRegistry.GetDescriptor<T>();
        return Execute($"DROP TABLE IF EXISTS {QuoteIdentifier(desc.TableName)};");
    }

    public SqlExecutionResult Insert<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] T>(T item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return InsertInternal(item, replace: false);
    }

    public SqlExecutionResult InsertOrReplace<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] T>(T item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return InsertInternal(item, replace: true);
    }

    private SqlExecutionResult InsertInternal<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] T>(T item, bool replace)
    {
        ISqlTableDescriptor<T> desc = SqlMapperRegistry.GetDescriptor<T>();
        string sql = SqlSchemaBuilder.BuildInsertSql(desc, replace);
        lock (_gate)
        {
            EnsureOpen();
            Trace(sql);
            ISqlStatement stmt = _backend.RentStatement(sql);
            try
            {
                desc.BindInsertParameters(stmt, item);
                SqliteResultCode rc = stmt.Step();
                if (rc != SqliteResultCode.Done && rc != SqliteResultCode.Ok)
                    throw new SqlException(rc, $"Insert failed for '{desc.TableName}': {_backend.LastErrorMessage}", _backend.LastExtendedErrorCode);

                long rowId = _backend.LastInsertRowId;
                if (desc.IsPrimaryKeyAutoIncrement)
                    desc.SetPrimaryKey(item, rowId);
                return new SqlExecutionResult(SqliteResultCode.Ok, 0, _backend.Changes, rowId, string.Empty);
            }
            finally
            {
                _backend.ReturnStatement(sql, stmt);
            }
        }
    }

    public SqlExecutionResult InsertAll<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] T>(IReadOnlyList<T> items, bool replace = false)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
            return SqlExecutionResult.Ok();

        ISqlTableDescriptor<T> desc = SqlMapperRegistry.GetDescriptor<T>();
        string sql = SqlSchemaBuilder.BuildInsertSql(desc, replace);
        lock (_gate)
        {
            EnsureOpen();
            int totalAffected = 0;
            long lastRowId = 0;
            RunInTransaction(() =>
            {
                ISqlStatement stmt = _backend.RentStatement(sql);
                try
                {
                    for (int i = 0; i < items.Count; i++)
                    {
                        stmt.Reset();
                        stmt.ClearBindings();
                        T item = items[i];
                        desc.BindInsertParameters(stmt, item);
                        SqliteResultCode rc = stmt.Step();
                        if (rc != SqliteResultCode.Done && rc != SqliteResultCode.Ok)
                            throw new SqlException(rc, $"InsertAll failed for '{desc.TableName}' at index {i}: {_backend.LastErrorMessage}", _backend.LastExtendedErrorCode);

                        lastRowId = _backend.LastInsertRowId;
                        totalAffected += _backend.Changes;
                        if (desc.IsPrimaryKeyAutoIncrement)
                            desc.SetPrimaryKey(item, lastRowId);
                    }
                }
                finally
                {
                    _backend.ReturnStatement(sql, stmt);
                }
            });
            return new SqlExecutionResult(SqliteResultCode.Ok, 0, totalAffected, lastRowId, string.Empty);
        }
    }

    public SqlExecutionResult UpdateTable<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] T>(T item)
    {
        ArgumentNullException.ThrowIfNull(item);
        ISqlTableDescriptor<T> desc = SqlMapperRegistry.GetDescriptor<T>();
        string sql = SqlSchemaBuilder.BuildUpdateSql(desc);
        lock (_gate)
        {
            EnsureOpen();
            Trace(sql);
            ISqlStatement stmt = _backend.RentStatement(sql);
            try
            {
                desc.BindUpdateParameters(stmt, item);
                SqliteResultCode rc = stmt.Step();
                if (rc != SqliteResultCode.Done && rc != SqliteResultCode.Ok)
                    throw new SqlException(rc, $"Update failed for '{desc.TableName}': {_backend.LastErrorMessage}", _backend.LastExtendedErrorCode);
                return new SqlExecutionResult(SqliteResultCode.Ok, 0, _backend.Changes, _backend.LastInsertRowId, string.Empty);
            }
            finally
            {
                _backend.ReturnStatement(sql, stmt);
            }
        }
    }

    public SqlExecutionResult UpdateAll<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] T>(IReadOnlyList<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
            return SqlExecutionResult.Ok();

        ISqlTableDescriptor<T> desc = SqlMapperRegistry.GetDescriptor<T>();
        string sql = SqlSchemaBuilder.BuildUpdateSql(desc);
        lock (_gate)
        {
            EnsureOpen();
            int totalAffected = 0;
            RunInTransaction(() =>
            {
                ISqlStatement stmt = _backend.RentStatement(sql);
                try
                {
                    for (int i = 0; i < items.Count; i++)
                    {
                        stmt.Reset();
                        stmt.ClearBindings();
                        desc.BindUpdateParameters(stmt, items[i]);
                        SqliteResultCode rc = stmt.Step();
                        if (rc != SqliteResultCode.Done && rc != SqliteResultCode.Ok)
                            throw new SqlException(rc, $"UpdateAll failed for '{desc.TableName}' at index {i}: {_backend.LastErrorMessage}", _backend.LastExtendedErrorCode);
                        totalAffected += _backend.Changes;
                    }
                }
                finally
                {
                    _backend.ReturnStatement(sql, stmt);
                }
            });
            return new SqlExecutionResult(SqliteResultCode.Ok, 0, totalAffected, _backend.LastInsertRowId, string.Empty);
        }
    }

    public SqlExecutionResult Delete<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] T>(T item)
    {
        ArgumentNullException.ThrowIfNull(item);
        ISqlTableDescriptor<T> desc = SqlMapperRegistry.GetDescriptor<T>();
        object? pk = desc.GetPrimaryKey(item);
        if (pk is null)
            throw new InvalidOperationException($"Type '{typeof(T).Name}' has no primary key value set for Delete.");
        return DeleteByKey<T>(pk);
    }

    public SqlExecutionResult DeleteByKey<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] T>(object primaryKey)
    {
        ArgumentNullException.ThrowIfNull(primaryKey);
        ISqlTableDescriptor<T> desc = SqlMapperRegistry.GetDescriptor<T>();
        if (string.IsNullOrEmpty(desc.PrimaryKeyColumn))
            throw new InvalidOperationException($"Type '{typeof(T).Name}' must declare a [PrimaryKey] column for Delete.");
        return Execute($"DELETE FROM {QuoteIdentifier(desc.TableName)} WHERE {QuoteIdentifier(desc.PrimaryKeyColumn)} = ?;", primaryKey);
    }

    public SqlExecutionResult DeleteAll<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] T>()
    {
        ISqlTableDescriptor<T> desc = SqlMapperRegistry.GetDescriptor<T>();
        return Execute($"DELETE FROM {QuoteIdentifier(desc.TableName)};");
    }

    public List<T> Query<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] T>(string sql, params object?[] args) where T : new()
        => Query<T>(sql, (IReadOnlyList<object?>)(args ?? Array.Empty<object?>()));

    public List<T> Query<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] T>(string sql, IReadOnlyList<object?> args) where T : new()
    {
        ISqlTableDescriptor<T> desc = SqlMapperRegistry.GetDescriptor<T>();
        lock (_gate)
        {
            EnsureOpen();
            Trace(sql);
            ISqlStatement stmt = _backend.RentStatement(sql);
            try
            {
                if (args != null && args.Count > 0)
                    BindPositionalParameters(stmt, args);

                var reader = new StatementReader(stmt);
                int colCount = stmt.ColumnCount;
                int[]? ordinalMap = null;
                var results = new List<T>();

                while (true)
                {
                    SqliteResultCode rc = stmt.Step();
                    if (rc == SqliteResultCode.Done)
                        break;
                    if (rc != SqliteResultCode.Row)
                        throw new SqlException(rc, $"SQL query failed: {_backend.LastErrorMessage}\nSQL: {sql}", _backend.LastExtendedErrorCode);

                    if (ordinalMap == null)
                    {
                        ordinalMap = new int[desc.Columns.Count];
                        for (int c = 0; c < ordinalMap.Length; c++)
                            ordinalMap[c] = -1;

                        for (int s = 0; s < colCount; s++)
                        {
                            string colName = stmt.GetColumnName(s);
                            for (int c = 0; c < desc.Columns.Count; c++)
                            {
                                if (string.Equals(desc.Columns[c].ColumnName, colName, StringComparison.OrdinalIgnoreCase))
                                {
                                    ordinalMap[c] = s;
                                    break;
                                }
                            }
                        }
                    }

                    results.Add(desc.Materialize(reader, ordinalMap));
                }

                return results;
            }
            finally
            {
                _backend.ReturnStatement(sql, stmt);
            }
        }
    }

    public T? QueryFirstRecord<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] T>(
        out bool recordExists,
        string sql,
        params object?[] args) where T : new()
    {
        List<T> list = Query<T>(sql, args);
        if (list.Count > 0)
        {
            recordExists = true;
            return list[0];
        }
        recordExists = false;
        return default;
    }

    /// <summary>Returns a zero-LINQ fluent query builder over table <typeparamref name="T"/>.</summary>
    public TableQuery<T> Table<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] T>() where T : new()
        => new(this, SqlMapperRegistry.GetDescriptor<T>());

    // ================================================================
    //  Internals & Helpers
    // ================================================================

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _transactionDepth = 0;
            _backend.Dispose();
        }
    }

    internal static void BindPositionalParameters(ISqlStatement stmt, IReadOnlyList<object?> args)
    {
        for (int i = 0; i < args.Count; i++)
            BindValue(stmt, i + 1, args[i]);
    }

    internal static void BindValue(ISqlStatement stmt, int oneBasedIndex, object? value)
    {
        switch (value)
        {
            case null:
                stmt.BindNull(oneBasedIndex);
                break;
            case bool b:
                stmt.BindInt64(oneBasedIndex, b ? 1L : 0L);
                break;
            case byte u8:
                stmt.BindInt64(oneBasedIndex, u8);
                break;
            case sbyte i8:
                stmt.BindInt64(oneBasedIndex, i8);
                break;
            case short i16:
                stmt.BindInt64(oneBasedIndex, i16);
                break;
            case ushort u16:
                stmt.BindInt64(oneBasedIndex, u16);
                break;
            case int i32:
                stmt.BindInt64(oneBasedIndex, i32);
                break;
            case uint u32:
                stmt.BindInt64(oneBasedIndex, u32);
                break;
            case long i64:
                stmt.BindInt64(oneBasedIndex, i64);
                break;
            case ulong u64:
                stmt.BindInt64(oneBasedIndex, unchecked((long)u64));
                break;
            case float f32:
                stmt.BindDouble(oneBasedIndex, f32);
                break;
            case double f64:
                stmt.BindDouble(oneBasedIndex, f64);
                break;
            case decimal dec:
                stmt.BindDouble(oneBasedIndex, (double)dec);
                break;
            case string s:
                stmt.BindText(oneBasedIndex, s);
                break;
            case char ch:
                stmt.BindText(oneBasedIndex, ch.ToString());
                break;
            case byte[] bytes:
                stmt.BindBlob(oneBasedIndex, bytes);
                break;
            case ReadOnlyMemory<byte> mem:
                stmt.BindBlob(oneBasedIndex, mem.Span);
                break;
            case DateTime dt:
                stmt.BindInt64(oneBasedIndex, dt.Kind == DateTimeKind.Utc ? dt.Ticks : dt.ToUniversalTime().Ticks);
                break;
            case DateTimeOffset dto:
                stmt.BindInt64(oneBasedIndex, dto.UtcTicks);
                break;
            case Guid g:
                stmt.BindText(oneBasedIndex, g.ToString("D"));
                break;
            case Enum e:
                stmt.BindInt64(oneBasedIndex, Convert.ToInt64(e, CultureInfo.InvariantCulture));
                break;
            default:
                stmt.BindText(oneBasedIndex, Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty);
                break;
        }
    }

    internal static object? ReadTypedValue(ISqlDataReader reader, int ordinal, Type targetType)
    {
        if (reader.IsNull(ordinal))
            return targetType.IsValueType && Nullable.GetUnderlyingType(targetType) == null
                ? Activator.CreateInstance(targetType)
                : null;

        Type underlying = Nullable.GetUnderlyingType(targetType) ?? targetType;
        if (underlying == typeof(int)) return (int)reader.GetInt64(ordinal);
        if (underlying == typeof(long)) return reader.GetInt64(ordinal);
        if (underlying == typeof(short)) return (short)reader.GetInt64(ordinal);
        if (underlying == typeof(byte)) return (byte)reader.GetInt64(ordinal);
        if (underlying == typeof(sbyte)) return (sbyte)reader.GetInt64(ordinal);
        if (underlying == typeof(ushort)) return (ushort)reader.GetInt64(ordinal);
        if (underlying == typeof(uint)) return (uint)reader.GetInt64(ordinal);
        if (underlying == typeof(ulong)) return unchecked((ulong)reader.GetInt64(ordinal));
        if (underlying == typeof(bool)) return reader.GetInt64(ordinal) != 0;
        if (underlying == typeof(float)) return (float)reader.GetDouble(ordinal);
        if (underlying == typeof(double)) return reader.GetDouble(ordinal);
        if (underlying == typeof(decimal)) return (decimal)reader.GetDouble(ordinal);
        if (underlying == typeof(string)) return reader.GetText(ordinal);
        if (underlying == typeof(byte[])) return reader.GetBlob(ordinal);
        if (underlying == typeof(Guid))
            return Guid.TryParse(reader.GetText(ordinal), out Guid g) ? g : Guid.Empty;
        if (underlying == typeof(DateTime))
            return reader.GetColumnKind(ordinal) == SqlValueKind.Integer
                ? new DateTime(reader.GetInt64(ordinal), DateTimeKind.Utc)
                : DateTime.Parse(reader.GetText(ordinal), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
        if (underlying == typeof(DateTimeOffset))
            return new DateTimeOffset(reader.GetInt64(ordinal), TimeSpan.Zero);
        if (underlying.IsEnum)
            return Enum.ToObject(underlying, reader.GetInt64(ordinal));

        return reader.GetText(ordinal);
    }

    private static T? ConvertColumnValue<T>(ISqlStatement stmt, int ordinal)
    {
        var reader = new StatementReader(stmt);
        object? value = ReadTypedValue(reader, ordinal, typeof(T));
        return value is null ? default : (T)value;
    }

    private static string BuildAttachSql(string alias, string filePath, SqlEncryptionOptions? encryption)
    {
        string quotedAlias = QuoteIdentifier(alias);
        if (encryption == null || !encryption.HasKey)
        {
            string escapedPath = filePath.Replace("'", "''", StringComparison.Ordinal);
            return $"ATTACH DATABASE '{escapedPath}' AS {quotedAlias} KEY '';";
        }

        string uriPath = filePath;
        if (encryption.Algorithm != SqlCipherAlgorithm.Default)
        {
            string normalized = Path.GetFullPath(filePath).Replace('\\', '/');
            string query = "cipher=" + encryption.GetCipherPragmaName();
            if (encryption.Algorithm == SqlCipherAlgorithm.SqlCipher)
                query += "&legacy=" + encryption.SqlCipherLegacy.ToString(CultureInfo.InvariantCulture);
            if (encryption.KdfIterations is int kdf && kdf > 0)
                query += "&kdf_iter=" + kdf.ToString(CultureInfo.InvariantCulture);
            uriPath = "file:" + (normalized.StartsWith('/') ? normalized : "/" + normalized) + "?" + query;
        }
        string escapedUri = uriPath.Replace("'", "''", StringComparison.Ordinal);
        return $"ATTACH DATABASE '{escapedUri}' AS {quotedAlias} KEY {encryption.FormatSqlKeyLiteral()};";
    }

    /// <summary>Quotes a SQLite identifier safely using double quotes.</summary>
    public static string QuoteIdentifier(string identifier)
        => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private void Trace(string sql)
    {
        if (DebugTrace)
            Debug.Log("[LocalSql] " + sql);
    }

    private void EnsureOpen()
    {
        if (_disposed || !_backend.IsOpen)
            throw new ObjectDisposedException(nameof(LocalDatabase), "Database connection is closed.");
    }

    private sealed class StatementReader : ISqlDataReader
    {
        private readonly ISqlStatement _stmt;
        public StatementReader(ISqlStatement stmt) => _stmt = stmt;
        public int ColumnCount => _stmt.ColumnCount;
        public string GetColumnName(int i) => _stmt.GetColumnName(i);
        public SqlValueKind GetColumnKind(int i) => _stmt.GetColumnKind(i);
        public bool IsNull(int i) => _stmt.GetColumnKind(i) == SqlValueKind.Null;
        public long GetInt64(int i) => _stmt.GetInt64(i);
        public double GetDouble(int i) => _stmt.GetDouble(i);
        public string GetText(int i) => _stmt.GetText(i);
        public byte[] GetBlob(int i) => _stmt.GetBlob(i);
    }
}
