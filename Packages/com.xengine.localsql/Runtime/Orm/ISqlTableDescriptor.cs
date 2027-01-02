// This file is part of the XEngine Game Engine (com.xengine.localsql package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

namespace XEngine.LocalSql;

/// <summary>Immutable schema metadata describing one mapped ORM column.</summary>
public sealed class SqlColumnDef
{
    public required string PropertyName { get; init; }
    public required string ColumnName { get; init; }
    public required Type ClrType { get; init; }
    public required string SqlType { get; init; }
    public bool IsPrimaryKey { get; init; }
    public bool IsAutoIncrement { get; init; }
    public bool IsNotNull { get; init; }
    public bool IsUnique { get; init; }
    public bool IsIndexed { get; init; }
    public bool IsIndexUnique { get; init; }
    public string? IndexName { get; init; }
    public int? MaxLength { get; init; }
    public bool HasDefault { get; init; }
    public object? DefaultValue { get; init; }
}

/// <summary>
/// Trimming-safe, zero-reflection ORM table descriptor. Register custom implementations via
/// <see cref="SqlMapperRegistry.Register{T}"/> for guaranteed NativeAOT compatibility.
/// </summary>
public interface ISqlTableDescriptor<T>
{
    string TableName { get; }
    string PrimaryKeyColumn { get; }
    bool IsPrimaryKeyAutoIncrement { get; }
    IReadOnlyList<SqlColumnDef> Columns { get; }
    object? GetPrimaryKey(T item);
    void SetPrimaryKey(T item, long generatedRowId);
    void BindInsertParameters(ISqlStatement stmt, T item);
    void BindUpdateParameters(ISqlStatement stmt, T item);
    T Materialize(ISqlDataReader reader, ReadOnlySpan<int> ordinalMap);
}
