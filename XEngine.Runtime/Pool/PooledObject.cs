// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Runtime.CompilerServices;

namespace XEngine.Pool;

/// <summary>
/// Zero-allocation RAII handle returned by <see cref="IObjectPool{T}.Get(out T)"/>.
/// Disposing the struct returns the leased instance back to its owning pool.
/// </summary>
/// <typeparam name="T">Reference type leased from the pool.</typeparam>
public readonly struct PooledObject<T> : IDisposable where T : class
{
    private readonly T? _toReturn;
    private readonly IObjectPool<T>? _pool;

    /// <summary>Creates a scoped release handle for <paramref name="value"/> owned by <paramref name="pool"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public PooledObject(T value, IObjectPool<T> pool)
    {
        _toReturn = value;
        _pool = pool;
    }

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void IDisposable.Dispose()
    {
        if (_pool != null && _toReturn != null)
            _pool.Release(_toReturn);
    }
}
