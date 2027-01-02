// This file is part of the XEngine Game Engine (com.xengine.localsql package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

namespace XEngine.LocalSql;

/// <summary>Overrides the SQLite table name mapped to a class.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct)]
public sealed class TableAttribute : Attribute
{
    public string Name { get; }
    public TableAttribute(string name) => Name = name;
}

/// <summary>Overrides the SQLite column name mapped to a property.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class ColumnAttribute : Attribute
{
    public string Name { get; }
    public ColumnAttribute(string name) => Name = name;
}

/// <summary>Marks a property as the table's PRIMARY KEY.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class PrimaryKeyAttribute : Attribute { }

/// <summary>Marks an integer primary key as AUTOINCREMENT.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class AutoIncrementAttribute : Attribute { }

/// <summary>Creates a SQLite index on the property column.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class IndexedAttribute : Attribute
{
    public string? Name { get; set; }
    public bool Unique { get; set; }
}

/// <summary>Enforces a UNIQUE constraint on the column.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class UniqueAttribute : Attribute { }

/// <summary>Enforces a NOT NULL constraint on the column.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class NotNullAttribute : Attribute { }

/// <summary>Specifies maximum character length metadata (<c>VARCHAR(n)</c>) for string columns.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class MaxLengthAttribute : Attribute
{
    public int Value { get; }
    public MaxLengthAttribute(int value) => Value = value;
}

/// <summary>Specifies a SQL DEFAULT value for the column.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class DefaultAttribute : Attribute
{
    public object? Value { get; }
    public DefaultAttribute(object? value) => Value = value;
}

/// <summary>Excludes a property from SQLite table creation and ORM mapping.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class IgnoreAttribute : Attribute { }
