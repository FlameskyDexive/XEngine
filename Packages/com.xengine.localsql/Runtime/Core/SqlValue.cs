// This file is part of the XEngine Game Engine (com.xengine.localsql package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Globalization;

namespace XEngine.LocalSql;

/// <summary>SQLite column storage class.</summary>
public enum SqlValueKind : byte
{
    Null = 0,
    Integer = 1,
    Real = 2,
    Text = 3,
    Blob = 4,
}

/// <summary>Lightweight, System.Data-free representation of a single SQLite value.</summary>
public readonly struct SqlValue
{
    public readonly SqlValueKind Kind;
    private readonly long _intValue;
    private readonly double _realValue;
    private readonly string? _textValue;
    private readonly byte[]? _blobValue;

    public bool IsNull => Kind == SqlValueKind.Null;

    private SqlValue(SqlValueKind kind, long intValue, double realValue, string? textValue, byte[]? blobValue)
    {
        Kind = kind;
        _intValue = intValue;
        _realValue = realValue;
        _textValue = textValue;
        _blobValue = blobValue;
    }

    public static SqlValue Null => default;
    public static SqlValue FromInt64(long value) => new(SqlValueKind.Integer, value, 0d, null, null);
    public static SqlValue FromDouble(double value) => new(SqlValueKind.Real, 0, value, null, null);
    public static SqlValue FromText(string? value) => value is null ? Null : new(SqlValueKind.Text, 0, 0d, value, null);
    public static SqlValue FromBlob(byte[]? value) => value is null ? Null : new(SqlValueKind.Blob, 0, 0d, null, value);

    public long AsInt64(long defaultValue = 0) => Kind switch
    {
        SqlValueKind.Integer => _intValue,
        SqlValueKind.Real => (long)_realValue,
        SqlValueKind.Text when long.TryParse(_textValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out long v) => v,
        _ => defaultValue,
    };

    public int AsInt32(int defaultValue = 0) => (int)AsInt64(defaultValue);
    public bool AsBoolean(bool defaultValue = false) => IsNull ? defaultValue : AsInt64() != 0;

    public double AsDouble(double defaultValue = 0d) => Kind switch
    {
        SqlValueKind.Real => _realValue,
        SqlValueKind.Integer => _intValue,
        SqlValueKind.Text when double.TryParse(_textValue, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) => v,
        _ => defaultValue,
    };

    public float AsSingle(float defaultValue = 0f) => (float)AsDouble(defaultValue);

    public string AsString(string defaultValue = "") => Kind switch
    {
        SqlValueKind.Null => defaultValue,
        SqlValueKind.Text => _textValue ?? defaultValue,
        SqlValueKind.Integer => _intValue.ToString(CultureInfo.InvariantCulture),
        SqlValueKind.Real => _realValue.ToString("R", CultureInfo.InvariantCulture),
        SqlValueKind.Blob => _blobValue is null ? defaultValue : Convert.ToBase64String(_blobValue),
        _ => defaultValue,
    };

    public byte[]? AsBytes() => Kind == SqlValueKind.Blob ? _blobValue : null;

    public object? ToBoxedObject() => Kind switch
    {
        SqlValueKind.Null => null,
        SqlValueKind.Integer => _intValue,
        SqlValueKind.Real => _realValue,
        SqlValueKind.Text => _textValue,
        SqlValueKind.Blob => _blobValue,
        _ => null,
    };

    public override string ToString() => Kind == SqlValueKind.Null ? "NULL" : AsString();
}

/// <summary>A single materialized row returned by <see cref="LocalDatabase.QueryTable"/>.</summary>
public sealed class SqlRow
{
    private readonly SqlValue[] _values;
    private readonly Dictionary<string, int> _columnMap;

    internal SqlRow(SqlValue[] values, Dictionary<string, int> columnMap)
    {
        _values = values;
        _columnMap = columnMap;
    }

    public int Count => _values.Length;
    public SqlValue this[int index] => _values[index];

    public SqlValue this[string columnName]
    {
        get
        {
            if (!_columnMap.TryGetValue(columnName, out int index))
                throw new KeyNotFoundException($"Column '{columnName}' was not found in query result.");
            return _values[index];
        }
    }

    public bool TryGetValue(string columnName, out SqlValue value)
    {
        if (_columnMap.TryGetValue(columnName, out int index))
        {
            value = _values[index];
            return true;
        }
        value = SqlValue.Null;
        return false;
    }
}

/// <summary>Lightweight tabular result set replacing <c>System.Data.DataTable</c>.</summary>
public sealed class SqlResultTable
{
    private readonly string[] _columns;
    private readonly Dictionary<string, int> _columnMap;
    private readonly List<SqlRow> _rows;

    public IReadOnlyList<string> Columns => _columns;
    public IReadOnlyList<SqlRow> Rows => _rows;
    public int ColumnCount => _columns.Length;
    public int RowCount => _rows.Count;

    public SqlResultTable(string[] columns, List<SqlRow> rows, Dictionary<string, int> columnMap)
    {
        _columns = columns;
        _rows = rows;
        _columnMap = columnMap;
    }

    public int GetColumnOrdinal(string columnName)
        => _columnMap.TryGetValue(columnName, out int ordinal) ? ordinal : -1;
}
