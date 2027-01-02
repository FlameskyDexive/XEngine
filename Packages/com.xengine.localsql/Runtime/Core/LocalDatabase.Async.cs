// This file is part of the XEngine Game Engine (com.xengine.localsql package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using XEngine.Async;

namespace XEngine.LocalSql;

/// <summary>
/// <see cref="XTask"/>-native asynchronous APIs for <see cref="LocalDatabase"/>.
/// Work executes on the thread pool under the connection lock and resumes on the engine main thread.
/// </summary>
public sealed partial class LocalDatabase
{
    public async XTask<SqlExecutionResult> ExecuteAsync(
        string sql,
        CancellationToken cancellationToken = default,
        params object?[] args)
    {
        await XTask.SwitchToThreadPool();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Execute(sql, args);
        }
        finally
        {
            await XTask.SwitchToMainThread(FrameTiming.Update, cancellationToken);
        }
    }

    public async XTask<T?> ExecuteScalarAsync<T>(
        string sql,
        CancellationToken cancellationToken = default,
        params object?[] args)
    {
        await XTask.SwitchToThreadPool();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ExecuteScalar<T>(sql, args);
        }
        finally
        {
            await XTask.SwitchToMainThread(FrameTiming.Update, cancellationToken);
        }
    }

    public async XTask<SqlResultTable> QueryTableAsync(
        string sql,
        CancellationToken cancellationToken = default,
        params object?[] args)
    {
        await XTask.SwitchToThreadPool();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return QueryTable(sql, args);
        }
        finally
        {
            await XTask.SwitchToMainThread(FrameTiming.Update, cancellationToken);
        }
    }

    public async XTask<List<T>> QueryAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] T>(
        string sql,
        CancellationToken cancellationToken = default,
        params object?[] args) where T : new()
    {
        await XTask.SwitchToThreadPool();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Query<T>(sql, args);
        }
        finally
        {
            await XTask.SwitchToMainThread(FrameTiming.Update, cancellationToken);
        }
    }

    public async XTask<SqlExecutionResult> InsertAllAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] T>(
        IReadOnlyList<T> items,
        bool replace = false,
        CancellationToken cancellationToken = default)
    {
        await XTask.SwitchToThreadPool();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return InsertAll(items, replace);
        }
        finally
        {
            await XTask.SwitchToMainThread(FrameTiming.Update, cancellationToken);
        }
    }

    public async XTask RunInTransactionAsync(Action action, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        await XTask.SwitchToThreadPool();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            RunInTransaction(action);
        }
        finally
        {
            await XTask.SwitchToMainThread(FrameTiming.Update, cancellationToken);
        }
    }

    public async XTask RekeyAsync(SqlEncryptionOptions? newEncryption, CancellationToken cancellationToken = default)
    {
        await XTask.SwitchToThreadPool();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            Rekey(newEncryption);
        }
        finally
        {
            await XTask.SwitchToMainThread(FrameTiming.Update, cancellationToken);
        }
    }
}
