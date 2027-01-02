// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Collections.Generic;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Runtime.SceneManagement;
using XEngine.Vector;

namespace XEngine.Runtime.UI;

/// <summary>
/// Scene-owned registry of active Canvas hosts. Render collection uses this registry
/// instead of scanning every active GameObject each frame.
/// </summary>
public static class CanvasRegistry
{
    private static readonly Dictionary<Scene, List<GameCanvas>> s_canvases = new();
    private static readonly List<GameCanvas> s_empty = new(0);
    private static readonly HashSet<Scene> s_dirtyScenes = new();
    private static readonly List<Scene> s_sceneScratch = new(8);
    private static Float2? s_screenSizeOverride;
    private static ulong s_hierarchyVersion = 1;

    /// <summary>
    /// Monotonic counter incremented whenever a UI hierarchy changes parent, adds/removes a Canvas,
    /// or removes a UIBehaviour from a scene. Lets package registries (e.g. GraphicRegistry) skip
    /// O(N) ownership scans on steady-state frames.
    /// </summary>
    public static ulong HierarchyVersion => s_hierarchyVersion;

    public static void BumpHierarchyVersion() => s_hierarchyVersion++;

    /// <summary>Active render target size supplied by the pipeline during Canvas collection.</summary>
    public static Float2? ScreenSizeOverride
    {
        get => s_screenSizeOverride;
        set => s_screenSizeOverride = value;
    }

    internal static void Register(GameCanvas canvas)
    {
        Scene? scene = canvas.Scene;
        if (scene == null) return;
        if (!s_canvases.TryGetValue(scene, out List<GameCanvas>? list))
        {
            list = new List<GameCanvas>(4);
            s_canvases.Add(scene, list);
        }

        for (int i = 0; i < list.Count; i++)
            if (ReferenceEquals(list[i], canvas)) return;
        list.Add(canvas);
        s_dirtyScenes.Add(scene);
        s_hierarchyVersion++;
    }

    internal static void Unregister(GameCanvas canvas)
    {
        Scene? scene = canvas.Scene;
        if (scene != null && s_canvases.TryGetValue(scene, out List<GameCanvas>? list))
        {
            list.Remove(canvas);
            s_dirtyScenes.Add(scene);
            s_hierarchyVersion++;
            if (list.Count == 0)
            {
                s_canvases.Remove(scene);
                s_dirtyScenes.Remove(scene);
            }
            return;
        }

        // A scene may clear the GameObject back-reference before the lifecycle callback.
        Scene? foundScene = null;
        foreach (KeyValuePair<Scene, List<GameCanvas>> entry in s_canvases)
        {
            if (!entry.Value.Contains(canvas)) continue;
            entry.Value.Remove(canvas);
            foundScene = entry.Key;
            s_dirtyScenes.Add(entry.Key);
            break;
        }
        if (foundScene != null && s_canvases[foundScene].Count == 0)
        {
            s_canvases.Remove(foundScene);
            s_dirtyScenes.Remove(foundScene);
        }
    }

    internal static void NotifyDirty(GameCanvas canvas)
    {
        Scene? scene = canvas.Scene;
        if (scene != null) s_dirtyScenes.Add(scene);
    }

    private static void EnsureSorted(Scene scene)
    {
        if (!s_dirtyScenes.Remove(scene) || !s_canvases.TryGetValue(scene, out List<GameCanvas>? list)) return;
        list.Sort(static (a, b) =>
        {
            int layer = SortingLayer.GetLayerValueFromName(a.SortingLayerName)
                .CompareTo(SortingLayer.GetLayerValueFromName(b.SortingLayerName));
            if (layer != 0) return layer;
            int order = a.SortOrder.CompareTo(b.SortOrder);
            return order != 0 ? order : a.InstanceID.CompareTo(b.InstanceID);
        });
    }

    /// <summary>Returns the registered canvases for diagnostics without exposing mutable storage.</summary>
    public static IReadOnlyList<GameCanvas> GetCanvases(Scene scene)
    {
        if (scene == null) return s_empty;
        EnsureSorted(scene);
        return s_canvases.TryGetValue(scene, out List<GameCanvas>? list) ? list : s_empty;
    }

    // Scene View projects every surface into world space. Its camera controls visibility,
    // but must not replace or restrict a ScreenSpaceCamera canvas's game camera.
    internal static void CollectSceneViewRenderNodes(Scene scene, Camera camera, List<CanvasRenderNode> destination)
    {
        var canvases = GetCanvases(scene);
        for (int i = 0; i < canvases.Count; i++)
        {
            GameCanvas canvas = canvases[i];
            canvas.CollectRenderNodes(UIRenderTree.ToSurface(canvas.RenderMode), destination,
                camera: null, visibilityCamera: camera);
        }
    }

    internal static void CollectSceneViewRenderNodesMultiScene(Scene primaryScene, Camera camera, List<CanvasRenderNode> destination, bool multiScene)
    {
        if (!multiScene)
        {
            CollectSceneViewRenderNodes(primaryScene, camera, destination);
            return;
        }
        SceneManager.CopyTickableScenes(s_sceneScratch);
        for (int i = 0; i < s_sceneScratch.Count; i++)
            CollectSceneViewRenderNodes(s_sceneScratch[i], camera, destination);
        s_sceneScratch.Clear();
    }

    internal static void CollectRenderNodesMultiScene(Scene primaryScene, UISurface surface, List<CanvasRenderNode> destination, Camera? camera, bool multiScene)
    {
        if (!multiScene)
        {
            CollectRenderNodes(primaryScene, surface, destination, camera);
            return;
        }
        SceneManager.CopyTickableScenes(s_sceneScratch);
        for (int i = 0; i < s_sceneScratch.Count; i++)
            CollectRenderNodes(s_sceneScratch[i], surface, destination, camera);
        s_sceneScratch.Clear();
    }

    /// <summary>Collects attached Canvas nodes for one render surface in stable canvas order.</summary>
    public static void CollectRenderNodes(Scene scene, UISurface surface, List<CanvasRenderNode> destination)
        => CollectRenderNodes(scene, surface, destination, camera: null);

    /// <summary>Collects attached Canvas nodes for one render surface, optionally filtering
    /// <see cref="UISurface.Camera"/> canvases to those bound to <paramref name="camera"/>.</summary>
    public static void CollectRenderNodes(Scene scene, UISurface surface, List<CanvasRenderNode> destination, Camera? camera)
    {
        if (scene == null || destination == null) return;
        if (!s_canvases.TryGetValue(scene, out List<GameCanvas>? canvases)) return;
        EnsureSorted(scene);

        for (int i = 0; i < canvases.Count; i++)
        {
            GameCanvas canvas = canvases[i];
            canvas.CollectRenderNodes(surface, destination, camera);
        }
    }

    /// <summary>Marks every registered Canvas dirty so a window resize or inset change relayouts.</summary>
    internal static void NotifyAllDirty(UIDirtyFlags flags)
    {
        foreach (KeyValuePair<Scene, List<GameCanvas>> entry in s_canvases)
        {
            List<GameCanvas> list = entry.Value;
            for (int i = 0; i < list.Count; i++)
            {
                GameCanvas canvas = list[i];
                if (canvas.IsDisposed || !canvas.EnabledInHierarchy) continue;
                canvas.MarkDirty(flags);
            }
        }
    }

    /// <summary>Drops baked UI GPU meshes after a device loss so the next rebuild uploads again.</summary>
    internal static void DiscardAllGpuMeshes()
    {
        UIFontSystem.Reset();
        foreach (KeyValuePair<Scene, List<GameCanvas>> entry in s_canvases)
        {
            List<GameCanvas> list = entry.Value;
            for (int i = 0; i < list.Count; i++)
            {
                GameCanvas canvas = list[i];
                if (canvas.IsDisposed) continue;
                canvas.DiscardGpuMeshes();
            }
        }
    }

    /// <summary>Clears global registration state during scene/domain teardown or hot reload.</summary>
    public static void Reset()
    {
        s_canvases.Clear();
        s_dirtyScenes.Clear();
        s_sceneScratch.Clear();
        s_screenSizeOverride = null;
        UIRaycastRegistry.Reset();
    }

    /// <summary>Hot-reload hook: clears static canvas registrations that may hold user-script UIBehaviour types.</summary>
    [OnAssemblyUnload]
    internal static void ClearForReload() => Reset();

    /// <summary>Compatibility view used by legacy renderable collection callers.</summary>
    internal static void CollectRenderables(Scene scene, UISurface surface, List<IRenderable> destination)
    {
        if (scene == null || destination == null) return;
        if (!s_canvases.TryGetValue(scene, out List<GameCanvas>? canvases)) return;
        EnsureSorted(scene);

        for (int i = 0; i < canvases.Count; i++)
        {
            GameCanvas canvas = canvases[i];
            if (!canvas.EnabledInHierarchy || UIRenderTree.ToSurface(canvas.RenderMode) != surface) continue;
            canvas.RebuildIfDirty();
            canvas.Tree.RefreshTransforms();
            canvas.Tree.AppendNodes(destination);
            canvas.AppendRegisteredRendererNodes(surface, destination);
        }
    }

    internal static void Clear()
    {
        s_canvases.Clear();
        s_dirtyScenes.Clear();
        UIRaycastRegistry.Reset();
    }
}
