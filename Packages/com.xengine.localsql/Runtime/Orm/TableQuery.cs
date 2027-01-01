// This file is part of the XEngine Game Engine (com.xengine.localsql package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Threading;
using XEngine.Async;

namespace XEngine.LocalSql;

/// <summary>
/// Zero-LINQ, NativeAOT-friendly fluent query builder over a mapped SQLite table.
/// Uses parameterized SQL predicates rather than runtime expression-tree translation.
/// </summary>
public sealed class TableQuery<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] T>
    where T : new()
{
    private readonly LocalDatabase _db;
    private readonly ISqlTableDescriptor<T> _desc;
    private readonly List<string> _whereClauses = new();
    private readonly List<object?> _args = new();
    private readonly List<string> _orderClauses = new();
    private int? _limit;
    private int? _offset;

    internal TableQuery(LocalDatabase db, ISqlTableDescriptor<T> desc)
    {
        _db = db;
        _desc = desc;
    }

    public TableQuery<T> Where(string sqlPredicate, params object?[] args)
    {
        if (string.IsNullOrWhiteSpace(sqlPredicate))
            throw new ArgumentException("WHERE predicate cannot be empty.", nameof(sqlPredicate));
        _whereClauses.Add("(" + sqlPredicate + ")");
        if (args != null)
        {
            for (int i = 0; i < args.Length; i++)
                _args.Add(args[i]);
        }
        return this;
    }

    public TableQuery<T> OrderBy(string sqlOrderExpression)
    {
        if (!string.IsNullOrWhiteSpace(sqlOrderExpression))
            _orderClauses.Add(sqlOrderExpression);
        return this;
    }

    public TableQuery<T> Limit(int count)
    {
        _limit = Math.Max(0, count);
        return this;
    }

    public TableQuery<T> Offset(int count)
    {
        _offset = Math.Max(0, count);
        return this;
    }

    public string ToSql()
    {
        var sb = new StringBuilder();
        sb.Append("SELECT * FROM ").Append(LocalDatabase.QuoteIdentifier(_desc.TableName));
        AppendFilterClauses(sb);
        if (_orderClauses.Count > 0)
        {
            sb.Append(" ORDER BY ");
            for (int i = 0; i < _orderClauses.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append(_orderClauses[i]);
            }
        }
        if (_limit.HasValue)
            sb.Append(" LIMIT ").Append(_limit.Value.ToString(CultureInfo.InvariantCulture));
        if (_offset.HasValue)
        {
            if (!_limit.HasValue) sb.Append(" LIMIT -1");
            sb.Append(" OFFSET ").Append(_offset.Value.ToString(CultureInfo.InvariantCulture));
        }
        sb.Append(';');
        return sb.ToString();
    }

    public List<T> ToList() => _db.Query<T>(ToSql(), _args);

    public XTask<List<T>> ToListAsync(CancellationToken cancellationToken = default)
        => _db.QueryAsync<T>(ToSql(), cancellationToken, _args.ToArray());

    public T? FirstOrDefault()
    {
        int? previousLimit = _limit;
        _limit = 1;
        try
        {
            List<T> list = _db.Query<T>(ToSql(), _args);
            return list.Count > 0 ? list[0] : default;
        }
        finally
        {
            _limit = previousLimit;
        }
    }

    public long Count()
    {
        var sb = new StringBuilder();
        sb.Append("SELECT COUNT(*) FROM ").Append(LocalDatabase.QuoteIdentifier(_desc.TableName));
        AppendFilterClauses(sb);
        sb.Append(';');
        return _db.ExecuteScalar<long>(sb.ToString(), _args);
    }

    private void AppendFilterClauses(StringBuilder sb)
    {
        if (_whereClauses.Count == 0)
            return;
        sb.Append(" WHERE ");
        for (int i = 0; i < _whereClauses.Count; i++)
        {
            if (i > 0) sb.Append(" AND ");
            sb.Append(_whereClauses[i]);
        }
    }
}
