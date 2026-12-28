---
name: migrate-unity-scenes
description: Stage 4b of Unity-to-XEngine migration — converting Unity prefabs (direct + FBX-first skinned model materialization) and Unity scenes (hierarchy, PrefabInstance overrides, Camera Rig, lighting, physics, VFX).
---

# migrate-unity-scenes

Use this skill after raw assets, materials, animation clips, and AnimatorControllers are converted (`unity-guid-map.json` populated).

## Step 1: Convert prefabs (`unity_convert_prefabs`)

```sh
xengine unity-convert-prefabs --unity-project "<SrcUnityDir>" --destination "Assets/Migrated"
```

`unity-convert-prefabs` automatically routes prefabs into two clean paths:
1. **Direct offline native `.prefab`**: static props, environment prefabs, particles (`ParticleSystemComponent`), `LineRenderer` / `TrailRenderer`, 2D sprites, UGUI→XGUI panels, and Camera Rig setups are written directly as Echo `.prefab` + `.meta` (`PrefabImporter`).
2. **FBX-first authoritative skinned model recipes**: any prefab containing `SkinnedMeshRenderer` (Class 137) bound to a model mesh is emitted as a recipe in `.xengine/migration/model-prefab-recipes.json` (capturing model GUID, per-node material overrides, `Animator` controller & `ApplyRootMotion`, colliders/character controller, and custom child anchors).

## Step 2: Materialize skinned model prefabs (if `model-prefab-recipes.json` is non-empty)

Never hand-stitch skinned bones offline. Instead, let `ModelPrefabMaterializer` clone the authoritative `PrefabAsset` produced by `EditorModelImporter` (preserving Clay's exact bone hierarchy and bind poses):

- **Headless CLI** (no GUI window needed):
  ```sh
  xengine editor-refresh
  XEngine.Editor --project . --materialize-prefabs .xengine/migration/model-prefab-recipes.json
  ```
- **Live editor MCP**: call `runtime_refresh`, then `runtime_model_prefab_materialize`.

Materialization writes each `.prefab` + `.meta` (preserving existing GUIDs on overwrite) and updates `.xengine/migration/unity-guid-map.json` so subsequent scene conversion resolves `PrefabInstance` references cleanly.

## Step 3: Convert scenes (`unity_convert_scenes`)

```sh
xengine unity-convert-scenes --unity-project "<SrcUnityDir>" --destination "Assets/Migrated"
```

What `unity-convert-scenes` converts:
- Full `Transform` / `RectTransform` hierarchy, `Name`, `Enabled`, `TagIndex` (mapped from `ProjectSettings/Tags & Layers.yaml`), `LayerIndex`.
- Built-in components: `MeshRenderer` (+ built-in primitive meshes Cube/Sphere/Cylinder/Plane or Clay model subassets), `SpriteRenderer`, `Camera`, `DirectionalLight`/`PointLight`/`SpotLight`, `BoxCollider`/`SphereCollider`/`CapsuleCollider`/`MeshCollider`, `CharacterController`, `Rigidbody3D`, `AudioSource`, `AudioListener`, `Animator`, `LineRenderer`, `TrailRenderer`, `ParticleSystemComponent`, `LODGroup`, `NavMeshAgent`/`NavMeshObstacle`/`OffMeshLink`, `PlayableDirector`.
- Ecosystem components: UGUI/TMP → `com.xengine.xgui`, Cinemachine → `com.xengine.camerarig` (`CameraRigBrain`, `CameraRigVirtualCamera`, `CameraRigTransposer`, `CameraRigComposer`, `CameraRigFreeLook`, `CameraRigCollider`, `CameraRigImpulseSource`, `CameraRigNoise`, `CameraRigTargetGroup`), URP `Volume` → `XEngine.Runtime.Volume` (bound to converted `.volumeprofile`), `PlayerInput`, `SkeletonAnimation`, `BoneClothComponent`, `GeometryBuilderMesh`.
- `PrefabInstance` (Class 1001): expands converted `.prefab` trees with `m_Modifications` name & TRS overrides applied.
- `RenderSettings` (Class 104): populates scene-root `Fog`, `Ambient`, and `Skybox` settings.
- Custom `MonoBehaviour` components → recorded in `.xengine/migration/scene-script-bindings.json`.
- Standalone ScriptableObject `.asset` files → cataloged in `.xengine/migration/scriptable-objects.json`.

Verify scene hierarchy offline with `scene-hierarchy` and `scene-settings-query`.
