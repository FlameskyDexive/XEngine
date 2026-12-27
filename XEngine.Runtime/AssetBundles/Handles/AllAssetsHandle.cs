// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

namespace XEngine.Runtime.AssetBundles;

/// <summary>
/// Handle for a multi-asset bundle load obtained from <see cref="AssetPackage.LoadAllAssetsAsync{T}"/>.
/// Read <see cref="AllAssetObjects"/> or call <see cref="GetAssetObjects{T}"/> after
/// <see cref="AssetHandleBase.IsDone"/>; call <see cref="AssetHandleBase.Release"/> when done.
/// </summary>
public sealed class AllAssetsHandle : AssetHandleBase
{
    private readonly AllAssetsProvider _provider;

    internal AllAssetsHandle(AllAssetsProvider provider) : base(provider) => _provider = provider;

    /// <summary>All loaded assets matching the requested type, or empty if incomplete/failed.</summary>
    public IReadOnlyList<EngineObject> AllAssetObjects => _provider.AllAssetsResult;

    /// <summary>Returns all loaded assets cast to <typeparamref name="T"/>.</summary>
    public T[] GetAssetObjects<T>() where T : EngineObject
    {
        var source = _provider.AllAssetsResult;
        if (source.Count == 0) return Array.Empty<T>();

        int count = 0;
        for (int i = 0; i < source.Count; i++)
            if (source[i] is T) count++;

        if (count == 0) return Array.Empty<T>();

        var result = new T[count];
        int idx = 0;
        for (int i = 0; i < source.Count; i++)
            if (source[i] is T typed) result[idx++] = typed;
        return result;
    }
}
