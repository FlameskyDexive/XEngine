# XEngine Entities

Optional XEngine DOTS package. Install it explicitly or through com.xengine.feature.dots.

Archetypes allocate contiguous typed columns per Chunk. Use
`EntityManager.GetChunk(entity).GetComponentData<T>()` for a bounded Span over
that column. Structural changes copy values into the destination Archetype;
AoSoA packing remains a later measured optimization.

`IJobChunk` and `ChunkJobScheduler` provide a typed way to process those
columns. Use the overload that receives an EntityManager when writes must be
reflected by normal component queries after completion.

Components implementing `IEnableableComponent` can be toggled with
`SetComponentEnabled<T>`. Disabled components remain in the Archetype and are
filtered from typed and dynamic queries without structural migration.

Hosts that install DOTS may call `World.UpdateAll()` from their own frame loop.
It updates live worlds in creation order and returns the number of worlds updated.
The call never creates a default world, so DOTS remains fully optional.

NativeAOT hosts should call `EntityManager.RegisterComponent<T>()` for each
component type during bootstrap before using generic entity creation or queries.
This installs the trimming-safe generic Chunk column factory. Dynamic
`CreateEntity(Type[])` remains a CoreCLR compatibility path.


Typed ComponentLookup<T> and BufferLookup<T> are available from EntityManager and SystemState; use read-only mode for query-side access and writable mode for system mutations.

EntityCommandBuffer supports deferred enable/disable operations for IEnableableComponent and deterministic AppendToBuffer<T> commands, including parallel writers.

World.UpdateAll() now advances both direct systems and registered SystemGroup instances in deterministic order.

SystemGroup supports an `Enabled` switch for pausing an entire group, plus `SetEnabled<T>` and instance overloads for pausing and resuming registered systems without changing their dependency order. A disabled group retains its systems and execution plan for editor inspection and can be re-enabled without re-registration.

Dynamic query descriptions support `WithChangeFilter<T>()`. Call `ChangedSince(version)`,
`CalculateEntityCount(version)`, or `ToEntityArray(version)` to restrict matching entities
to components written after a captured `GlobalSystemVersion`.
The two-component typed query exposes the same versioned helpers and reports a match when
either component changed.
