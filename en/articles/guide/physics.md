# Physics System (2D/3D)

Every scene owns a 2D physics world and a 3D physics world at the same time: 2D is driven
by Box2D (Box2D.NET bindings) and 3D by Jitter2, both registered in
`THIRD_PARTY_NOTICES.md`. gameplay scripts face the engine's own components and facade
APIs—[Physics](xref:XEngine.Runtime.Physics) and
[Physics2D](xref:XEngine.Runtime.Physics2D) forward to the current scene's
`PhysicsWorld` / `PhysicsWorld2D`; multi-scene, test, or tool code should hold the world
objects on the scene instance directly. The convention is 1 engine unit = 1 meter.

## Rigidbodies and Colliders

3D-side components ([API Reference · Rigidbody](xref:XEngine.Runtime.Rigidbody3D)):

- [Rigidbody3D](xref:XEngine.Runtime.Rigidbody3D): `UseGravity`, `IsKinematic`,
  `Mass`, linear/angular damping and sleep thresholds; `AddForce` / `AddTorque`
  (`ForceMode`) apply forces, `MovePosition` / `MoveRotation` move kinematically, with
  interpolation and collision detection mode selection.
- Colliders: [BoxCollider](xref:XEngine.Runtime.BoxCollider),
  [SphereCollider](xref:XEngine.Runtime.SphereCollider),
  [CapsuleCollider](xref:XEngine.Runtime.CapsuleCollider),
  [CylinderCollider](xref:XEngine.Runtime.CylinderCollider),
  [ConeCollider](xref:XEngine.Runtime.ConeCollider),
  [MeshCollider](xref:XEngine.Runtime.MeshCollider) (can be generated from baked meshes).
- Characters and vehicles: [CharacterController](xref:XEngine.Runtime.CharacterController)
  (capsule-driven movement + ground/slope detection, callback `OnControllerColliderHit`),
  [WheelCollider](xref:XEngine.Runtime.WheelCollider).
- Trigger volumes without rigidbodies: [TriggerVolume](xref:XEngine.Runtime.TriggerVolume).

The 2D side has the corresponding [Rigidbody2D](xref:XEngine.Runtime.Rigidbody2D)
(`AddForce` / `AddForceAtPosition` / `AddTorque`, `MovePosition` / `MoveRotation` /
`Teleport`, `ForceMode2D`); the collider family is
[BoxCollider2D](xref:XEngine.Runtime.BoxCollider2D),
[CircleCollider2D](xref:XEngine.Runtime.CircleCollider2D),
[CapsuleCollider2D](xref:XEngine.Runtime.CapsuleCollider2D),
[EdgeCollider2D](xref:XEngine.Runtime.EdgeCollider2D),
[PolygonCollider2D](xref:XEngine.Runtime.PolygonCollider2D) (with built-in concave polygon
decomposition) and [CompositeCollider2D](xref:XEngine.Runtime.CompositeCollider2D). Both
sides have `PhysicsMaterial` (friction/bounciness); `PlatformEffector2D` implements one-way
platforms (intercepted in the solver's PreSolve phase, zero allocation).

## Triggers and Collision Events

The 3D side overrides virtual methods on `MonoBehaviour` (dispatched in Enter/Stay/Exit
phases after each physics step):

```csharp
public override void OnTriggerEnter(Collider other) { /* entered a trigger */ }
public override void OnCollisionEnter(Collision collision) { /* collision started, with contact points */ }
```

`Rigidbody3D` also exposes the C# events `BeginCollide` / `EndCollide` (carrying contact
info). The 2D-side `Collider2D` exposes events: `CollisionEnter` / `CollisionStay` /
`CollisionExit` and `TriggerEnter` / `TriggerStay` / `TriggerExit` (the parameters are
`Collision2D`). Dispatches are safely skipped when the event target is invalid (object
destroyed, across scenes).

## Physics Queries

3D (the `Physics` facade; all accept `LayerMask` and `QueryTriggerInteraction`):

- `Raycast` / `RaycastAll` / `Linecast`: ray and segment tests; results are `RaycastHit`.
- Shape casts: `SphereCast` / `BoxCast` / `CapsuleCast` (including the `All` versions);
  results are `ShapeCastHit`.
- `ClosestPoint`: query for the closest point on a collider.

2D (the `Physics2D` facade): `Raycast`, `RaycastNonAlloc` (writes into
`Span<RaycastHit2D>`, zero allocation), `Linecast`, and more. Queries do not hit triggers
by default; the `QueriesHitTriggers` global switch is available. `AutoSyncTransforms`
controls whether transforms are synced before queries; `SyncTransforms()` syncs manually.

## Collision Matrix and Filtering

- The layer collision matrix (`CollisionMatrix`) decides which layers collide with each
  other by Layer; `LayerFilter` provides query-time filtering.
- `Physics.IgnoreCollisionBetween(a, b)` makes a pair of rigidbodies never collide with
  each other (e.g. a player and the vehicle they ride); it is scoped to the physics world
  they live in and never leaks across scenes.
- World parameters such as `BounceThreshold` and the default material are adjustable both
  in project settings and at runtime.

## Stepping and Multithreading

Physics advances at a fixed step (decoupled from frame rate); rigidbodies support render
interpolation to eliminate jitter. The 3D world supports two threading models: `Regular`
(worker threads created/destroyed per step) and `Persistent` (resident threads traded for
lower idle-period latency). Transforms left unsynced after displacement are automatically
corrected before the next step, keeping events and queries consistent.

## Terrain and Static Geometry

Large static meshes can be baked into physics meshes (`BakedPhysicsMesh`) to speed up
hits; terrain participates in 2D/3D detection directly through a heightmap proxy
(`TerrainHeightmapProxy`) without generating mesh colliders.

## Debugging

The physics debugger (`PhysicsDebugger`) and editor Gizmos visualize all collider shapes;
the 2D world draws its live shapes into the debug view. When troubleshooting "why didn't
they collide", first confirm that the two objects' layers collide in the collision matrix
and that the trigger query switch matches expectations, then use Gizmos to check whether
collider sizes match the visuals.
