# XEngine ECS Animation

Optional XEngine DOTS package. Install it explicitly or through com.xengine.feature.dots.

`EcsAnimationWorld` evaluates pooled request and result buffers. Backends return
root transforms in `AnimationResult`, which are written to the optional
`AnimationRootTransform` component. Backend implementations consume the spans
during `Evaluate` and do not retain them.

