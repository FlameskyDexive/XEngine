// This file is part of the XEngine Game Engine (com.xengine.localsql package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;

namespace XEngine.LocalSql;

/// <summary>
/// Reflection-backed <see cref="ISqlTableDescriptor{T}"/> used on JIT/Editor platforms when no
/// explicit AOT descriptor has been registered. Zero LINQ allocations.
/// </summary>
internal sealed class SqlReflectionTableDescriptor<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] T>
    : ISqlTableDescriptor<T>
{
    private readonly PropertyInfo[] _properties;
    private readonly PropertyInfo? _primaryKeyProperty;
    private readonly SqlColumnDef[] _columns;
    private readonly int[] _insertIndices;
    private readonly int[] _updateIndices;
    private readonly int _primaryKeyColumnIndex = -1;

    public string TableName { get; }
    public string PrimaryKeyColumn { get; }
    public bool IsPrimaryKeyAutoIncrement { get; }
    public IReadOnlyList<SqlColumnDef> Columns => _columns;

    public SqlReflectionTableDescriptor()
    {
        Type type = typeof(T);
        TableAttribute? tableAttr = type.GetCustomAttribute<TableAttribute>();
        TableName = tableAttr != null && !string.IsNullOrWhiteSpace(tableAttr.Name)
            ? tableAttr.Name
            : type.Name;

        PropertyInfo[] allProps = type.GetProperties(BindingFlags.Public | BindingFlags.Instance);
        var props = new List<PropertyInfo>(allProps.Length);
        var cols = new List<SqlColumnDef>(allProps.Length);
        string pkColumn = string.Empty;
        bool pkAutoInc = false;

        for (int i = 0; i < allProps.Length; i++)
        {
            PropertyInfo prop = allProps[i];
            if (!prop.CanRead || !prop.CanWrite)
                continue;
            if (prop.GetIndexParameters().Length > 0)
                continue;
            if (prop.GetCustomAttribute<IgnoreAttribute>() != null)
                continue;

            ColumnAttribute? colAttr = prop.GetCustomAttribute<ColumnAttribute>();
            PrimaryKeyAttribute? pkAttr = prop.GetCustomAttribute<PrimaryKeyAttribute>();
            AutoIncrementAttribute? aiAttr = prop.GetCustomAttribute<AutoIncrementAttribute>();
            IndexedAttribute? idxAttr = prop.GetCustomAttribute<IndexedAttribute>();
            UniqueAttribute? uniqAttr = prop.GetCustomAttribute<UniqueAttribute>();
            NotNullAttribute? nnAttr = prop.GetCustomAttribute<NotNullAttribute>();
            MaxLengthAttribute? maxAttr = prop.GetCustomAttribute<MaxLengthAttribute>();
            DefaultAttribute? defAttr = prop.GetCustomAttribute<DefaultAttribute>();

            string colName = colAttr != null && !string.IsNullOrWhiteSpace(colAttr.Name)
                ? colAttr.Name
                : prop.Name;

            bool isPk = pkAttr != null;
            bool isAutoInc = isPk && aiAttr != null;
            if (isPk)
            {
                _primaryKeyProperty = prop;
                pkColumn = colName;
                pkAutoInc = isAutoInc;
                _primaryKeyColumnIndex = cols.Count;
            }

            props.Add(prop);
            cols.Add(new SqlColumnDef
            {
                PropertyName = prop.Name,
                ColumnName = colName,
                ClrType = prop.PropertyType,
                SqlType = MapSqlType(prop.PropertyType, maxAttr?.Value),
                IsPrimaryKey = isPk,
                IsAutoIncrement = isAutoInc,
                IsNotNull = nnAttr != null || isPk || (prop.PropertyType.IsValueType && Nullable.GetUnderlyingType(prop.PropertyType) == null),
                IsUnique = uniqAttr != null,
                IsIndexed = idxAttr != null,
                IsIndexUnique = idxAttr != null && idxAttr.Unique,
                IndexName = idxAttr?.Name,
                MaxLength = maxAttr?.Value,
                HasDefault = defAttr != null,
                DefaultValue = defAttr?.Value,
            });
        }

        _properties = props.ToArray();
        _columns = cols.ToArray();
        PrimaryKeyColumn = pkColumn;
        IsPrimaryKeyAutoIncrement = pkAutoInc;

        var insertList = new List<int>(_columns.Length);
        var updateList = new List<int>(_columns.Length);
        for (int i = 0; i < _columns.Length; i++)
        {
            if (!_columns[i].IsAutoIncrement)
                insertList.Add(i);
            if (!_columns[i].IsPrimaryKey)
                updateList.Add(i);
        }
        _insertIndices = insertList.ToArray();
        _updateIndices = updateList.ToArray();
    }

    public object? GetPrimaryKey(T item)
        => _primaryKeyProperty == null || item is null ? null : _primaryKeyProperty.GetValue(item);

    public void SetPrimaryKey(T item, long generatedRowId)
    {
        if (_primaryKeyProperty == null || item is null)
            return;

        Type pkType = Nullable.GetUnderlyingType(_primaryKeyProperty.PropertyType) ?? _primaryKeyProperty.PropertyType;
        object converted;
        if (pkType == typeof(int)) converted = (int)generatedRowId;
        else if (pkType == typeof(long)) converted = generatedRowId;
        else if (pkType == typeof(short)) converted = (short)generatedRowId;
        else if (pkType == typeof(uint)) converted = unchecked((uint)generatedRowId);
        else if (pkType == typeof(ulong)) converted = unchecked((ulong)generatedRowId);
        else converted = Convert.ChangeType(generatedRowId, pkType, CultureInfo.InvariantCulture);

        _primaryKeyProperty.SetValue(item, converted);
    }

    public void BindInsertParameters(ISqlStatement stmt, T item)
    {
        for (int i = 0; i < _insertIndices.Length; i++)
        {
            int colIdx = _insertIndices[i];
            object? value = _properties[colIdx].GetValue(item);
            LocalDatabase.BindValue(stmt, i + 1, value);
        }
    }

    public void BindUpdateParameters(ISqlStatement stmt, T item)
    {
        if (_primaryKeyColumnIndex < 0)
            throw new InvalidOperationException($"Type '{typeof(T).Name}' must declare a [PrimaryKey] column for Update.");

        int bindIdx = 1;
        for (int i = 0; i < _updateIndices.Length; i++)
        {
            int colIdx = _updateIndices[i];
            LocalDatabase.BindValue(stmt, bindIdx++, _properties[colIdx].GetValue(item));
        }
        LocalDatabase.BindValue(stmt, bindIdx, _properties[_primaryKeyColumnIndex].GetValue(item));
    }

    public T Materialize(ISqlDataReader reader, ReadOnlySpan<int> ordinalMap)
    {
        T instance = Activator.CreateInstance<T>();
        for (int i = 0; i < _columns.Length && i < ordinalMap.Length; i++)
        {
            int ordinal = ordinalMap[i];
            if (ordinal < 0)
                continue;
            object? value = LocalDatabase.ReadTypedValue(reader, ordinal, _columns[i].ClrType);
            if (value != null || !_columns[i].ClrType.IsValueType || Nullable.GetUnderlyingType(_columns[i].ClrType) != null)
                _properties[i].SetValue(instance, value);
        }
        return instance;
    }

    private static string MapSqlType(Type type, int? maxLength)
    {
        Type underlying = Nullable.GetUnderlyingType(type) ?? type;
        if (underlying == typeof(bool) ||
            underlying == typeof(byte) ||
            underlying == typeof(sbyte) ||
            underlying == typeof(short) ||
            underlying == typeof(ushort) ||
            underlying == typeof(int) ||
            underlying == typeof(uint) ||
            underlying == typeof(long) ||
            underlying == typeof(ulong) ||
            underlying == typeof(DateTime) ||
            underlying == typeof(DateTimeOffset) ||
            underlying.IsEnum)
        {
            return "INTEGER";
        }
        if (underlying == typeof(float) || underlying == typeof(double) || underlying == typeof(decimal))
            return "REAL";
        if (underlying == typeof(byte[]))
            return "BLOB";
        if (underlying == typeof(string) && maxLength is int len && len > 0)
            return "VARCHAR(" + len.ToString(CultureInfo.InvariantCulture) + ")";
        return "TEXT";
    }
}
