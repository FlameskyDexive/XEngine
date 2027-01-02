// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Runtime.CompilerServices;

namespace XEngine.Pool;

/// <summary>
/// Shared static pool for arbitrary reference types with parameterless constructors, skipping
/// duplicate-release collection checks for maximum throughput in verified call sites.
/// </summary>
/// <typeparam name="T">Reference type with a public parameterless constructor.</typeparam>
public class UnsafeGenericPool<T> where T : class, new()
{
    private static readonly ObjectPool<T> s_pool = new(createFunc: static () => new T(), collectionCheck: false);

    /// <summary>Gets an instance from the shared pool.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T Get() => s_pool.Get();

    /// <summary>Gets an instance wrapped in an auto-releasing <see cref="PooledObject{T}"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PooledObject<T> Get(out T value) => s_pool.Get(out value);

    /// <summary>Returns <paramref name="toRelease"/> to the shared pool.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Release(T toRelease) => s_pool.Release(toRelease);
}
