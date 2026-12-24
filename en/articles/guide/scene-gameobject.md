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

## Division of Labor with the Editor

Every scene add/remove/modify performed in the editor is written back to the `.scene` text and recorded in the operation journal (author/intent/delta); changes made in Play mode are not persisted. Offline batch processing is available through `xengine-cli scene-hierarchy` (read) and `scene-object-patch` (patch); see [xengine-cli and MCP](../getting-started/cli-and-mcp.md). To reuse object structures, use [prefabs](prefab.md).
