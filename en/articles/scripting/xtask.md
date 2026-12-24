# XTask async

XTask is XEngine's zero-allocation async/coroutine library in the `XEngine.Async` namespace
(full type listing in [API reference · XEngine.Async](xref:XEngine.Async)). It is driven by the
engine's own frame loop and is the engine's recommended solution for coroutines, timed waits,
and frame-driven logic, replacing `System.Threading.Tasks.Task`, `Thread`, `async void`, and
iterator-style coroutines. Existing `Task`-based code (such as asset bundles and the build
pipeline) can stay; bridge at boundaries with `.AsXTask()` / `.AsTask()`.

## Basic forms

- **`async XTask` / `async XTask<T>`**: coroutine bodies; the synchronous completion path
  allocates nothing.
- **`async XTaskVoid`**: fire-and-forget; call `.Forget()` at the call site.
- Steady-state frame operators (delay/wait/yield) are backed by pooled resources, so running
  them every frame allocates nothing.

```csharp
using XEngine.Async;

async XTask RespawnRoutine()
{
    await XTask.Delay(TimeSpan.FromSeconds(2f), DelayType.DeltaTime);
    await XTask.WaitUntil(() => _spawnPointFree);
    SpawnPlayer();
}

// Fire-and-forget:
RespawnRoutine().Forget();
```

## Time and frames

| API | Purpose |
|---|---|
| `XTask.Yield(FrameTiming)` | Yield until the specified frame phase (`FixedUpdate` / `Update` / `LateUpdate` / `EndOfFrame`) |
| `XTask.NextFrame` | Wait for the next frame |
| `XTask.DelayFrame(n)` | Wait n frames |
| `XTask.Delay(TimeSpan, DelayType)` | Wait by time; `DelayType` ∈ {`DeltaTime`, `IgnoreTimeScale`, `Realtime`} |

Choosing the right `FrameTiming` matters. Note: in the current version the `LateUpdate` phase
runs immediately after `Update` (the scene's `Update()` bundles Start/Update/LateUpdate).

## Conditions and combinators

- `XTask.WaitUntil` / `WaitWhile` / `WaitUntilCanceled`: condition waits.
- `XTask.WhenAll` / `XTask.WhenAny`: combine multiple tasks.
- Manual completion sources: `AutoResetXTaskCompletionSource<T>` (pooled, single-await) and
  `XTaskCompletionSource<T>` (multi-subscriber, event-style) for event-driven manual completion.

## Threading and cancellation

- The engine installs no `SynchronizationContext` by default, so `await` continuations run on
  the **completing thread**. To get back to the main thread or the thread pool, call
  `XTask.SwitchToMainThread()` / `SwitchToThreadPool()` explicitly, or install
  `XTaskSynchronizationContext`.
- Cancellation uses the standard `CancellationToken`; `cts.CancelAfterSlim(ms)` schedules the
  timeout on the frame loop rather than a timer thread.

## Rules and common pitfalls

- **`await` is forbidden inside per-frame hot-path code** (analyzer rule PR0005). XTask
  coroutines are for non-hot-path gameplay/tool code; the frame pump `XTaskLoopHelper.Tick`
  itself early-outs on an empty queue and allocates nothing.
- `Task` interop (`xTask.AsTask()` / `AsValueTask()`, `task.AsXTask()`, and `.AsXTask()` on
  `AssetBundles` async operations) is for library boundaries only; stay in XTask inside
  frame-loop code.
