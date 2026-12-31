// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Editor.Importers;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor;

/// <summary>
/// Marks an <see cref="AssetPostprocessor"/> (or <see cref="AssetModificationProcessor"/>) type
/// for explicit manual registration only (skipped by automatic <see cref="EditorRegistries"/>
/// AppDomain discovery). Useful for isolated test suites.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ManualPostprocessorRegistrationAttribute : Attribute
{
}

/// <summary>
/// Base class for user-authored editor scripts that hook into the asset import pipeline
/// (aligned with Unity 6/7 <c>AssetPostprocessor</c>).
/// <para>
/// Subclass this type inside an Editor script assembly and override any <c>OnPreprocess*</c> or
/// <c>OnPostprocess*</c> callbacks. Override <see cref="GetVersion"/> whenever rules change so
/// previously cached assets automatically reimport, and <see cref="GetPostprocessOrder"/> to
/// control execution order across multiple postprocessors.
/// </para>
/// <para>
/// Batch notifications can also be received by declaring a static method:
/// <c>static void OnPostprocessAllAssets(string[] importedAssets, string[] deletedAssets,
/// string[] movedAssets, string[] movedFromAssetPaths[, bool didDomainReload])</c>.
/// </para>
/// </summary>
public abstract class AssetPostprocessor
{
    /// <summary>Unity-style project path of the asset being imported (e.g. <c>"Assets/Textures/Hero.png"</c>).</summary>
    public string AssetPath { get; internal set; } = "";

    /// <summary>Bound <see cref="Importers.AssetImporter"/> instance for this import.</summary>
    public AssetImporter AssetImporter { get; internal set; } = null!;

    /// <summary>Active <see cref="ImportContext"/> for adding dependencies or inspecting sub-assets.</summary>
    public ImportContext Context { get; internal set; } = null!;

    /// <summary>Convenience cast when importing a texture or cubemap.</summary>
    public TextureImporter? TextureImporter => AssetImporter as TextureImporter;

    /// <summary>Convenience cast when importing a 3D model (.fbx/.gltf/.glb/.obj).</summary>
    public EditorModelImporter? ModelImporter => AssetImporter as EditorModelImporter;

    /// <summary>Convenience cast when importing an audio clip (.wav/.mp3/.ogg/.flac).</summary>
    public AudioImporter? AudioImporter => AssetImporter as AudioImporter;

    /// <summary>Execution order relative to other postprocessors. Lower values run first.</summary>
    public virtual int GetPostprocessOrder() => 0;

    /// <summary>
    /// Version number folded into the asset cache fingerprint. Increment this whenever preprocess
    /// or postprocess logic changes so affected assets automatically reimport.
    /// </summary>
    public virtual uint GetVersion() => 0;

    // ---- Preprocess hooks (run before importer.Import(ctx)) ----

    /// <summary>Called before any asset type is imported.</summary>
    public virtual void OnPreprocessAsset() { }

    /// <summary>Called before <see cref="Importers.TextureImporter"/> decodes a texture or cubemap.</summary>
    public virtual void OnPreprocessTexture() { }

    /// <summary>Called before <see cref="Importers.EditorModelImporter"/> imports a 3D model.</summary>
    public virtual void OnPreprocessModel() { }

    /// <summary>Called before <see cref="Importers.AudioImporter"/> decodes an audio clip.</summary>
    public virtual void OnPreprocessAudio() { }

    /// <summary>Called before model animation clips are processed.</summary>
    public virtual void OnPreprocessAnimation() { }

    // ---- Postprocess hooks (run on main thread BEFORE cache serialization) ----

    /// <summary>Called after a <see cref="Texture2D"/> is imported and before it is cached.</summary>
    public virtual void OnPostprocessTexture(Texture2D texture) { }

    /// <summary>Called after a <see cref="Cubemap"/> is imported and before it is cached.</summary>
    public virtual void OnPostprocessCubemap(Cubemap texture) { }

    /// <summary>Called after sprite sub-assets are sliced from a <see cref="Texture2D"/>.</summary>
    public virtual void OnPostprocessSprites(Texture2D texture, Sprite[] sprites) { }

    /// <summary>
    /// Called for each material slot on a model renderer before material remapping finishes.
    /// Return a replacement <see cref="Material"/> asset (with a valid <see cref="EngineObject.AssetID"/>)
    /// to override the material assignment, or <c>null</c> to keep the default. First non-null wins.
    /// </summary>
    public virtual Material? OnAssignMaterialModel(Material material, MonoBehaviour renderer) => null;

    /// <summary>Called after a <see cref="Material"/> asset or model material sub-asset is imported.</summary>
    public virtual void OnPostprocessMaterial(Material material) { }

    /// <summary>Called for each imported <see cref="AnimationClip"/> on a model.</summary>
    public virtual void OnPostprocessAnimation(GameObject root, AnimationClip clip) { }

    /// <summary>Called on a model's mesh hierarchy before <see cref="OnPostprocessModel"/>.</summary>
    public virtual void OnPostprocessMeshHierarchy(GameObject root) { }

    /// <summary>
    /// Called on the imported model's live <see cref="GameObject"/> hierarchy BEFORE it is
    /// serialized into <see cref="PrefabAsset.GameObjectData"/>.
    /// </summary>
    public virtual void OnPostprocessModel(GameObject root) { }

    /// <summary>Called after an <see cref="AudioClip"/> is imported and before it is cached.</summary>
    public virtual void OnPostprocessAudio(AudioClip clip) { }

    /// <summary>Called after a <c>.prefab</c> file is imported, allowing edits to the root <see cref="GameObject"/> before caching.</summary>
    public virtual void OnPostprocessPrefab(GameObject root) { }
}
