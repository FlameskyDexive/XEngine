// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Engines;
using XEngine.Async;

namespace XEngine.Runtime.Benchmarks;

// XTask hot-path benchmarks. All target the steady-state, pooled, frame-loop-driven paths that
// gameplay code exercises every frame. Targets (validated in docs/superpowers/specs):
//   - Tick on an empty phase: sub-100ns per call (runs once per phase per frame).
//   - async XTask sync completion: 0 bytes allocated (the zero-alloc hot path).
//   - AutoReset TCS round-trip: 0 bytes allocated steady-state (pool absorbs reuse).
//   - Yield + Tick round-trip: 0 bytes allocated steady-state.

[MemoryDiagnoser]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
[CategoriesColumn]
public class XTaskBenchmarks
{
    // A cached no-op continuation so the Yield/Post benchmarks measure XTask's cost, not the
    // benchmark's own closure allocation per invocation.
    private static readonly Action s_noopContinuation = static () => { };

    [GlobalSetup]
    public void Setup()
    {
        XTaskLoopHelper.Initialize(Environment.CurrentManagedThreadId);
    }

    // ---- Per-frame pump cost (the only XTask work that runs every frame unconditionally) ----

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Pump")]
    public void Tick_EmptyUpdatePump() => XTaskLoopHelper.Tick(FrameTiming.Update);

    [Benchmark]
    [BenchmarkCategory("Pump")]
    public void Tick_AllFourPhasesEmpty()
    {
        XTaskLoopHelper.Tick(FrameTiming.FixedUpdate);
        XTaskLoopHelper.Tick(FrameTiming.Update);
        XTaskLoopHelper.Tick(FrameTiming.LateUpdate);
        XTaskLoopHelper.Tick(FrameTiming.EndOfFrame);
    }

    // ---- Zero-alloc async completion ----

    [Benchmark]
    [BenchmarkCategory("AsyncCompletion")]
    public void AsyncXTask_SyncCompletion() => SyncVoidAsync().GetAwaiter().GetResult();

    [Benchmark]
    [BenchmarkCategory("AsyncCompletion")]
    public int AsyncXTask_TypedSyncCompletion() => SyncValueAsync().GetAwaiter().GetResult();

    [Benchmark]
    [BenchmarkCategory("AsyncCompletion")]
    public void AsyncXTask_OneAwaitCompletion() => OneAwaitAsync().GetAwaiter().GetResult();

    // ---- Pool round-trip ----

    [Benchmark]
    [BenchmarkCategory("Pool")]
    public void AutoResetTcs_RoundTrip()
    {
        var tcs = AutoResetXTaskCompletionSource.Create();
        tcs.TrySetResult();
        tcs.Task.GetAwaiter().GetResult();
    }

    [Benchmark]
    [BenchmarkCategory("Pool")]
    public void AutoResetTcs_Typed_RoundTrip()
    {
        var tcs = AutoResetXTaskCompletionSource<int>.Create();
        tcs.TrySetResult(7);
        tcs.Task.GetAwaiter().GetResult();
    }

    // ---- Frame-driven operator round-trip (steady-state, pool absorbs) ----

    [Benchmark]
    [BenchmarkCategory("FrameDriven")]
    public void Yield_RegisterAndTick()
    {
        XTask.Yield().GetAwaiter().UnsafeOnCompleted(s_noopContinuation);
        XTaskLoopHelper.Tick(FrameTiming.Update);
    }

    [Benchmark]
    [BenchmarkCategory("FrameDriven")]
    public void DelayFrame1_RegisterAndTick()
    {
        // DelayFrame(1) completes on the first poll (next frame). Register a continuation, tick to
        // resolve it, then GetResult to return the pooled promise to its pool — the same lifecycle a
        // real `await XTask.DelayFrame(1)` follows (the awaiter calls GetResult after completion).
        XTask t = XTask.DelayFrame(1, FrameTiming.Update);
        t.GetAwaiter().UnsafeOnCompleted(s_noopContinuation);
        XTaskLoopHelper.Tick(FrameTiming.Update); // completes + fires continuation
        t.GetAwaiter().GetResult();               // observes result + recycles the promise
    }

    [Benchmark]
    [BenchmarkCategory("FrameDriven")]
    public void Post_AndTick()
    {
        XTask.Post(s_noopContinuation, FrameTiming.Update);
        XTaskLoopHelper.Tick(FrameTiming.Update);
    }

    // ---- Async helpers (sync-completing: must be zero-alloc on the hot path) ----

    private static async XTask SyncVoidAsync()
    {
        // No await — runs to completion synchronously, never allocates a runner.
    }

    private static async XTask<int> SyncValueAsync()
    {
        return 42;
    }

    private static async XTask OneAwaitAsync()
    {
        // Awaiting an already-completed XTask still completes synchronously (no runner allocation).
        await XTask.CompletedTask;
    }
}
