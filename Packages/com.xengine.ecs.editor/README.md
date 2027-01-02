# XEngine ECS Editor

Optional XEngine DOTS package. Install it explicitly or through com.xengine.feature.dots.

`WorldInspector` provides world, non-empty Chunk, dynamic Query, and SystemGroup
dependency snapshots. Snapshots copy entity identifiers and component names and
do not retain mutable World or EntityManager references, which makes them safe
for editor panels and MCP responses.

`SystemGroup` instances register with their World automatically. A document
captured without an explicit group includes every registered group's access
plan and conflict-free execution batches. Each group snapshot reports its
`Enabled` state, and each system entry reports whether that system is enabled,
so paused runtime state is visible to editor panels and MCP clients.

`BakingWorld` and `IBaker<TAuthoring>` provide a host-neutral authoring bridge.
Hosts can adapt GameObject authoring objects without adding a dependency from
the optional ECS package to the engine object model.

