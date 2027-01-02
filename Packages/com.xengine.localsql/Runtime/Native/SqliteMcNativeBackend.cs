// This file is part of the XEngine Game Engine (com.xengine.localsql package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace XEngine.LocalSql.Native;

/// <summary>
/// <see cref="ILocalDatabaseBackend"/> implementation backed by native <c>xengine_sqlite3mc</c>
/// (SQLite3 Multiple Ciphers v2.8.0 / SQLite 3.54.1) with LRU prepared-statement caching.
/// </summary>
public sealed unsafe class SqliteMcNativeBackend : ILocalDatabaseBackend
{
    private sealed class CachedEntry
    {
        public required string Sql;
        public required SqliteMcStatement Statement;
        public LinkedListNode<CachedEntry>? Node;
    }

    private nint _db;
    private int _cacheCapacity = 64;
    private readonly Dictionary<string, CachedEntry> _stmtCache = new(StringComparer.Ordinal);
    private readonly LinkedList<CachedEntry> _lruOrder = new();

    public bool IsOpen => _db != nint.Zero;
    public SqliteResultCode LastErrorCode => _db == nint.Zero ? SqliteResultCode.Misuse : (SqliteResultCode)SqliteMcInterop.sqlite3_errcode(_db);
    public int LastExtendedErrorCode => _db == nint.Zero ? 0 : SqliteMcInterop.sqlite3_extended_errcode(_db);
    public string LastErrorMessage => _db == nint.Zero ? "Database is closed." : SqliteMcInterop.ReadUtf8(SqliteMcInterop.sqlite3_errmsg(_db));
    public int Changes => _db == nint.Zero ? 0 : SqliteMcInterop.sqlite3_changes(_db);
    public long LastInsertRowId => _db == nint.Zero ? 0 : SqliteMcInterop.sqlite3_last_insert_rowid(_db);

    public void Open(string filePath, LocalDatabaseOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (OperatingSystem.IsBrowser())
            throw new PlatformNotSupportedException("Native SQLite3MultipleCiphers backend is not supported on Web/WASM yet. Provide a custom ILocalDatabaseBackend.");

        SqliteMcInterop.EnsureResolverInstalled();
        if (_db != nint.Zero)
            Dispose();

        _cacheCapacity = Math.Max(0, options.PreparedStatementCacheCapacity);

        bool isMemory = string.Equals(filePath, ":memory:", StringComparison.Ordinal);
        if (!isMemory && !options.ReadOnly && options.CreateIfMissing)
        {
            string? dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
        }

        int flags = options.ReadOnly
            ? SqliteMcInterop.SQLITE_OPEN_READONLY | SqliteMcInterop.SQLITE_OPEN_FULLMUTEX
            : SqliteMcInterop.SQLITE_OPEN_READWRITE | (options.CreateIfMissing ? SqliteMcInterop.SQLITE_OPEN_CREATE : 0) | SqliteMcInterop.SQLITE_OPEN_FULLMUTEX;
        if (filePath.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            flags |= SqliteMcInterop.SQLITE_OPEN_URI;
        if (isMemory)
            flags |= SqliteMcInterop.SQLITE_OPEN_MEMORY;

        byte[] pathUtf8 = ToUtf8Z(filePath);
        int rc;
        fixed (byte* pPath = pathUtf8)
            rc = SqliteMcInterop.sqlite3_open_v2(pPath, out _db, flags, null);

        if (rc != (int)SqliteResultCode.Ok)
        {
            string msg = _db != nint.Zero
                ? SqliteMcInterop.ReadUtf8(SqliteMcInterop.sqlite3_errmsg(_db))
                : SqliteMcInterop.ReadUtf8(SqliteMcInterop.sqlite3_errstr(rc));
            if (_db != nint.Zero)
            {
                SqliteMcInterop.sqlite3_close_v2(_db);
                _db = nint.Zero;
            }
            throw new SqlException((SqliteResultCode)rc, $"Failed to open SQLite database '{filePath}': {msg}");
        }

        try
        {
            if (options.BusyTimeoutMs > 0)
                SetBusyTimeout(options.BusyTimeoutMs);

            if (options.Encryption != null && options.Encryption.HasKey)
            {
                ApplyCipherConfig("main", options.Encryption);
                ApplyKey("main", options.Encryption);
            }

            // Force header read immediately so wrong passphrase or non-DB files fail fast.
            SqliteResultCode probeRc = ExecuteNonQuery("SELECT count(*) FROM sqlite_master;", out string probeErr);
            if (probeRc != SqliteResultCode.Ok)
            {
                string message = probeRc == SqliteResultCode.NotADb
                    ? "Invalid encryption passphrase, mismatched cipher settings, or corrupted database file."
                    : $"Failed to verify SQLite database '{filePath}': {probeErr}";
                throw new SqlException(probeRc, message, LastExtendedErrorCode);
            }

            ExecuteNonQuery(options.EnableForeignKeys ? "PRAGMA foreign_keys = ON;" : "PRAGMA foreign_keys = OFF;", out _);

            if (!options.ReadOnly && !isMemory && options.EnableWal)
                ExecuteNonQuery("PRAGMA journal_mode = WAL;", out _);

            if (options.CacheSizeKiB > 0)
                ExecuteNonQuery("PRAGMA cache_size = -" + options.CacheSizeKiB.ToString(CultureInfo.InvariantCulture) + ";", out _);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void KeyDatabase(string schemaName, SqlEncryptionOptions encryption)
    {
        EnsureOpen();
        ArgumentNullException.ThrowIfNull(encryption);
        if (string.IsNullOrWhiteSpace(schemaName))
            throw new ArgumentException("Schema name cannot be empty.", nameof(schemaName));

        ApplyCipherConfig(schemaName, encryption);
        ApplyKey(schemaName, encryption);
    }

    public void Rekey(SqlEncryptionOptions? newEncryption)
    {
        EnsureOpen();
        ClearStatementCache();

        if (newEncryption == null || !newEncryption.HasKey)
        {
            byte[] schemaUtf8 = ToUtf8Z("main");
            int rc;
            fixed (byte* pSchema = schemaUtf8)
                rc = SqliteMcInterop.sqlite3_rekey_v2(_db, pSchema, null, 0);
            if (rc != (int)SqliteResultCode.Ok)
                throw new SqlException((SqliteResultCode)rc, $"Failed to decrypt database: {LastErrorMessage}", LastExtendedErrorCode);
            return;
        }

        ApplyCipherConfig("main", newEncryption);
        byte[] schemaBytes = ToUtf8Z("main");
        byte[] keyBytes = newEncryption.GetKeyBytes();
        try
        {
            int rc;
            fixed (byte* pSchema = schemaBytes)
            fixed (byte* pKey = keyBytes)
                rc = SqliteMcInterop.sqlite3_rekey_v2(_db, pSchema, pKey, keyBytes.Length);
            if (rc != (int)SqliteResultCode.Ok)
                throw new SqlException((SqliteResultCode)rc, $"Failed to rekey database: {LastErrorMessage}", LastExtendedErrorCode);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(keyBytes);
        }
    }

    private void ApplyCipherConfig(string schemaName, SqlEncryptionOptions encryption)
    {
        if (encryption.Algorithm != SqlCipherAlgorithm.Default)
        {
            string cipherName = encryption.GetCipherPragmaName();
            string prefix = string.Equals(schemaName, "main", StringComparison.OrdinalIgnoreCase)
                ? string.Empty
                : QuoteIdentifier(schemaName) + ".";

            ExecuteNonQueryOrThrow($"PRAGMA {prefix}cipher = '{cipherName}';", "configure cipher");

            if (encryption.Algorithm == SqlCipherAlgorithm.SqlCipher)
                ExecuteNonQueryOrThrow($"PRAGMA {prefix}legacy = {encryption.SqlCipherLegacy.ToString(CultureInfo.InvariantCulture)};", "configure SQLCipher legacy version");

            if (encryption.KdfIterations is int kdf && kdf > 0)
            {
                string iterPragma = encryption.Algorithm == SqlCipherAlgorithm.Aes128Cbc || encryption.Algorithm == SqlCipherAlgorithm.Aes256Cbc
                    ? "kdf_iter"
                    : "kdf_iter";
                ExecuteNonQuery($"PRAGMA {prefix}{iterPragma} = {kdf.ToString(CultureInfo.InvariantCulture)};", out _);
            }
        }
    }

    private void ApplyKey(string schemaName, SqlEncryptionOptions encryption)
    {
        byte[] schemaUtf8 = ToUtf8Z(schemaName);
        byte[] keyBytes = encryption.GetKeyBytes();
        try
        {
            int rc;
            fixed (byte* pSchema = schemaUtf8)
            fixed (byte* pKey = keyBytes)
                rc = SqliteMcInterop.sqlite3_key_v2(_db, pSchema, pKey, keyBytes.Length);

            if (rc != (int)SqliteResultCode.Ok)
                throw new SqlException((SqliteResultCode)rc, $"Failed to apply encryption key to '{schemaName}': {LastErrorMessage}", LastExtendedErrorCode);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(keyBytes);
        }
    }

    public void SetBusyTimeout(int milliseconds)
    {
        EnsureOpen();
        SqliteMcInterop.sqlite3_busy_timeout(_db, Math.Max(0, milliseconds));
    }

    public ISqlStatement Prepare(string sql)
    {
        EnsureOpen();
        ArgumentNullException.ThrowIfNull(sql);
        byte[] sqlUtf8 = ToUtf8Z(sql);
        nint stmt;
        int rc;
        fixed (byte* pSql = sqlUtf8)
            rc = SqliteMcInterop.sqlite3_prepare_v2(_db, pSql, sqlUtf8.Length - 1, out stmt, out _);

        if (rc != (int)SqliteResultCode.Ok || stmt == nint.Zero)
            throw new SqlException((SqliteResultCode)rc, $"SQL prepare failed: {LastErrorMessage}\nSQL: {sql}", LastExtendedErrorCode);

        return new SqliteMcStatement(stmt, ownsHandle: true);
    }

    public ISqlStatement RentStatement(string sql)
    {
        EnsureOpen();
        if (_cacheCapacity > 0 && _stmtCache.Remove(sql, out CachedEntry? entry) && entry.Node != null)
        {
            _lruOrder.Remove(entry.Node);
            entry.Statement.Reset();
            entry.Statement.ClearBindings();
            return entry.Statement;
        }
        return Prepare(sql);
    }

    public void ReturnStatement(string sql, ISqlStatement statement)
    {
        if (statement is not SqliteMcStatement native)
        {
            statement.Dispose();
            return;
        }
        if (_db == nint.Zero || _cacheCapacity <= 0)
        {
            native.ForceFinalize();
            return;
        }

        native.Reset();
        native.ClearBindings();

        if (_stmtCache.ContainsKey(sql))
        {
            native.ForceFinalize();
            return;
        }

        while (_stmtCache.Count >= _cacheCapacity && _lruOrder.First != null)
        {
            CachedEntry oldest = _lruOrder.First.Value;
            _lruOrder.RemoveFirst();
            _stmtCache.Remove(oldest.Sql);
            oldest.Statement.ForceFinalize();
        }

        var entry = new CachedEntry { Sql = sql, Statement = native };
        entry.Node = _lruOrder.AddLast(entry);
        _stmtCache[sql] = entry;
    }

    public void ClearStatementCache()
    {
        foreach (CachedEntry entry in _stmtCache.Values)
            entry.Statement.ForceFinalize();
        _stmtCache.Clear();
        _lruOrder.Clear();
    }

    public SqliteResultCode ExecuteNonQuery(string sql, out string errorMessage)
    {
        EnsureOpen();
        ArgumentNullException.ThrowIfNull(sql);
        byte[] sqlUtf8 = ToUtf8Z(sql);
        nint errPtr = nint.Zero;
        int rc;
        fixed (byte* pSql = sqlUtf8)
            rc = SqliteMcInterop.sqlite3_exec(_db, pSql, nint.Zero, nint.Zero, out errPtr);

        if (errPtr != nint.Zero)
        {
            errorMessage = SqliteMcInterop.ReadUtf8(errPtr);
            SqliteMcInterop.sqlite3_free(errPtr);
        }
        else
        {
            errorMessage = rc == (int)SqliteResultCode.Ok ? string.Empty : LastErrorMessage;
        }
        return (SqliteResultCode)rc;
    }

    public string GetLibraryVersion()
    {
        SqliteMcInterop.EnsureResolverInstalled();
        return SqliteMcInterop.ReadUtf8(SqliteMcInterop.sqlite3_libversion());
    }

    public string GetCipherVersion()
    {
        SqliteMcInterop.EnsureResolverInstalled();
        return SqliteMcInterop.ReadUtf8(SqliteMcInterop.sqlite3mc_version());
    }

    public void Dispose()
    {
        ClearStatementCache();
        if (_db != nint.Zero)
        {
            SqliteMcInterop.sqlite3_close_v2(_db);
            _db = nint.Zero;
        }
    }

    private void ExecuteNonQueryOrThrow(string sql, string context)
    {
        SqliteResultCode rc = ExecuteNonQuery(sql, out string err);
        if (rc != SqliteResultCode.Ok)
            throw new SqlException(rc, $"Failed to {context}: {err}", LastExtendedErrorCode);
    }

    private void EnsureOpen()
    {
        if (_db == nint.Zero)
            throw new ObjectDisposedException(nameof(SqliteMcNativeBackend), "Database connection is closed.");
    }

    internal static byte[] ToUtf8Z(string text)
    {
        int byteCount = Encoding.UTF8.GetByteCount(text);
        byte[] buffer = new byte[byteCount + 1];
        Encoding.UTF8.GetBytes(text.AsSpan(), buffer);
        buffer[byteCount] = 0;
        return buffer;
    }

    private static string QuoteIdentifier(string identifier)
        => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private sealed class SqliteMcStatement : ISqlStatement
    {
        private nint _stmt;
        private readonly bool _ownsHandle;

        public SqliteMcStatement(nint stmt, bool ownsHandle)
        {
            _stmt = stmt;
            _ownsHandle = ownsHandle;
        }

        public int ParameterCount => SqliteMcInterop.sqlite3_bind_parameter_count(_stmt);
        public int ColumnCount => SqliteMcInterop.sqlite3_column_count(_stmt);

        public void BindNull(int oneBasedIndex)
            => ThrowIfBindFailed(SqliteMcInterop.sqlite3_bind_null(_stmt, oneBasedIndex), oneBasedIndex);

        public void BindInt64(int oneBasedIndex, long value)
            => ThrowIfBindFailed(SqliteMcInterop.sqlite3_bind_int64(_stmt, oneBasedIndex, value), oneBasedIndex);

        public void BindDouble(int oneBasedIndex, double value)
            => ThrowIfBindFailed(SqliteMcInterop.sqlite3_bind_double(_stmt, oneBasedIndex, value), oneBasedIndex);

        public void BindText(int oneBasedIndex, string value)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(value);
            if (utf8.Length == 0)
            {
                byte zero = 0;
                ThrowIfBindFailed(SqliteMcInterop.sqlite3_bind_text(_stmt, oneBasedIndex, &zero, 0, SqliteMcInterop.SQLITE_TRANSIENT), oneBasedIndex);
                return;
            }
            fixed (byte* pData = utf8)
                ThrowIfBindFailed(SqliteMcInterop.sqlite3_bind_text(_stmt, oneBasedIndex, pData, utf8.Length, SqliteMcInterop.SQLITE_TRANSIENT), oneBasedIndex);
        }

        public void BindBlob(int oneBasedIndex, ReadOnlySpan<byte> value)
        {
            if (value.IsEmpty)
            {
                byte empty = 0;
                ThrowIfBindFailed(SqliteMcInterop.sqlite3_bind_blob(_stmt, oneBasedIndex, &empty, 0, SqliteMcInterop.SQLITE_TRANSIENT), oneBasedIndex);
                return;
            }
            fixed (byte* pData = value)
                ThrowIfBindFailed(SqliteMcInterop.sqlite3_bind_blob(_stmt, oneBasedIndex, pData, value.Length, SqliteMcInterop.SQLITE_TRANSIENT), oneBasedIndex);
        }

        public int BindParameterIndex(string parameterName)
        {
            byte[] utf8 = ToUtf8Z(parameterName);
            fixed (byte* pName = utf8)
                return SqliteMcInterop.sqlite3_bind_parameter_index(_stmt, pName);
        }

        public SqliteResultCode Step() => (SqliteResultCode)SqliteMcInterop.sqlite3_step(_stmt);
        public void Reset() => SqliteMcInterop.sqlite3_reset(_stmt);
        public void ClearBindings() => SqliteMcInterop.sqlite3_clear_bindings(_stmt);

        public string GetColumnName(int zeroBasedIndex)
            => SqliteMcInterop.ReadUtf8(SqliteMcInterop.sqlite3_column_name(_stmt, zeroBasedIndex));

        public SqlValueKind GetColumnKind(int zeroBasedIndex) => SqliteMcInterop.sqlite3_column_type(_stmt, zeroBasedIndex) switch
        {
            SqliteMcInterop.SQLITE_INTEGER => SqlValueKind.Integer,
            SqliteMcInterop.SQLITE_FLOAT => SqlValueKind.Real,
            SqliteMcInterop.SQLITE_TEXT => SqlValueKind.Text,
            SqliteMcInterop.SQLITE_BLOB => SqlValueKind.Blob,
            _ => SqlValueKind.Null,
        };

        public long GetInt64(int zeroBasedIndex) => SqliteMcInterop.sqlite3_column_int64(_stmt, zeroBasedIndex);
        public double GetDouble(int zeroBasedIndex) => SqliteMcInterop.sqlite3_column_double(_stmt, zeroBasedIndex);

        public string GetText(int zeroBasedIndex)
        {
            nint ptr = SqliteMcInterop.sqlite3_column_text(_stmt, zeroBasedIndex);
            int byteLen = SqliteMcInterop.sqlite3_column_bytes(_stmt, zeroBasedIndex);
            if (ptr == nint.Zero || byteLen <= 0)
                return string.Empty;
            return Marshal.PtrToStringUTF8(ptr, byteLen) ?? string.Empty;
        }

        public byte[] GetBlob(int zeroBasedIndex)
        {
            nint ptr = SqliteMcInterop.sqlite3_column_blob(_stmt, zeroBasedIndex);
            int byteLen = SqliteMcInterop.sqlite3_column_bytes(_stmt, zeroBasedIndex);
            if (ptr == nint.Zero || byteLen <= 0)
                return Array.Empty<byte>();
            byte[] data = new byte[byteLen];
            Marshal.Copy(ptr, data, 0, byteLen);
            return data;
        }

        public void ForceFinalize()
        {
            if (_stmt != nint.Zero)
            {
                SqliteMcInterop.sqlite3_finalize(_stmt);
                _stmt = nint.Zero;
            }
        }

        public void Dispose()
        {
            if (_ownsHandle)
                ForceFinalize();
        }

        private static void ThrowIfBindFailed(int rc, int index)
        {
            if (rc != (int)SqliteResultCode.Ok)
                throw new SqlException((SqliteResultCode)rc, $"Failed to bind SQL parameter at index {index}: {SqliteMcInterop.ReadUtf8(SqliteMcInterop.sqlite3_errstr(rc))}");
        }
    }
}
