# XEngine ECS SourceGen

Optional XEngine DOTS package. Install it explicitly or through com.xengine.feature.dots.

The package now ships an incremental Roslyn generator under `Build~/`. Add
`Build~/XEngine.Ecs.SourceGen.Generator.csproj` as an analyzer reference in a
project that uses the runtime attributes.

```csharp
[GenerateComponent]
public struct Position : IComponentData { public Float3 Value; }
```

The generator emits `XEngine.Ecs.Generated.EcsGeneratedRegistry` with stable,
sorted component, system, and aspect type-name arrays. Generated output is
deterministic and contains no reflection or runtime registration scan. The
generator is an optional build-time dependency and is not loaded by projects
that do not install this package.

