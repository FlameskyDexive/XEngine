// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

namespace XEngine.Pool;

/// <summary>
/// Common contract for object pools that recycle reference-type instances without recurring GC allocations.
/// </summary>
/// <typeparam name="T">Reference type managed by the pool.</typeparam>
public interface IObjectPool<T> where T : class
{
    /// <summary>Number of inactive instances currently retained in the pool.</summary>
    int CountInactive { get; }

    /// <summary>Gets an instance from the pool, creating a new one if the pool is empty.</summary>
    T Get();

    /// <summary>
    /// Gets an instance from the pool and returns a <see cref="PooledObject{T}"/> handle that
    /// automatically releases <paramref name="v"/> back to the pool when disposed.
    /// </summary>
    PooledObject<T> Get(out T v);

    /// <summary>Returns an instance to the pool so it can be reused by a subsequent <see cref="Get()"/> call.</summary>
    void Release(T element);

    /// <summary>Removes all pooled instances and invokes the destroy callback for each, if configured.</summary>
    void Clear();
}
