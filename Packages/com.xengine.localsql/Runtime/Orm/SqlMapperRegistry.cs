// This file is part of the XEngine Game Engine (com.xengine.localsql package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.Loader;
using XEngine.Runtime;

namespace XEngine.LocalSql;

/// <summary>
/// Registry mapping CLR entity types to <see cref="ISqlTableDescriptor{T}"/> instances.
/// Supports explicit NativeAOT-safe registration with cached reflection fallback on JIT/Editor.
/// </summary>
public static class SqlMapperRegistry
{
    private static readonly object s_lock = new();
    private static readonly Dictionary<Type, object> s_descriptors = new();

    public static void Register<T>(ISqlTableDescriptor<T> descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        lock (s_lock)
            s_descriptors[typeof(T)] = descriptor;
    }

    public static ISqlTableDescriptor<T> GetDescriptor<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] T>()
    {
        Type type = typeof(T);
        lock (s_lock)
        {
            if (s_descriptors.TryGetValue(type, out object? existing))
                return (ISqlTableDescriptor<T>)existing;

            var created = new SqlReflectionTableDescriptor<T>();
            s_descriptors[type] = created;
            return created;
        }
    }

    [OnAssemblyUnload]
    internal static void ClearCollectibleOnReload()
    {
        lock (s_lock)
        {
            var toRemove = new List<Type>();
            foreach (KeyValuePair<Type, object> pair in s_descriptors)
            {
                AssemblyLoadContext? typeAlc = AssemblyLoadContext.GetLoadContext(pair.Key.Assembly);
                AssemblyLoadContext? descAlc = AssemblyLoadContext.GetLoadContext(pair.Value.GetType().Assembly);
                if ((typeAlc != null && typeAlc.IsCollectible) || (descAlc != null && descAlc.IsCollectible))
                    toRemove.Add(pair.Key);
            }
            for (int i = 0; i < toRemove.Count; i++)
                s_descriptors.Remove(toRemove[i]);
        }
    }
}
