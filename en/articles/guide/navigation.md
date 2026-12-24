# Navigation System

Navigation is provided by the official optional package `com.xengine.ai.navigation`:
voxelized grid baking based on Recast/Detour (DotRecast, a C# port of Recast Navigation,
registered in `THIRD_PARTY_NOTICES.md`), covering NavMesh baking, queries, agents, and
crowds. The package ships with the editor and mounts after clicking Install in the
Package Manager (see [Package Overview](../packages/index.md)). The engine Runtime keeps
only the geometry collection interfaces (see "Engine-side Contract" at the end).

## Baking

- `NavMeshSurface`: attaches to scene objects to collect scene geometry, perform baking,
  visualize, and export; create it via the Surface item in the `GameObject/AI` menu (the
  same menu also has Modifier, Link, Agent, Obstacle).
- `NavMeshModifier` / `NavMeshModifierVolume`: ignore geometry per object or volume, or
  override area types (e.g. "this staircase is a walkable area").
- `NavMeshLink`: hand-placed off-mesh connections (jumps, portals, ladders).
- The baking panel is at `Window/AI/Navigation`: set agent radius/height/slope angle,
  voxel and cell sizes, and bake in one click.
- The output is a `.navmesh` asset (an Echo text manifest + Detour binary tile payload).
  It saves together with the scene; tile caching (`NavMeshTileCache`) supports incremental
  rebuilding of large worlds.

The baked `.navmesh` is Echo text—diff-able and hand-checkable; do not read the binary
caches under `Library/cache/` (see
[Project Structure](../getting-started/project-structure.md)).

## Queries

The static facade `NavMesh` provides runtime queries:

- `CalculatePath(from, to, path)`: pathfinding between two points, filling a `NavMeshPath`
  (a sequence of corners).
- `SamplePosition(pos, out hit, maxDistance)`: snaps an arbitrary position to the nearest
  mesh point.
- `Raycast`: line-of-sight/blocking tests along the mesh.
- `FindClosestEdge`: the closest mesh edge (for "don't walk off the boundary" logic).

## NavMeshAgent and Crowds

`NavMeshAgent` is the agent component attached to characters:

- Movement parameters: `Speed`, `Acceleration`, `AngularSpeed`, `StoppingDistance`,
  `AutoBraking`.
- Volume and pathfinding: `Radius` / `Height`; `SetDestination(target)` starts
  pathfinding, `ResetPath()` cancels; `RemainingDistance`, `Velocity`, `HasPath` are
  available to logic.
- Obstacle avoidance: `ObstacleAvoidanceType` (from off to high-quality tiers) and
  `AvoidancePriority` decide detour quality and right-of-way priority; `NavMeshCrowd`
  drives large numbers of agents in batch.
- Off-mesh connections: with `AutoTraverseOffMeshLink` enabled, `NavMeshLink` /
  `OffMeshLink` are traversed automatically (with customizable traversal animations);
  `NavMeshObstacle` lets moving objects (doors, crates) carve holes in the mesh in real
  time and trigger repathing.

Typical usage (confirm there is a mesh underfoot first, then issue the target):

```csharp
if (NavMesh.SamplePosition(transform.Position, out var hit, 1.5f))
    agent.SetDestination(player.Position);
```

## Offline and Live Tools

Baking output can be used without the engine process:

```bash
xengine-cli nav-inspect       --project <root> --navmesh Assets/X/Demo.navmesh
xengine-cli nav-query-path    --project <root> --navmesh <path> --from 2,0,2 --to 18,0,18
xengine-cli nav-export        --project <root> --navmesh <path> --format obj --output Exports/nav.obj
xengine-cli nav-settings-patch --project <root> --navmesh <path> --agent-radius 0.4
```

`nav-inspect` validates the asset and reports `contentHash`; `nav-query-path` does offline
pathfinding (verifying a level is reachable); `nav-export` exports OBJ for DCC inspection;
`nav-settings-patch` modifies baking parameters. In a running editor, live tools can drive
`NavMeshAgent` and verify with screenshots (see `navigate` in cli/skills).

## Engine-side Contract

The engine Runtime ([XEngine.Runtime.Navigation](xref:XEngine.Runtime.Navigation)) only
defines the geometry collection interfaces `INavMeshGeometryCollector` /
`INavMeshTriangleSink`: built-in geometry such as terrain is input as heightmap
rasterization, without depending on Recast types. The baking pipeline can therefore swap
implementations inside the package while terrain and scene collection remain always
available—another example of "runtime core in the engine, workflow in packages" (compare
the organization of the [2D Suite](2d-suite.md)).

## Choosing and FAQ

- For simple straight-line occlusion checks, use physics rays (see
  [Physics System](physics.md)); bring in NavMesh only when you need pathfinding at the
  "walk around the wall" level.
- After frequent teleporting, re-anchor the character with `SamplePosition` before calling
  `SetDestination`, otherwise the target may fall in an unreachable area.
- After scene geometry changes, re-bake only the affected tiles; assets whose
  `contentHash` changed are re-collected at the next build.
