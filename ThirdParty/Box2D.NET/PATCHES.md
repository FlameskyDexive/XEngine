# Box2D.NET in XEngine

XEngine.Runtime references this project directly so the engine can avoid managed
allocations in a steady physics step. The baseline is the C# kernel from
[ikpil/Box2D.NET 3.1.654](https://github.com/ikpil/Box2D.NET/tree/5efc96def866edbb4e5a9368d84de5bf8c2dcaca/src/Box2D.NET)
at commit `5efc96def866edbb4e5a9368d84de5bf8c2dcaca`, as recorded in the
NuGet package. See the upstream [MIT license](LICENSE).

## Local changes

- `Box2D.NET.csproj` targets the engine's .NET 11 runtime with `ENABLED`.
  It retains the original binary identity `Box2D.NET, Version=1.0.0.0`.
- `B2World`, `B2Worlds` and `B2StepContext` give each world its own step context.
  The world lock prevents reentry. Step inputs are overwritten on entry.
  Clear references to body arrays, arena buffers and solver counters after
  all tasks complete, before unlocking. Release the context when clearing the world.
- `B2Sensors` sorts the populated visitor span using a cached comparison for
  the existing shape ordering. This avoids the comparison delegate created by
  the runtime for each nontrivial array sort.
- `B2Solvers` keeps the fixed-size graph color table in an inline array local
  to the solve. Stages copy individual segments by value.
- `B2BodyState`, `B2ContactSolvers` and the distance, motor, prismatic,
  revolute, weld and wheel joint solvers reuse a thread-local dummy state for
  static bodies. Each use copies the identity state, including the rotation.
  Keep the dummy within a single leaf operation. Never retain it across a
  callback, nested solve or task boundary.

## Updating

Diff the kernel against the pinned commit, review upstream fixes and reapply
only the remaining changes. Check the assembly identity and public API, update
the version and license notice, then run the upstream unit tests and the
[XEngine physics probe](../../Packages/com.xengine.2d.navigation/Tests~/PhysicsProbe.md).
Compare motion and event order with an unmodified build on the same platform.
The probe checks allocations after warm-up on the calling thread. New worker
threads, storage growth and application callbacks can still allocate.
