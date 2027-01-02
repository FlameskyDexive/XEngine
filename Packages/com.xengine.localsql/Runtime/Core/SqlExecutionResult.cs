// This file is part of the XEngine Game Engine (com.xengine.localsql package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

namespace XEngine.LocalSql;

/// <summary>Exception thrown when a SQLite operation fails.</summary>
public sealed class SqlException : Exception
{
    public SqliteResultCode ResultCode { get; }
    public int ExtendedResultCode { get; }

    public SqlException(SqliteResultCode resultCode, string message, int extendedResultCode = 0, Exception? innerException = null)
        : base(message, innerException)
    {
        ResultCode = resultCode;
        ExtendedResultCode = extendedResultCode;
    }
}

/// <summary>Structured outcome of a non-query SQL statement or DML call.</summary>
public readonly struct SqlExecutionResult
{
    public readonly SqliteResultCode ResultCode;
    public readonly int ExtendedResultCode;
    public readonly int AffectedRows;
    public readonly long LastInsertRowId;
    public readonly string ErrorMessage;

    public bool IsSuccess => ResultCode is SqliteResultCode.Ok or SqliteResultCode.Done or SqliteResultCode.Row;

    public SqlExecutionResult(
        SqliteResultCode resultCode,
        int extendedResultCode,
        int affectedRows,
        long lastInsertRowId,
        string errorMessage)
    {
        ResultCode = resultCode;
        ExtendedResultCode = extendedResultCode;
        AffectedRows = affectedRows;
        LastInsertRowId = lastInsertRowId;
        ErrorMessage = errorMessage;
    }

    public static SqlExecutionResult Ok(int affectedRows = 0, long lastInsertRowId = 0)
        => new(SqliteResultCode.Ok, 0, affectedRows, lastInsertRowId, string.Empty);
}
