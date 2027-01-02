// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace XEngine.Pool;

/// <summary>
/// A stack-backed, single-threaded object pool aligned with modern engine pooling semantics.
/// <para>
/// Not thread-safe by design so hot paths pay zero lock overhead. Always rent and release from the
/// owning thread (typically the main thread).
/// </para>
/// </summary>
/// <typeparam name="T">Reference type managed by the pool.</typeparam>
public class ObjectPool<T> : IDisposable, IObjectPool<T> where T : class
{
    private readonly List<T> _list;
    private readonly Func<T> _createFunc;
    private readonly Action<T>? _actionOnGet;
    private readonly Action<T>? _actionOnRelease;
    private readonly Action<T>? _actionOnDestroy;
    private readonly int _maxSize;
    private readonly bool _collectionCheck;
    private T? _freshlyReleased;

    /// <summary>Total number of active and inactive objects tracked by this pool.</summary>
    public int CountAll { get; private set; }

    /// <summary>Number of objects currently leased out and not yet returned.</summary>
    public int CountActive => CountAll - CountInactive;

    /// <inheritdoc />
    public int CountInactive => _list.Count + (_freshlyReleased != null ? 1 : 0);

    /// <summary>Creates a new <see cref="ObjectPool{T}"/>.</summary>
    /// <param name="createFunc">Factory invoked when the pool is empty.</param>
    /// <param name="actionOnGet">Optional callback invoked when an object is retrieved from the pool.</param>
    /// <param name="actionOnRelease">Optional callback invoked when an object is returned to the pool.</param>
    /// <param name="actionOnDestroy">Optional callback invoked when an object is discarded due to capacity limit or <see cref="Clear"/>.</param>
    /// <param name="collectionCheck">When true, throws <see cref="InvalidOperationException"/> if the same reference is released twice.</param>
    /// <param name="defaultCapacity">Initial backing list capacity.</param>
    /// <param name="maxSize">Maximum number of inactive instances retained in the pool. Excess releases are destroyed.</param>
    public ObjectPool(
        Func<T> createFunc,
        Action<T>? actionOnGet = null,
        Action<T>? actionOnRelease = null,
        Action<T>? actionOnDestroy = null,
        bool collectionCheck = true,
        int defaultCapacity = 10,
        int maxSize = 10000)
    {
        ArgumentNullException.ThrowIfNull(createFunc);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxSize);
        ArgumentOutOfRangeException.ThrowIfNegative(defaultCapacity);

        _list = new List<T>(defaultCapacity);
        _createFunc = createFunc;
        _maxSize = maxSize;
        _actionOnGet = actionOnGet;
        _actionOnRelease = actionOnRelease;
        _actionOnDestroy = actionOnDestroy;
        _collectionCheck = collectionCheck;
    }

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public T Get()
    {
        T element;
        if (_freshlyReleased != null)
        {
            element = _freshlyReleased;
            _freshlyReleased = null;
        }
        else if (_list.Count == 0)
        {
            element = _createFunc();
            CountAll++;
        }
        else
        {
            int index = _list.Count - 1;
            element = _list[index];
            _list.RemoveAt(index);
        }

        _actionOnGet?.Invoke(element);
        return element;
    }

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public PooledObject<T> Get(out T v) => new(v = Get(), this);

    /// <inheritdoc />
    public void Release(T element)
    {
        if (element == null)
            ThrowArgumentNull(nameof(element));

        if (_collectionCheck)
            EnsureNotAlreadyPooled(element);

        _actionOnRelease?.Invoke(element);

        if (_freshlyReleased == null)
        {
            _freshlyReleased = element;
        }
        else if (CountInactive < _maxSize)
        {
            _list.Add(element);
        }
        else
        {
            CountAll--;
            _actionOnDestroy?.Invoke(element);
        }
    }

    /// <inheritdoc />
    public void Clear()
    {
        if (_actionOnDestroy != null)
        {
            for (int i = 0; i < _list.Count; i++)
                _actionOnDestroy(_list[i]);

            if (_freshlyReleased != null)
                _actionOnDestroy(_freshlyReleased);
        }

        _freshlyReleased = null;
        _list.Clear();
        CountAll = 0;
    }

    /// <inheritdoc />
    public void Dispose() => Clear();

    private void EnsureNotAlreadyPooled(T element)
    {
        // Use ReferenceEquals rather than List.Contains so types overriding Equals (including
        // EngineObject subclasses) are checked by object identity, with zero enumerator allocation.
        if (ReferenceEquals(_freshlyReleased, element))
            ThrowAlreadyReleased();

        for (int i = 0; i < _list.Count; i++)
        {
            if (ReferenceEquals(_list[i], element))
                ThrowAlreadyReleased();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowAlreadyReleased()
        => throw new InvalidOperationException("Trying to release an object that has already been released to the pool.");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowArgumentNull(string paramName)
        => throw new ArgumentNullException(paramName);
}
