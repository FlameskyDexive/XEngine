# XEngine ECS Graphics

Optional XEngine DOTS package. Install it explicitly or through com.xengine.feature.dots.

`EcsRenderWorld` extracts instances into an `ArrayPool<RenderInstance>` buffer.
The legacy `IEcsGraphicsBackend` path receives one read-only span. A backend that
implements `IEcsGraphicsBatchBackend` receives contiguous `RenderBatch` ranges keyed
by mesh, material, and layer, followed by one instance-buffer upload through
`IEcsGraphicsRhiSink`.

The package owns the RHI-neutral contract. The host renderer supplies the sink that
maps `UploadInstances` to its structured GPU buffer and maps `SubmitBatch` to the
existing mesh/material pipeline. The spans are borrowed and must be consumed during
the call. They must not be retained after return.

