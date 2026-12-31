// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Echo;

namespace XEngine.Runtime;

/// <summary>
/// Records a component added to a GameObject inside a prefab variant or prefab instance.
/// </summary>
[Serializable]
public class AddedComponentOverride
{
    /// <summary>
    /// Source identifier of the target GameObject in the prefab hierarchy (<see cref="Guid.Empty"/> targets the prefab root).
    /// </summary>
    [SerializeField] public Guid TargetObjectSourceId;

    /// <summary>
    /// Stable identifier assigned to the added component so child variants and scene instances can address its fields.
    /// </summary>
    [SerializeField] public Guid AddedComponentId;

    /// <summary>Insertion index within the target GameObject's component list (-1 appends at end).</summary>
    [SerializeField] public int InsertIndex = -1;

    /// <summary>Serialized component payload in Echo format.</summary>
    [SerializeField] public EchoObject ComponentData = EchoObject.NewCompound();
}

/// <summary>
/// Records an inherited component removed from a GameObject inside a prefab variant or prefab instance.
/// </summary>
[Serializable]
public class RemovedComponentOverride
{
    /// <summary>
    /// Source identifier of the target GameObject in the prefab hierarchy (<see cref="Guid.Empty"/> targets the prefab root).
    /// </summary>
    [SerializeField] public Guid TargetObjectSourceId;

    /// <summary>Source identifier of the inherited component that was removed.</summary>
    [SerializeField] public Guid SourceComponentId;
}

/// <summary>
/// Records a child GameObject subtree added to a prefab variant or prefab instance.
/// </summary>
[Serializable]
public class AddedGameObjectOverride
{
    /// <summary>
    /// Source identifier of the parent GameObject in the prefab hierarchy (<see cref="Guid.Empty"/> targets the prefab root).
    /// </summary>
    [SerializeField] public Guid ParentSourceId;

    /// <summary>Stable identifier of the added GameObject subtree root.</summary>
    [SerializeField] public Guid AddedGameObjectId;

    /// <summary>Sibling index within the parent's children list (-1 appends at end).</summary>
    [SerializeField] public int SiblingIndex = -1;

    /// <summary>Serialized GameObject subtree payload in Echo format.</summary>
    [SerializeField] public EchoObject GameObjectData = EchoObject.NewCompound();
}

/// <summary>
/// Records an inherited child GameObject removed from a prefab variant.
/// </summary>
[Serializable]
public class RemovedGameObjectOverride
{
    /// <summary>Source identifier of the inherited GameObject that was removed.</summary>
    [SerializeField] public Guid TargetObjectSourceId;
}

/// <summary>
/// Sparse delta representation persisted on disk for a Prefab Variant (<c>"$prefabFormat": "variant"</c>).
/// At import time, <c>PrefabImporter</c> resolves the base chain and applies these overrides onto a
/// baked <c>GameObjectData</c> tree so runtime instantiation has zero variant-resolution overhead.
/// </summary>
[Serializable]
public class PrefabVariantData
{
    public const string FormatKey = "$prefabFormat";
    public const string VariantFormatValue = "variant";

    [SerializeField] public Guid BasePrefabAssetId;
    [SerializeField] public List<PropertyOverride> PropertyOverrides = [];
    [SerializeField] public List<AddedComponentOverride> AddedComponents = [];
    [SerializeField] public List<RemovedComponentOverride> RemovedComponents = [];
    [SerializeField] public List<AddedGameObjectOverride> AddedGameObjects = [];
    [SerializeField] public List<RemovedGameObjectOverride> RemovedGameObjects = [];
}
