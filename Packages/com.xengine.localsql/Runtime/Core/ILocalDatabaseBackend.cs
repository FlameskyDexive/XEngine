// This file is part of the XEngine Game Engine (com.xengine.localsql package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

namespace XEngine.LocalSql;

/// <summary>Low-level prepared statement contract used by ORM mappers and query execution.</summary>
public interface ISqlStatement : IDisposable
{
    int ParameterCount { get; }
    int ColumnCount { get; }
    void BindNull(int oneBasedIndex);
    void BindInt64(int oneBasedIndex, long value);
    void BindDouble(int oneBasedIndex, double value);
    void BindText(int oneBasedIndex, string value);
    void BindBlob(int oneBasedIndex, ReadOnlySpan<byte> value);
    int BindParameterIndex(string parameterName);
    SqliteResultCode Step();
    void Reset();
    void ClearBindings();
    string GetColumnName(int zeroBasedIndex);
    SqlValueKind GetColumnKind(int zeroBasedIndex);
    long GetInt64(int zeroBasedIndex);
    double GetDouble(int zeroBasedIndex);
    string GetText(int zeroBasedIndex);
    byte[] GetBlob(int zeroBasedIndex);
}

/// <summary>Read-only cursor view passed to <see cref="ISqlTableDescriptor{T}"/> during materialization.</summary>
public interface ISqlDataReader
{
    int ColumnCount { get; }
    string GetColumnName(int zeroBasedIndex);
    SqlValueKind GetColumnKind(int zeroBasedIndex);
    bool IsNull(int zeroBasedIndex);
    long GetInt64(int zeroBasedIndex);
    double GetDouble(int zeroBasedIndex);
    string GetText(int zeroBasedIndex);
    byte[] GetBlob(int zeroBasedIndex);
}

/// <summary>
/// Pluggable SQL engine backend. Desktop and mobile targets use <see cref="Native.SqliteMcNativeBackend"/>;
/// Web/WASM or test harnesses may provide custom implementations via <see cref="LocalDatabaseOptions.CustomBackend"/>.
/// </summary>
public interface ILocalDatabaseBackend : IDisposable
{
    bool IsOpen { get; }
    string LastErrorMessage { get; }
    SqliteResultCode LastErrorCode { get; }
    int LastExtendedErrorCode { get; }
    int Changes { get; }
    long LastInsertRowId { get; }

    void Open(string filePath, LocalDatabaseOptions options);
    void Rekey(SqlEncryptionOptions? newEncryption);
    void KeyDatabase(string schemaName, SqlEncryptionOptions encryption);
    void SetBusyTimeout(int milliseconds);
    ISqlStatement Prepare(string sql);
    ISqlStatement RentStatement(string sql);
    void ReturnStatement(string sql, ISqlStatement statement);
    void ClearStatementCache();
    SqliteResultCode ExecuteNonQuery(string sql, out string errorMessage);
    string GetLibraryVersion();
    string GetCipherVersion();
}
