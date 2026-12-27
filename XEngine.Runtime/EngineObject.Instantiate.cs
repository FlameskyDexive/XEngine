// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Threading;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime;

public struct InstantiateParameters
{
    public Transform? parent;
    public Scene? scene;
    public bool worldSpace;
    /// <summary>The caller guarantees the source will not change before the scheduler snapshots it.</summary>
    public bool originalImmutable;
}

public abstract partial class EngineObject
{
    // GameObject and component calls preserve their type. A PrefabAsset is
    // serialized hierarchy data, so its instances are GameObjects.

    public static AsyncInstantiateOperation<T> InstantiateAsync<T>(T original, CancellationToken cancellationToken = default) where T : EngineObject
        => new(original, 1, default, default, default, cancellationToken);

    public static AsyncInstantiateOperation<T> InstantiateAsync<T>(T original, Transform? parent, CancellationToken cancellationToken = default) where T : EngineObject
        => new(original, 1, default, default, new() { parent = parent }, cancellationToken);

    public static AsyncInstantiateOperation<T> InstantiateAsync<T>(T original, Float3 position, Quaternion rotation,
        CancellationToken cancellationToken = default) where T : EngineObject
        => new(original, 1, [position], [rotation], default, cancellationToken);

    public static AsyncInstantiateOperation<T> InstantiateAsync<T>(T original, Transform? parent, Float3 position, Quaternion rotation,
        CancellationToken cancellationToken = default) where T : EngineObject
        => new(original, 1, [position], [rotation], new() { parent = parent, worldSpace = true }, cancellationToken);

    public static AsyncInstantiateOperation<T> InstantiateAsync<T>(T original, int count, CancellationToken cancellationToken = default) where T : EngineObject
        => new(original, count, default, default, default, cancellationToken);

    public static AsyncInstantiateOperation<T> InstantiateAsync<T>(T original, int count, Transform? parent, CancellationToken cancellationToken = default) where T : EngineObject
        => new(original, count, default, default, new() { parent = parent }, cancellationToken);

    public static AsyncInstantiateOperation<T> InstantiateAsync<T>(T original, int count, Float3 position, Quaternion rotation,
        CancellationToken cancellationToken = default) where T : EngineObject
        => new(original, count, [position], [rotation], default, cancellationToken);

    public static AsyncInstantiateOperation<T> InstantiateAsync<T>(T original, int count, ReadOnlySpan<Float3> positions, ReadOnlySpan<Quaternion> rotations,
        CancellationToken cancellationToken = default) where T : EngineObject
        => new(original, count, positions, rotations, default, cancellationToken);

    public static AsyncInstantiateOperation<T> InstantiateAsync<T>(T original, int count, Transform? parent, Float3 position, Quaternion rotation,
        CancellationToken cancellationToken = default) where T : EngineObject
        => new(original, count, [position], [rotation], new() { parent = parent, worldSpace = true }, cancellationToken);

    public static AsyncInstantiateOperation<T> InstantiateAsync<T>(T original, int count, Transform? parent, ReadOnlySpan<Float3> positions, ReadOnlySpan<Quaternion> rotations,
        CancellationToken cancellationToken = default) where T : EngineObject
        => new(original, count, positions, rotations, new() { parent = parent, worldSpace = true }, cancellationToken);

    public static AsyncInstantiateOperation<T> InstantiateAsync<T>(T original, InstantiateParameters parameters, CancellationToken cancellationToken = default) where T : EngineObject
        => new(original, 1, default, default, parameters, cancellationToken);

    public static AsyncInstantiateOperation<T> InstantiateAsync<T>(T original, int count, InstantiateParameters parameters,
        CancellationToken cancellationToken = default) where T : EngineObject
        => new(original, count, default, default, parameters, cancellationToken);

    public static AsyncInstantiateOperation<T> InstantiateAsync<T>(T original, Float3 position, Quaternion rotation, InstantiateParameters parameters,
        CancellationToken cancellationToken = default) where T : EngineObject
        => new(original, 1, [position], [rotation], parameters, cancellationToken);

    public static AsyncInstantiateOperation<T> InstantiateAsync<T>(T original, int count, Float3 position, Quaternion rotation, InstantiateParameters parameters,
        CancellationToken cancellationToken = default) where T : EngineObject
        => new(original, count, [position], [rotation], parameters, cancellationToken);

    public static AsyncInstantiateOperation<T> InstantiateAsync<T>(T original, int count, ReadOnlySpan<Float3> positions, ReadOnlySpan<Quaternion> rotations, InstantiateParameters parameters,
        CancellationToken cancellationToken = default) where T : EngineObject
        => new(original, count, positions, rotations, parameters, cancellationToken);

    public static AsyncInstantiateOperation<GameObject> InstantiateAsync(PrefabAsset original, CancellationToken cancellationToken = default)
        => new(original, 1, default, default, default, cancellationToken);

    public static AsyncInstantiateOperation<GameObject> InstantiateAsync(PrefabAsset original, Transform? parent, CancellationToken cancellationToken = default)
        => new(original, 1, default, default, new() { parent = parent }, cancellationToken);

    public static AsyncInstantiateOperation<GameObject> InstantiateAsync(PrefabAsset original, Float3 position, Quaternion rotation,
        CancellationToken cancellationToken = default)
        => new(original, 1, [position], [rotation], default, cancellationToken);

    public static AsyncInstantiateOperation<GameObject> InstantiateAsync(PrefabAsset original, Transform? parent, Float3 position, Quaternion rotation,
        CancellationToken cancellationToken = default)
        => new(original, 1, [position], [rotation], new() { parent = parent, worldSpace = true }, cancellationToken);

    public static AsyncInstantiateOperation<GameObject> InstantiateAsync(PrefabAsset original, int count, CancellationToken cancellationToken = default)
        => new(original, count, default, default, default, cancellationToken);

    public static AsyncInstantiateOperation<GameObject> InstantiateAsync(PrefabAsset original, int count, Transform? parent,
        CancellationToken cancellationToken = default)
        => new(original, count, default, default, new() { parent = parent }, cancellationToken);

    public static AsyncInstantiateOperation<GameObject> InstantiateAsync(PrefabAsset original, int count, Float3 position, Quaternion rotation,
        CancellationToken cancellationToken = default)
        => new(original, count, [position], [rotation], default, cancellationToken);

    public static AsyncInstantiateOperation<GameObject> InstantiateAsync(PrefabAsset original, int count, ReadOnlySpan<Float3> positions, ReadOnlySpan<Quaternion> rotations,
        CancellationToken cancellationToken = default)
        => new(original, count, positions, rotations, default, cancellationToken);

    public static AsyncInstantiateOperation<GameObject> InstantiateAsync(PrefabAsset original, int count, Transform? parent, Float3 position, Quaternion rotation,
        CancellationToken cancellationToken = default)
        => new(original, count, [position], [rotation], new() { parent = parent, worldSpace = true }, cancellationToken);

    public static AsyncInstantiateOperation<GameObject> InstantiateAsync(PrefabAsset original, int count, Transform? parent, ReadOnlySpan<Float3> positions, ReadOnlySpan<Quaternion> rotations,
        CancellationToken cancellationToken = default)
        => new(original, count, positions, rotations, new() { parent = parent, worldSpace = true }, cancellationToken);

    public static AsyncInstantiateOperation<GameObject> InstantiateAsync(PrefabAsset original, InstantiateParameters parameters,
        CancellationToken cancellationToken = default)
        => new(original, 1, default, default, parameters, cancellationToken);

    public static AsyncInstantiateOperation<GameObject> InstantiateAsync(PrefabAsset original, int count, InstantiateParameters parameters,
        CancellationToken cancellationToken = default)
        => new(original, count, default, default, parameters, cancellationToken);

    public static AsyncInstantiateOperation<GameObject> InstantiateAsync(PrefabAsset original, Float3 position, Quaternion rotation, InstantiateParameters parameters,
        CancellationToken cancellationToken = default)
        => new(original, 1, [position], [rotation], parameters, cancellationToken);

    public static AsyncInstantiateOperation<GameObject> InstantiateAsync(PrefabAsset original, int count, Float3 position, Quaternion rotation, InstantiateParameters parameters,
        CancellationToken cancellationToken = default)
        => new(original, count, [position], [rotation], parameters, cancellationToken);

    public static AsyncInstantiateOperation<GameObject> InstantiateAsync(PrefabAsset original, int count, ReadOnlySpan<Float3> positions, ReadOnlySpan<Quaternion> rotations, InstantiateParameters parameters,
        CancellationToken cancellationToken = default)
        => new(original, count, positions, rotations, parameters, cancellationToken);

    /// <summary>Stream a prefab by GUID before constructing it. This never resolves AssetRef.Res synchronously.</summary>
    public static AsyncInstantiateOperation<GameObject> InstantiateAsync(AssetRef<PrefabAsset> original,
        int count = 1, InstantiateParameters parameters = default, CancellationToken cancellationToken = default)
        => new(original, count, parameters, cancellationToken);
}
