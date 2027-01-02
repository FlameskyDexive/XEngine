# XEngine ECS Physics

Optional XEngine DOTS package. Install it explicitly or through com.xengine.feature.dots.

The bridge reuses the selected backend and exposes optional backend-neutral
`PhysicsCollider`, `PhysicsMaterial`, and `PhysicsLayerFilter` components. A
backend may implement `IEcsPhysicsMetadataBackend` to receive those values and
`IEcsPhysicsEventBackend` to publish contact events through
`PhysicsWorldBridge.ContactEvents`. The ECS package does not expose Jitter2 or
another solver type in its public contracts. `PhysicsCollider.IsTrigger` is
forwarded by the built-in Jitter2 adapter to its sensor overlap stream and is
published as `PhysicsTriggerEventElement` buffers.


`PhysicsBody` also carries normalized rotation and angular velocity. `PhysicsWorldBridge` synchronizes these fields in both directions, while the built-in Jitter2 adapter maps them to rigid-body orientation and angular velocity without exposing Jitter2 types.

Capable backends may implement IEcsPhysicsQueryBackend to expose PhysicsWorldBridge.Raycast and OverlapSphere with ECS entity mapping and reusable query scratch buffers.
