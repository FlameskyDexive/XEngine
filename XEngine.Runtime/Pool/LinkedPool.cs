// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Runtime.CompilerServices;

namespace XEngine.Pool;

/// <summary>
/// A linked-list-backed, single-threaded object pool that avoids internal array resizing
/// allocations by recycling its own list nodes.
/// </summary>
/// <typeparam name="T">Reference type managed by the pool.</typeparam>
public class LinkedPool<T> : IDisposable, IObjectPool<T> where T : class
{
    private sealed class LinkedPoolItem
    {
        internal LinkedPoolItem? PoolNext;
        internal T? Value;
    }

    private readonly Func<T> _createFunc;
    private readonly Action<T>? _actionOnGet;
    private readonly Action<T>? _actionOnRelease;
    private readonly Action<T>? _actionOnDestroy;
    private readonly int _limit;
    private readonly bool _collectionCheck;
    private LinkedPoolItem? _poolFirst;
    private LinkedPoolItem? _nextAvailableListItem;

    /// <inheritdoc />
    public int CountInactive { get; private set; }

    /// <summary>Creates a new <see cref="LinkedPool{T}"/>.</summary>
    public LinkedPool(
        Func<T> createFunc,
        Action<T>? actionOnGet = null,
        Action<T>? actionOnRelease = null,
        Action<T>? actionOnDestroy = null,
        bool collectionCheck = true,
        int maxSize = 10000)
    {
        ArgumentNullException.ThrowIfNull(createFunc);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxSize);

        _createFunc = createFunc;
        _actionOnGet = actionOnGet;
        _actionOnRelease = actionOnRelease;
        _actionOnDestroy = actionOnDestroy;
        _limit = maxSize;
        _collectionCheck = collectionCheck;
    }

    /// <inheritdoc />
    public T Get()
    {
        T item;
        if (_poolFirst == null)
        {
            item = _createFunc();
        }
        else
        {
            LinkedPoolItem first = _poolFirst;
            item = first.Value!;
            _poolFirst = first.PoolNext;

            // Recycle the node onto the internal freelist so steady-state Get/Release allocates 0 bytes.
            first.Value = null;
            first.PoolNext = _nextAvailableListItem;
            _nextAvailableListItem = first;
            CountInactive--;
        }

        _actionOnGet?.Invoke(item);
        return item;
    }

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public PooledObject<T> Get(out T v) => new(v = Get(), this);

    /// <inheritdoc />
    public void Release(T item)
    {
        if (item == null)
            ThrowArgumentNull(nameof(item));

        if (_collectionCheck)
        {
            for (LinkedPoolItem? cursor = _poolFirst; cursor != null; cursor = cursor.PoolNext)
            {
                if (ReferenceEquals(cursor.Value, item))
                    ThrowAlreadyReleased();
            }
        }

        _actionOnRelease?.Invoke(item);

        if (CountInactive < _limit)
        {
            LinkedPoolItem node = _nextAvailableListItem!;
            if (node == null)
            {
                node = new LinkedPoolItem();
            }
            else
            {
                _nextAvailableListItem = node.PoolNext;
            }

            node.Value = item;
            node.PoolNext = _poolFirst;
            _poolFirst = node;
            CountInactive++;
        }
        else
        {
            _actionOnDestroy?.Invoke(item);
        }
    }

    /// <inheritdoc />
    public void Clear()
    {
        if (_actionOnDestroy != null)
        {
            for (LinkedPoolItem? cursor = _poolFirst; cursor != null; cursor = cursor.PoolNext)
                _actionOnDestroy(cursor.Value!);
        }

        _poolFirst = null;
        _nextAvailableListItem = null;
        CountInactive = 0;
    }

    /// <inheritdoc />
    public void Dispose() => Clear();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowAlreadyReleased()
        => throw new InvalidOperationException("Trying to release an object that has already been released to the pool.");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowArgumentNull(string paramName)
        => throw new ArgumentNullException(paramName);
}
