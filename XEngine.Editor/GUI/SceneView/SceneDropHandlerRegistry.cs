using System;
using System.IO;
using System.Reflection;

using XEngine.Editor.Core;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.Theming;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Editor.GUI.SceneView;

[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public class SceneDropHandlerAttribute : Attribute
{
    public Type TargetType { get; }
    public int Order { get; set; }
    public SceneDropHandlerAttribute(Type targetType) => TargetType = targetType;
}

public struct SceneDropContext
{
    public Scene Scene;
    public EditorCamera Camera;
    public Float2 MouseLocal;
    public Float2 PanelSize;
}

public interface ISceneDropHandler
{
    string DropHint { get; }
    void Handle(AssetDragPayload payload, SceneDropContext context);
}

// ================================================================
//  Built-in scene drop handlers
// ================================================================

[SceneDropHandler(typeof(Scene), Order = 0)]
internal class SceneAssetDropHandler : ISceneDropHandler
{
    public string DropHint => $"{EditorIcons.ArrowDown}  Drop to open scene";
    public void Handle(AssetDragPayload payload, SceneDropContext context)
    {
        var entry = EditorAssetBackend.Instance?.GetEntry(payload.AssetGuid);
        if (entry != null) EditorSceneManager.OpenScene(entry.Path);
    }
}

[SceneDropHandler(typeof(Material), Order = 10)]
internal class MaterialDropHandler : ISceneDropHandler
{
    public string DropHint => $"{EditorIcons.ArrowDown}  Drop on object to assign, on empty space to create a sphere";
    public void Handle(AssetDragPayload payload, SceneDropContext context)
    {
        var mat = Runtime.AssetDatabase.Get(payload.AssetGuid) as Material;
        if (mat == null) return;
        var hitGO = SceneViewPanel.PickObjectAt(context.Scene, context.Camera, context.MouseLocal, context.PanelSize);
        Float3 dropPos = hitGO == null
            ? SceneViewPanel.GetDropPosition(context.Scene, context.Camera, context.MouseLocal, context.PanelSize)
            : Float3.Zero;
        Apply(context.Scene, mat, hitGO, dropPos);
    }

    /// <summary>A renderer under the pointer takes the material; otherwise Unity creates a sphere
    /// carrying it at the drop position.</summary>
    internal static void Apply(Scene scene, Material material, GameObject? hit, Float3 dropPosition)
    {
        if (hit != null)
        {
            ApplyToGameObject(hit, material);
            return;
        }
        HierarchyPanel.SpawnMaterialInScene(scene, material, dropPosition);
    }

    internal static bool ApplyToGameObject(GameObject target, Material material)
    {
        var meshRenderer = target.GetComponent<MeshRenderer>();
        if (meshRenderer != null)
        {
            Undo.Snapshot(meshRenderer);
            meshRenderer.Material = material;
            EditorSceneManager.MarkDirty();
            return true;
        }
        var skinned = target.GetComponent<SkinnedMeshRenderer>();
        if (skinned != null)
        {
            Undo.Snapshot(skinned);
            if (skinned.Materials.Count == 0) skinned.Materials.Add(material);
            else skinned.Materials[0] = material;
            EditorSceneManager.MarkDirty();
            return true;
        }
        return false;
    }
}

[SceneDropHandler(typeof(Mesh), Order = 21)]
internal class MeshDropHandler : ISceneDropHandler
{
    public string DropHint => $"{EditorIcons.ArrowDown}  Drop to spawn in scene";
    public void Handle(AssetDragPayload payload, SceneDropContext context)
    {
        Float3 dropPos = SceneViewPanel.GetDropPosition(context.Scene, context.Camera, context.MouseLocal, context.PanelSize);
        HierarchyPanel.SpawnAssetInScene(payload, null, dropPos);
    }
}

[SceneDropHandler(typeof(PrefabAsset), Order = 22)]
internal class PrefabDropHandler : ISceneDropHandler
{
    public string DropHint => $"{EditorIcons.ArrowDown}  Drop to spawn in scene";
    public void Handle(AssetDragPayload payload, SceneDropContext context)
    {
        Float3 dropPos = SceneViewPanel.GetDropPosition(context.Scene, context.Camera, context.MouseLocal, context.PanelSize);
        HierarchyPanel.SpawnAssetInScene(payload, null, dropPos);
    }
}

[SceneDropHandler(typeof(Sprite), Order = 23)]
internal class SpriteDropHandler : ISceneDropHandler
{
    public string DropHint => $"{EditorIcons.ArrowDown}  Drop to spawn in scene";
    public void Handle(AssetDragPayload payload, SceneDropContext context)
    {
        Float3 dropPos = SceneViewPanel.GetDropPosition(context.Scene, context.Camera, context.MouseLocal, context.PanelSize);
        HierarchyPanel.SpawnAssetInScene(payload, null, dropPos);
    }
}

[SceneDropHandler(typeof(AudioClip), Order = 24)]
internal class AudioClipDropHandler : ISceneDropHandler
{
    public string DropHint => $"{EditorIcons.Music}  Drop to spawn AudioSource in scene";
    public void Handle(AssetDragPayload payload, SceneDropContext context)
    {
        Float3 dropPos = SceneViewPanel.GetDropPosition(context.Scene, context.Camera, context.MouseLocal, context.PanelSize);
        HierarchyPanel.SpawnAssetInScene(payload, null, dropPos);
    }
}

[SceneDropHandler(typeof(Texture2D), Order = 25)]
internal class Texture2DDropHandler : ISceneDropHandler
{
    public string DropHint => $"{EditorIcons.Image}  Drop to spawn textured quad in scene";
    public void Handle(AssetDragPayload payload, SceneDropContext context)
    {
        Float3 dropPos = SceneViewPanel.GetDropPosition(context.Scene, context.Camera, context.MouseLocal, context.PanelSize);
        HierarchyPanel.SpawnAssetInScene(payload, null, dropPos);
    }
}

[SceneDropHandler(typeof(Cubemap), Order = 26)]
internal class CubemapDropHandler : ISceneDropHandler
{
    public string DropHint => $"{EditorIcons.Globe}  Drop to assign scene skybox";
    public void Handle(AssetDragPayload payload, SceneDropContext context)
    {
        var cubemap = Runtime.AssetDatabase.Get(payload.AssetGuid) as Cubemap;
        if (cubemap == null) return;
        ApplyToScene(context.Scene, cubemap);
    }

    internal static void ApplyToScene(Scene scene, Cubemap cubemap)
    {
        var previous = scene.Skybox;
        var skyMat = new Material(Shader.LoadDefault(DefaultShader.CubemapSkybox))
        {
            Name = $"{(string.IsNullOrEmpty(cubemap.Name) ? "Cubemap" : cubemap.Name)} Skybox",
        };
        skyMat.SetTextureCube("_CubeMap", cubemap);
        var next = previous;
        next.Mode = Scene.SkyboxMode.Material;
        next.CustomMaterial = new AssetRef<Material>(skyMat);
        scene.Skybox = next;
        EditorSceneManager.MarkDirty();
        Undo.RegisterAction("Assign Skybox Cubemap",
            undo: () => { scene.Skybox = previous; EditorSceneManager.MarkDirty(); },
            redo: () => { scene.Skybox = next; EditorSceneManager.MarkDirty(); });
    }
}

/// <summary>
/// Resolves compiled <see cref="MonoBehaviour"/> types for dragged C# script assets (which have no
/// runtime <see cref="EngineObject"/>) so Scene View and Hierarchy can attach scripts on drop.
/// </summary>
internal static class ScriptAssetDropHelper
{
    internal static bool IsScriptPayload(AssetDragPayload payload)
    {
        if (payload.AssetType != null) return false;
        if (!string.IsNullOrEmpty(payload.AssetName)
            && payload.AssetName.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            return true;
        var entry = EditorAssetBackend.Instance?.GetEntry(payload.AssetGuid);
        return entry != null && entry.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
    }

    internal static Type? ResolveMonoBehaviourType(AssetDragPayload payload)
    {
        if (!IsScriptPayload(payload)) return null;
        string? name = !string.IsNullOrEmpty(payload.AssetName)
            ? Path.GetFileNameWithoutExtension(payload.AssetName)
            : Path.GetFileNameWithoutExtension(EditorAssetBackend.Instance?.GetEntry(payload.AssetGuid)?.Path);
        return ResolveMonoBehaviourTypeByName(name);
    }

    internal static Type? ResolveMonoBehaviourTypeByName(string? className)
    {
        if (string.IsNullOrWhiteSpace(className)) return null;
        var assemblies = AppDomain.CurrentDomain.GetAssemblies();
        for (int a = 0; a < assemblies.Length; a++)
        {
            Type[] types;
            try { types = assemblies[a].GetTypes(); }
            catch (ReflectionTypeLoadException ex) { types = ex.Types!; }
            catch { continue; }
            for (int t = 0; t < types.Length; t++)
            {
                Type? candidate = types[t];
                if (candidate == null || candidate.IsAbstract || candidate.IsGenericTypeDefinition) continue;
                if (!typeof(MonoBehaviour).IsAssignableFrom(candidate)) continue;
                if (string.Equals(candidate.Name, className, StringComparison.Ordinal))
                    return candidate;
            }
        }
        return null;
    }

    internal static bool TryAttachToGameObject(GameObject target, AssetDragPayload payload)
    {
        Type? scriptType = ResolveMonoBehaviourType(payload);
        if (scriptType == null) return false;
        MonoBehaviour? added = Inspector.GameObjectInspector.AddComponentWithUndo(target, scriptType);
        if (added == null) return false;
        Selection.Select(target);
        EditorSceneManager.MarkDirty();
        return true;
    }

    internal static bool HandleSceneDrop(AssetDragPayload payload, SceneDropContext context)
    {
        Type? scriptType = ResolveMonoBehaviourType(payload);
        if (scriptType == null) return false;
        var hitGO = SceneViewPanel.PickObjectAt(context.Scene, context.Camera, context.MouseLocal, context.PanelSize);
        if (hitGO != null)
            return TryAttachToGameObject(hitGO, payload);

        Float3 dropPos = SceneViewPanel.GetDropPosition(context.Scene, context.Camera, context.MouseLocal, context.PanelSize);
        var go = new GameObject(scriptType.Name);
        go.Transform.Position = dropPos;
        go.AddComponent(scriptType);
        context.Scene.Add(go);
        Selection.Select(go);
        Undo.RegisterCreatedObject(go, $"Spawn {scriptType.Name}");
        EditorSceneManager.MarkDirty();
        return true;
    }
}
