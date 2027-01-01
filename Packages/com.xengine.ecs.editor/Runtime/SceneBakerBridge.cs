#if !XENGINE_DOTS_STANDALONE
using System;
using System.Collections.Generic;
using XEngine.Collections;
using XEngine.Ecs;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Ecs.Editor;

/// <summary>
/// Connects installed ECS worlds and the double-buffered <see cref="Allocator.Frame"/> arena to
/// <see cref="EcsLoopHooks"/> inside <see cref="Game.SimulationStep"/>. Ordinary projects that do
/// not install DOTS never invoke <see cref="Attach"/> and incur zero overhead.
/// </summary>
public static class EcsLoopBootstrap
{
    private static bool s_attached;

    public static bool IsAttached => s_attached;

    public static void Attach()
    {
        if (s_attached) return;
        s_attached = true;
        EcsLoopHooks.OnUpdate += OnFrameUpdate;
        EcsLoopHooks.OnLateUpdate += OnFrameLateUpdate;
    }

    public static void Detach()
    {
        if (!s_attached) return;
        s_attached = false;
        EcsLoopHooks.OnUpdate -= OnFrameUpdate;
        EcsLoopHooks.OnLateUpdate -= OnFrameLateUpdate;
    }

    private static void OnFrameUpdate(float _) => World.UpdateAll();
    private static void OnFrameLateUpdate(float _) => AllocatorManager.NextFrame();
}

/// <summary>
/// Host bridge that bakes live XEngine <see cref="Scene"/> <see cref="GameObject"/> authoring
/// components into a <see cref="BakingWorld"/> without coupling core ECS packages to Scene types.
/// </summary>
public static class SceneAuthoringBakerBridge
{
    public static int BakeScene<TComponent>(Scene scene, BakingWorld bakingWorld, IBaker<TComponent> baker)
        where TComponent : MonoBehaviour
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(bakingWorld);
        ArgumentNullException.ThrowIfNull(baker);

        int baked = 0;
        foreach (GameObject root in scene.RootObjects)
            BakeSubtree(root, bakingWorld, baker, ref baked);
        return baked;
    }

    private static void BakeSubtree<TComponent>(GameObject go, BakingWorld bakingWorld, IBaker<TComponent> baker, ref int baked)
        where TComponent : MonoBehaviour
    {
        TComponent? comp = go.GetComponent<TComponent>();
        if (comp is not null)
        {
            bakingWorld.Bake(comp, baker);
            baked++;
        }

        List<GameObject> children = go.Children;
        for (int i = 0; i < children.Count; i++)
            BakeSubtree(children[i], bakingWorld, baker, ref baked);
    }
}
#endif
