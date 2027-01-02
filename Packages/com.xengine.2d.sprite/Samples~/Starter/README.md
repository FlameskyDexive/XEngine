# Battle Effects 2D

![Arc sentinel firing a bolt from its moving blade](battle.png)

1. Install **2D Animation** (`com.xengine.2d.animation`) or the **2D Feature** set. Select **Renderer2D** in the render pipeline.
2. Copy [BattleEffects2D.cs](BattleEffects2D.cs) into the game's Assets folder. Attach **Samples → Battle Effects 2D** to a camera in an empty scene.
3. Enter Play. Use a 4∶3 view to match the Metal capture above. The script creates its own artwork, lights, clip and colliders. The loop lasts 1.6 seconds.

The Wrist bone swings a blade. Its tip moves a point light and emits four-frame sparks by distance. The sparks bounce on the platform. The slash records both blade endpoints. Between 0.58 and 0.8 seconds the tip sends a bolt to the diamond target. The visor uses emission and a mask to stay visible while the shell responds to the moving light.

During Play, select **Arc sentinel → Sentinel** to inspect particle casts and hits. In **Profiler → Rendering**, watch the sprite particle batch count and ribbon vertices. The sample uses one in-memory sprite sheet. See the [import guide](../../Documentation~/index.md#light-a-sprite) for authored atlas pages.
