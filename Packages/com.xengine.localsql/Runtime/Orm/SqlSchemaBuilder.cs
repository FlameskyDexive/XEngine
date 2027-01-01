// This file is part of the XEngine Game Engine (com.xengine.localsql package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace XEngine.LocalSql;

/// <summary>Generates deterministic SQLite DDL and parameterized DML statements from <see cref="ISqlTableDescriptor{T}"/>.</summary>
internal static class SqlSchemaBuilder
{
    public static string BuildCreateTableSql<T>(ISqlTableDescriptor<T> desc)
    {
        var sb = new StringBuilder();
        sb.Append("CREATE TABLE IF NOT EXISTS ").Append(LocalDatabase.QuoteIdentifier(desc.TableName)).Append(" (");
        for (int i = 0; i < desc.Columns.Count; i++)
        {
            if (i > 0) sb.Append(", ");
            SqlColumnDef col = desc.Columns[i];
            sb.Append(LocalDatabase.QuoteIdentifier(col.ColumnName)).Append(' ').Append(col.SqlType);

            if (col.IsPrimaryKey)
            {
                sb.Append(" PRIMARY KEY");
                if (col.IsAutoIncrement)
                    sb.Append(" AUTOINCREMENT");
            }
            if (col.IsNotNull)
                sb.Append(" NOT NULL");
            if (col.IsUnique && !col.IsPrimaryKey)
                sb.Append(" UNIQUE");
            if (col.HasDefault)
                sb.Append(" DEFAULT ").Append(FormatDefaultValue(col.DefaultValue));
        }
        sb.Append(");");
        return sb.ToString();
    }

    public static List<string> BuildCreateIndexSqls<T>(ISqlTableDescriptor<T> desc)
    {
        var list = new List<string>();
        for (int i = 0; i < desc.Columns.Count; i++)
        {
            SqlColumnDef col = desc.Columns[i];
            if (!col.IsIndexed)
                continue;
            string indexName = !string.IsNullOrWhiteSpace(col.IndexName)
                ? col.IndexName!
                : $"{desc.TableName}_{col.ColumnName}";
            string unique = col.IsIndexUnique ? "UNIQUE " : string.Empty;
            list.Add($"CREATE {unique}INDEX IF NOT EXISTS {LocalDatabase.QuoteIdentifier(indexName)} ON {LocalDatabase.QuoteIdentifier(desc.TableName)} ({LocalDatabase.QuoteIdentifier(col.ColumnName)});");
        }
        return list;
    }

    public static string BuildInsertSql<T>(ISqlTableDescriptor<T> desc, bool replace)
    {
        var cols = new StringBuilder();
        var vals = new StringBuilder();
        int count = 0;
        for (int i = 0; i < desc.Columns.Count; i++)
        {
            SqlColumnDef col = desc.Columns[i];
            if (col.IsAutoIncrement)
                continue;
            if (count > 0)
            {
                cols.Append(", ");
                vals.Append(", ");
            }
            cols.Append(LocalDatabase.QuoteIdentifier(col.ColumnName));
            vals.Append('?');
            count++;
        }
        string verb = replace ? "INSERT OR REPLACE" : "INSERT";
        return $"{verb} INTO {LocalDatabase.QuoteIdentifier(desc.TableName)} ({cols}) VALUES ({vals});";
    }

    public static string BuildUpdateSql<T>(ISqlTableDescriptor<T> desc)
    {
        if (string.IsNullOrEmpty(desc.PrimaryKeyColumn))
            throw new InvalidOperationException($"Table '{desc.TableName}' must define a [PrimaryKey] column for Update.");

        var sets = new StringBuilder();
        int count = 0;
        for (int i = 0; i < desc.Columns.Count; i++)
        {
            SqlColumnDef col = desc.Columns[i];
            if (col.IsPrimaryKey)
                continue;
            if (count > 0)
                sets.Append(", ");
            sets.Append(LocalDatabase.QuoteIdentifier(col.ColumnName)).Append(" = ?");
            count++;
        }
        return $"UPDATE {LocalDatabase.QuoteIdentifier(desc.TableName)} SET {sets} WHERE {LocalDatabase.QuoteIdentifier(desc.PrimaryKeyColumn)} = ?;";
    }

    private static string FormatDefaultValue(object? value) => value switch
    {
        null => "NULL",
        bool b => b ? "1" : "0",
        string s => "'" + s.Replace("'", "''", StringComparison.Ordinal) + "'",
        float f => f.ToString("R", CultureInfo.InvariantCulture),
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        IFormattable fmt => fmt.ToString(null, CultureInfo.InvariantCulture),
        _ => "'" + value.ToString()?.Replace("'", "''", StringComparison.Ordinal) + "'",
    };
}
