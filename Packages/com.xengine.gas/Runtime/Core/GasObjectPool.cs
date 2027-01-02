// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

namespace XEngine.GAS;

/// <summary>Contract for objects stored in <see cref="GasObjectPool{T}"/>.</summary>
public interface IGasPoolable
{
    /// <summary>Clears all references and mutable state before returning to the pool.</summary>
    void ResetForPool();
}

/// <summary>
/// Bounded, explicit-ownership object pool for short-lived GAS specs and contexts.
/// Drops excess returns once <see cref="MaxCapacity"/> is reached so retained memory stays bounded.
/// </summary>
public sealed class GasObjectPool<T> where T : class, IGasPoolable
{
    private readonly Stack<T> _stack;
    private readonly Func<T> _factory;
    private readonly int _maxCapacity;

    public GasObjectPool(Func<T> factory, int maxCapacity = 256, int prewarm = 0)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        if (maxCapacity < 0)
            throw new ArgumentOutOfRangeException(nameof(maxCapacity));
        _maxCapacity = maxCapacity;
        _stack = new Stack<T>(prewarm > 0 ? Math.Min(prewarm, maxCapacity) : 16);

        int count = Math.Min(prewarm, maxCapacity);
        for (int i = 0; i < count; i++)
            _stack.Push(_factory());
    }

    public int Count => _stack.Count;
    public int MaxCapacity => _maxCapacity;

    public T Rent()
    {
        if (_stack.Count > 0)
            return _stack.Pop();
        return _factory();
    }

    public void Return(T? item)
    {
        if (item == null)
            return;
        item.ResetForPool();
        if (_stack.Count < _maxCapacity)
            _stack.Push(item);
    }

    public void Clear() => _stack.Clear();
}
