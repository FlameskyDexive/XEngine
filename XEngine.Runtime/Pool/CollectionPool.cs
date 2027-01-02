// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace XEngine.Pool;

/// <summary>
/// Static pool for reusable <see cref="ICollection{T}"/> types that automatically clears each
/// collection when released. Not thread-safe; intended for main-thread/single-threaded use.
/// </summary>
/// <typeparam name="TCollection">Concrete collection type with a parameterless constructor.</typeparam>
/// <typeparam name="TItem">Element type stored in <typeparamref name="TCollection"/>.</typeparam>
public class CollectionPool<TCollection, TItem>
    where TCollection : class, ICollection<TItem>, new()
{
    private static readonly ObjectPool<TCollection> s_pool = new(
        createFunc: static () => new TCollection(),
        actionOnRelease: static l => l.Clear());

    /// <summary>Gets a cleared collection instance from the pool.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TCollection Get() => s_pool.Get();

    /// <summary>Gets a cleared collection instance wrapped in an auto-releasing <see cref="PooledObject{T}"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PooledObject<TCollection> Get(out TCollection value) => s_pool.Get(out value);

    /// <summary>Clears and returns <paramref name="toRelease"/> to the pool.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Release(TCollection toRelease) => s_pool.Release(toRelease);
}
