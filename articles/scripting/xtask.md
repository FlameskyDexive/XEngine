# XTask 异步

XTask 是 XEngine 的零分配异步/协程库，命名空间为 `XEngine.Async`（完整类型清单见
[API 参考 · XEngine.Async](/api/XEngine.Async.html)）。它由引擎自身帧循环驱动，是引擎推荐的
协程、定时等待与帧驱动逻辑方案，取代 `System.Threading.Tasks.Task`、`Thread`、`async void`
以及迭代器式协程。既有 `Task` 代码（如资产包、构建管线）可以保留，在边界用
`.AsXTask()` / `.AsTask()` 桥接。

## 基本形态

- **`async XTask` / `async XTask<T>`**：协程主体；同步完成路径零分配。
- **`async XTaskVoid`**：发射后不管（fire-and-forget），调用处加 `.Forget()`。
- 稳态帧操作符（延迟/等待/让步）由池化资源支撑，每帧运行零分配。

```csharp
using XEngine.Async;

async XTask RespawnRoutine()
{
    await XTask.Delay(TimeSpan.FromSeconds(2f), DelayType.DeltaTime);
    await XTask.WaitUntil(() => _spawnPointFree);
    SpawnPlayer();
}

// 发射后不管：
RespawnRoutine().Forget();
```

## 时间与帧

| API | 用途 |
|---|---|
| `XTask.Yield(FrameTiming)` | 让出到指定帧阶段（`FixedUpdate` / `Update` / `LateUpdate` / `EndOfFrame`） |
| `XTask.NextFrame` | 等待下一帧 |
| `XTask.DelayFrame(n)` | 等待 n 帧 |
| `XTask.Delay(TimeSpan, DelayType)` | 按时间等待；`DelayType` ∈ {`DeltaTime`, `IgnoreTimeScale`, `Realtime`} |

选择正确的 `FrameTiming` 很重要。注意：当前版本中 `LateUpdate` 阶段紧随 `Update` 之后执行
（场景的 `Update()` 打包了 Start/Update/LateUpdate）。

## 条件与组合

- `XTask.WaitUntil` / `WaitWhile` / `WaitUntilCanceled`：条件等待。
- `XTask.WhenAll` / `XTask.WhenAny`：组合多个任务。
- 手动完成源：`AutoResetXTaskCompletionSource<T>`（池化、单次等待）与
  `XTaskCompletionSource<T>`（多订阅、事件风格），用于事件驱动的手动完成。

## 线程与取消

- 引擎默认不安装 `SynchronizationContext`，`await` 的延续运行在**完成线程**上。需要回到主线程
  或线程池时显式调用 `XTask.SwitchToMainThread()` / `SwitchToThreadPool()`，或安装
  `XTaskSynchronizationContext`。
- 取消使用标准 `CancellationToken`；`cts.CancelAfterSlim(ms)` 把超时调度在帧循环上而非定时器线程。

## 规则与常见陷阱

- 每帧热路径代码内**禁止 `await`**（分析器规则 PR0005）。XTask 协程用于非热路径的玩法/工具
  代码；帧泵 `XTaskLoopHelper.Tick` 本身对空队列早退、零分配。
- `Task` 互操作（`xTask.AsTask()` / `AsValueTask()`、`task.AsXTask()`、
  `AssetBundles` 异步操作的 `.AsXTask()`）只在库边界使用，帧循环代码内保持 XTask。
