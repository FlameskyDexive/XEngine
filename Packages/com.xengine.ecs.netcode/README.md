# XEngine ECS Netcode

Optional XEngine DOTS package. Install it explicitly or through com.xengine.feature.dots.

`NetworkSnapshotCodec` serializes `NetworkTransformSnapshot` records into a
fixed 32-byte little-endian wire format. `EcsNetcodeWorld.Predict` integrates
predicted transforms and `ApplySnapshot` applies authoritative records by
NetworkId. The APIs are backend-neutral and can be used by a transport package.

