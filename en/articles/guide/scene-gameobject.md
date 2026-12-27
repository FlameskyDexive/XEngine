# Scenes and GameObjects

XEngine organizes the world with the component pattern: a [GameObject](xref:XEngine.Runtime.GameObject) is a container, a [Transform](xref:XEngine.Vector.Transform) describes hierarchical transforms, and [MonoBehaviour](xref:XEngine.Runtime.MonoBehaviour) derived classes carry behavior. Scenes are saved as `.scene` text assets under `Assets/` (Echo format, see [Project Structure](../getting-started/project-structure.md)); editing maps to the [Hierarchy](../editor/hierarchy.md) and [Inspector](../editor/inspector.md) windows.

## GameObject

Every GameObject has:

- a **Name** and a globally unique **Identifier** (GUID) — serialization, patching, and AI tooling all address objects by Identifier;
- **Enabled** / **EnabledInHierarchy** — the object's own switch and the effective "enabled all the way up the parent chain" switch;
- **Tag** and **Layer** — a name-compared tag and an integer layer (see "Tags and Layers" below);
- **IsStatic** — the static flag; it participates in static batching and lighting bake collection;
- **HideFlags** — controls whether the object is saved and whether it shows in the hierarchy.

Parent-child relationships form a tree: `SetParent(parent, worldPositionStays)` attaches a child (optionally keeping its world transform), `Children` lists direct children, `ChildCount` and `GetSiblingIndex` / `SetSiblingIndex` manage ordering, and `GetChildrenDeep` traverses the whole subtree. Lookup APIs: `Find` (by name), `FindGameObjectWithTag` / `FindGameObjectsWithTag` (by tag), `FindChildByIdentifier` (by GUID), and `IsChildOf` / `IsParentOf`.

## Transform

Transform is carried by every GameObject automatically (UI objects may stack an additional `RectTransform` on top):

- Local space: `LocalPosition` / `LocalRotation` / `LocalScale` / `LocalEulerAngles`;
- World space: `Position` / `Rotation` / `EulerAngles` / `LossyScale`;
- Directions: `Right` / `Up` / `Forward`; matrices: `LocalToWorldMatrix` / `WorldToLocalMatrix`;
- Utilities: `Translate`, `SetLocalTransform`, `Find` (find a child transform by path), `DeepFind` (recursive search by name).

Every modification advances the `Version` counter — render batching and static batching use it to detect dirty transforms.

## Components

A component is a C# class deriving from `MonoBehaviour`; its public fields automatically appear in the Inspector and serialize into the scene:

```csharp
var cube = new GameObject("Cube");          // comes with a Transform on construction
scene.Add(cube);                             // the lifecycle only runs once it is added to a scene
cube.AddComponent<MeshRenderer>();
var spin = cube.AddComponent<Spinner>();     // your own script
spin.DegreesPerSecond = 90f;

cube.GetComponent<MeshRenderer>();
cube.GetComponentsInChildren<Animator>(includeInactive: false);
cube.GetComponentInParent<Rigidbody3D>();
cube.TryGetComponent<Camera>(out var cam);
```

The `AddComponent` / `RemoveComponent` / `GetComponent` family (including InParent / InChildren / bulk queries and `TryGetComponent`) covers all everyday queries; every component likewise has a GUID (`MonoBehaviour.Identifier`) that supports precise addressing.

## Lifecycle

Invoked in order; all are overridable virtual methods:

| Method | When |
|---|---|
| `OnAddedToScene` | Added to the scene |
| `OnEnable` / `OnDisable` | The effective enabled switch toggles |
| `Start` | Before the first Update, once only |
| `FixedUpdate` | Fixed-step physics step |
| `Update` | Every frame |
| `LateUpdate` | After Update (in the current implementation it fires immediately after Update) |
| `OnRenderCollect` | When the camera collects renderables and lights |
| `DrawGizmos` / `DrawGizmosSelected` | Editor view helper lines |
| `OnGui` | Editor immediate-mode UI |
| `OnRemovedFromScene` / `OnDispose` | Removed from the scene / destroyed |

Game callbacks (Start / Update / FixedUpdate / LateUpdate) execute only in Play mode; adding `[ExecuteAlways]` to a component lets the editor drive it too (gated by `ShouldExecuteGameplay`). For physics and trigger callbacks see [Physics](physics.md); write coroutines with [XTask](../scripting/xtask.md).

## Tags and Layers

- **Tag**: a string tag compared with `CompareTag` and queried with `FindGameObjectWithTag`; project tags are managed in Tag/Layer settings (see [Preferences and Settings](../editor/preferences-and-settings.md)).
- **Layer**: a `LayerMask` bitmask used for camera `CullingMask` filtering and physics query filtering.
- **RenderingLayerMask**: an independent set of 8 named bits (Default, Layer1…Layer7) applied to lights, renderers, and decal projectors, deciding "which light/decal affects which object" — it is unrelated to the GameObject's Layer and camera culling, and all bits default to 1 (no effect on lighting results).

## Scene and Environment

`Scene` (`XEngine.Runtime.Resources.Scene`) holds the root object collection, the physics worlds (`Physics` / `Physics2D`), and a full set of environment state:

- **Sky**: procedural sky, solid color, gradient, or a custom skybox material (`Skybox`);
- **Ambient light**: uniform or hemispherical (sky/ground two-color) (`Ambient`);
- **Fog**: linear / exponential fog, plus height fog with height falloff and directional transmittance (`Fog` / `HeightFog`);
- **Global illumination**: method, tracing mode, quality tier, and more (`Gi`; see [Lighting and Global Illumination](lighting-gi.md) for details);
- **Baked lighting**: lightmap atlases, ShadowMask, light probe SH (`BakedLighting`).

The scene lifecycle is driven by static methods:

```csharp
Scene.Load(myScene);        // unloads the old scene and enables the new one
Scene.Current;              // the currently active scene
Scene.DontDestroyOnLoad(go); // migrate across scenes (carried into the next Load)
Scene.Unload();             // unload the current scene
```

`Load` disables and releases the old scene; only root objects marked with `DontDestroyOnLoad` migrate into the new scene. The `Scene.OnSceneLoaded` event can be used for post-load initialization.

### Asynchronous scene changes

Call `await Scene.LoadSceneAsync(nextScene)` on the game thread with a scene GUID or an `AssetRef<Scene>`. The current scene continues to run while the new one loads. To hold activation until a transition finishes, use the operation directly.

```csharp
var load = Scene.LoadSceneAsync(nextScene);
load.AllowSceneActivation = false;
await PlayTransitionAsync();
load.AllowSceneActivation = true;
Scene scene = await load;
```

`Progress` estimates work completed, stops at 0.9 while activation is held and reaches 1 on success. Call `Cancel()` before activation to abandon the request. Another load or an unload also cancels it. Check `IsDone`, `IsCanceled` and `Error` when polling. Awaiting throws `OperationCanceledException` on cancellation and propagates load errors. Activation uses the same object migration and event order as `Scene.Load`.

Platforms with worker threads read and parse scene data in the background. Single-threaded Web builds read it on the main thread. Hierarchy construction, identifier restoration and registration span multiple frames. Materials and textures can continue streaming after activation.

### Per-frame loading budgets

Use the following runtime settings on `XEngine.Runtime.AssetLoadingConfig`.

| Property | Default | Controls |
| --- | --- | --- |
| `SceneLoadBudgetMilliseconds` | 8 | Main-thread scene construction time in milliseconds |
| `SceneLoadStepsPerFrame` | 2048 | Total construction, identifier and registration steps |
| `TextureUploadBudgetMilliseconds` | 2 | Submission time in milliseconds shared by streamed 2D textures |
| `TextureUploadBytesPerFrame` | 4 MiB | Bytes shared by streamed 2D textures |
| `PreloadDependencies` | On | Discover resource references while streaming |
| `DependencyRequestsPerFrame` | 8 | Maximum prefetch requests admitted each frame |
| `PredecodeSceneVideos` | On | Prime enabled Play On Awake videos |
| `WarmupSceneShaders` | On | Collect materials and meshes from asynchronous scenes |
| `ShaderWarmupBudgetMilliseconds` | 1 | Soft main-thread limit, at most one pass each frame. Zero disables warmup |
| `CacheBudgetBytes` | 512 MiB | Soft cache limit. Zero disables pressure eviction |
| `CacheEvictionsPerFrame` | 4 | Maximum assets released under pressure per frame |

Scene construction stops at the first time or step limit. At the start of construction the engine deducts simulation time already spent this frame from two thirds of the target frame interval. It uses the smaller of that allowance and `SceneLoadBudgetMilliseconds`. With no frame rate cap the calculation assumes 60 FPS. A busy frame still advances one step.

On threaded targets the built-in asset stream store reads and verifies bundles in the background. CRC and the file hash share a single pass. The scheduler checks `XEngine.Runtime.AssetBundles.AsyncOperationSystem.MaxTimeSlice` (default 2 ms) between operations and resumes unfinished work on the next tick. Explicit synchronous loads still wait for completion.

In a player, the main thread can resolve a different GUID while a background texture load is running. Concurrent requests for the same GUID wait for the active load and reuse its cached result on success. Reads from a shared archive stream and editor imports remain serialized. Custom `AssetBackendBase` implementations should enable `SupportsConcurrentLoads` only when they can safely read and deserialize different assets in parallel.

For streamed uncompressed 2D textures on Metal, row uploads and subsequent draws use the same command queue. The CPU can submit another strip without waiting for the previous copy to finish.

With async asset loading enabled, `AssetRef<Texture2D>.Res` returns `null` during upload. The render pipeline waits for assigned materials, shaders and textures. Empty texture slots can use shader defaults. Check `IsReadyForRendering` when holding a texture directly. Explicit `EnsureLoaded()` and `AssetDatabase.Get` calls finish the requested texture synchronously. Runtime `SetData` calls still submit immediately.

Time limits are checked between steps. Deserializing one object, uploading one pixel row or compressed mip level, and running activation callbacks can each exceed the budget. Keep synchronous work in `OnEnable` short.

### Dependency loading and warmup

With async asset loading enabled, scene construction and subsequent streaming loads discover `AssetRef<T>` references to meshes, materials, shaders, textures, sprites, fonts, audio and animation clips. References share requests by GUID. Scenes, prefabs and arbitrary script objects are excluded. Speculative work can continue after activation. Request runtime-generated resources and dynamic paths explicitly.

In video-enabled builds, enabled Play On Awake players start decoding during scene construction. The internal texture can hold the poster before activation. Shared render targets receive the image when playback starts. To prepare a manually triggered player, call `await player.PrepareAsync()` ahead of the transition and check `player.IsReady` before calling `Play()`.

Mesh and skinned mesh renderers warm material variants and compatible graphics pipelines. Sprites and particles warm variants of assigned materials. Automatic warmup uses the last standard camera color target when available. Call `ShaderWarmup.Request(material, mesh, target)` on the game thread for custom targets. Omit the target for swapchain draws or the mesh for shader-only warmup. Different keywords, vertex layouts, render states or target formats can require new pipelines. Compiling one pass may exceed the time budget.

### Cache and slow frames

The engine estimates texture, mesh and audio payloads at cache insertion and checks pressure once a second. When over budget, it evicts the least recently used resources toward 90% of the limit. Locks, use within two seconds and pending uploads protect assets. Driver overhead, alignment and transient decoding buffers are outside the estimate. Use `assetRef.LockToScene(scene)` to retain a resource. The Asset Database panel shows cache estimates and pressure evictions, also available as `EstimatedCacheBytes` and `BudgetEvictions` on `AssetDatabase.Current`.

Profiler shows the latest slow CPU frame, the most expensive scope excluding child calls, and the slowest script callback if it took at least 1 ms. The default threshold is about 33.3 ms. On the main thread, read the last 64 reports from `XEngine.Runtime.Profiling.FrameStutterDiagnostics` with `Count` and `Get(age)`. Age zero is the latest. Only measured main-thread scopes count. Use `ProfilerMarker.Auto()` for game-specific work. GPU execution and uninstrumented waits are excluded. Set `TrackScripts` to false to disable callback timing or `ThresholdMilliseconds` to zero to stop recording.

## Division of Labor with the Editor

Every scene add/remove/modify performed in the editor is written back to the `.scene` text and recorded in the operation journal (author/intent/delta); changes made in Play mode are not persisted. Offline batch processing is available through `xengine-cli scene-hierarchy` (read) and `scene-object-patch` (patch); see [xengine-cli and MCP](../getting-started/cli-and-mcp.md). To reuse object structures, use [prefabs](prefab.md).
