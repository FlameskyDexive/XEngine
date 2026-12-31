// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Threading;

using XEngine.Echo;

namespace XEngine.Runtime.Resources;

/// <summary>
/// What a PrefabAsset was created from. Model imports produce prefabs too; their read-only
/// posture comes from here.
/// </summary>
public enum PrefabInstanceType
{
    /// <summary>Authored prefab — fully editable.</summary>
    Prefab,
    /// <summary>Produced by a model import (.obj/.fbx/...). Read-only as a whole; re-import instead.</summary>
    Model,
    /// <summary>Prefab variant inheriting from a base prefab, model prefab, or another variant — fully editable.</summary>
    Variant,
}

/// <summary>Unity-aligned classification of a prefab asset or instance source.</summary>
public enum PrefabAssetType
{
    NotAPrefab = 0,
    Regular = 1,
    Model = 2,
    Variant = 3,
    MissingAsset = 4,
}

/// <summary>Unity-aligned connection state of a prefab instance in a scene or prefab.</summary>
public enum PrefabInstanceStatus
{
    NotAPrefab = 0,
    Connected = 1,
    Disconnected = 2,
    MissingAsset = 3,
}

/// <summary>
/// A prefab asset containing a serialized GameObject hierarchy.
/// The GO tree is stored as raw EchoObject data and instantiated on demand.
/// </summary>
public class PrefabAsset : EngineObject
{
    [SerializeField]
    private PrefabInstanceType _instanceType = PrefabInstanceType.Prefab;

    /// <summary>What produced this prefab (authored prefab vs model import).</summary>
    public PrefabInstanceType InstanceType
    {
        get { EnsureNotDisposed(); return _instanceType; }
        set { EnsureNotDisposed(); _instanceType = value; }
    }

    /// <summary>
    /// Model imports are read-only as a whole: edit the source model and re-import instead,
    /// or create a Prefab Variant from it. Regular prefabs and variants are fully editable.
    /// </summary>
    public bool IsReadOnly => InstanceType == PrefabInstanceType.Model;

    /// <summary>Base prefab asset GUID when <see cref="InstanceType"/> is <see cref="PrefabInstanceType.Variant"/>.</summary>
    [SerializeField]
    public Guid BasePrefabAssetId;

    /// <summary>
    /// Echo text of the sparse <see cref="PrefabVariantData"/> delta when this asset is a Prefab Variant.
    /// Stored as text rather than an inline nested object graph so Echo <c>$id</c> reference tables in
    /// <see cref="GameObjectData"/> and variant payloads remain completely isolated, and runtime loads
    /// pay zero deserialization cost for editor-only variant deltas.
    /// </summary>
    [SerializeField]
    public string VariantDataEcho = "";

    /// <summary>In-memory editor-facing variant delta (populated at import time).</summary>
    [SerializeIgnore]
    public PrefabVariantData? VariantData;

    /// <summary>True when this asset is a Prefab Variant referencing a base prefab.</summary>
    public bool IsVariant => InstanceType == PrefabInstanceType.Variant && BasePrefabAssetId != Guid.Empty;

    /// <summary>The serialized GameObject hierarchy in Echo format.</summary>
    [SerializeField]
    public EchoObject GameObjectData;

    /// <summary>Build instances over multiple frames and activate them in the target scene.</summary>
    public AsyncInstantiateOperation<GameObject> InstantiateAsync(int count = 1,
        InstantiateParameters parameters = default, CancellationToken cancellationToken = default)
        => EngineObject.InstantiateAsync(this, count, parameters, cancellationToken);

    /// <summary>
    /// Instantiate a live GameObject from this prefab.
    /// The returned GO has PrefabAssetId set to this asset's GUID.
    /// Add it to a scene to make it active.
    /// </summary>
    public GameObject? Instantiate()
    {
        EnsureNotDisposed();
        if (GameObjectData == null) return null;

        // Identifiers come through intact and are traded for fresh ones by StampPrefabId, which
        // records where each object came from (SourceIdentifier) on the way. Every instance of
        // this asset therefore owns unique identities — two live instances never share one, which
        // is what ID-keyed lookups and the editor's ID-keyed UI require — while the recorded
        // pairing keeps override addressing and source matching working.
        var clone = GameObject.DeserializePreservingIdentifiers(GameObjectData);
        if (clone == null) return null;

        // Stamp all GOs with this prefab's asset ID
        StampPrefabId(clone, AssetID);

        return clone;
    }

    /// <summary>
    /// Stamps PrefabAssetId on a GO and its children, records which serialized node each object
    /// came in as, and hands out fresh identities.
    /// Skips children that already have a different PrefabAssetId (nested prefab instances).
    /// </summary>
    private static void StampPrefabId(GameObject go, Guid prefabAssetId)
    {
        if (!StampPrefabNode(go, prefabAssetId)) return;
        foreach (var child in go.Children) StampPrefabId(child, prefabAssetId);
    }

    internal static bool StampPrefabNode(GameObject go, Guid prefabAssetId)
    {
        if (go.IsPrefabInstance && go.PrefabAssetId != prefabAssetId) return false;
        go.PrefabAssetId = prefabAssetId;
        go.SetSourceIdentifier(go.Identifier);
        go.SetIdentifier(Guid.NewGuid());

        go.PrefabComponentCount = go._components.Count;
        go.PrefabChildCount = go.Children.Count;

        foreach (MonoBehaviour comp in go._components)
        {
            // The identifier the component came in under is the asset's, which it records as
            // where it came from before taking an identity of its own.
            comp.SetSourceIdentifier(comp.Identifier);
            comp.Identifier = Guid.NewGuid();
        }

        return true;
    }
}
