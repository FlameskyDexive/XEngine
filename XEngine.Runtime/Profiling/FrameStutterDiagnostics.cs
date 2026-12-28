// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Diagnostics;

namespace XEngine.Runtime.Profiling;

/// <summary>One slow frame measured on the main thread, excluding uninstrumented idle time.</summary>
public readonly record struct SlowFrame(long Frame, double CpuMilliseconds, string Operation,
    double SelfMilliseconds, string? Script, double ScriptMilliseconds)
{
    /// <summary>GC suspension during the active frame. May overlap render-thread waits.</summary>
    public double GcPauseMilliseconds { get; init; }
    public long MainThreadAllocatedBytes { get; init; }
    public double EndFrameMilliseconds { get; init; }
    public double RenderThreadWaitMilliseconds { get; init; }
}

/// <summary>Game-thread history of slow CPU frames. The most expensive scope excludes nested work.</summary>
public static class FrameStutterDiagnostics
{
    private static readonly SlowFrame[] s_history = new SlowFrame[64];
    private static int s_next;
    private static long s_longestScript;
    private static string? s_scriptType;
    private static string? s_method;
    private static Presentation s_present;

    // The profiler publishes marker scopes at the next simulation step. Save the
    // matching frame end now, before target-FPS sleeps or the next event pump.
    internal readonly record struct Presentation(double ActiveMs, double EndMs, double WaitMs,
        double PauseMs, long AllocatedBytes);

    internal static void RecordPresentation(Presentation sample) => s_present = sample;

    /// <summary>Recorded CPU time needed for a report. Set to zero to disable.</summary>
    public static double ThresholdMilliseconds { get; set; } = 1000.0 / 30;
    /// <summary>Measure the most expensive individual script callback without recording every call.</summary>
    public static bool TrackScripts { get; set; } = true;
    /// <summary>Number of reports available, up to 64.</summary>
    public static int Count { get; private set; }
    /// <summary>Get a report by age. Zero is the latest.</summary>
    public static SlowFrame Get(int age = 0)
    {
        if ((uint)age >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(age));
        return s_history[(s_next + s_history.Length - 1 - age) % s_history.Length];
    }

    /// <summary>Clear reports and any script attribution in progress.</summary>
    public static void Clear()
    {
        Count = s_next = 0;
        s_present = default;
        Array.Clear(s_history);
        ResetScript();
    }

    private static void ResetScript()
    {
        s_longestScript = 0;
        s_scriptType = null;
        s_method = null;
    }

    internal readonly struct Callback(MonoBehaviour component, string method) : IDisposable
    {
        private readonly long _start = TrackScripts && ThresholdMilliseconds > 0 ? Stopwatch.GetTimestamp() : 0;
        public void Dispose()
        {
            if (_start == 0) return;
            long ticks = Stopwatch.GetTimestamp() - _start;
            if (ticks <= s_longestScript) return;
            s_longestScript = ticks;
            s_scriptType = component.GetType().Name;
            s_method = method;
        }
    }

    internal static void Analyze(long frame, ReadOnlySpan<ProfilerFrames.Entry> entries)
    {
        var present = s_present;
        s_present = default;
        long total = 0;
        foreach (ref readonly var e in entries)
            if (e.Depth == 0 && e.EndTicks > e.StartTicks) total += e.EndTicks - e.StartTicks;
        double markedMs = total * ProfilerFrames.MsPerTick;
        double ms = Math.Max(markedMs, present.ActiveMs);
        if (ThresholdMilliseconds > 0 && ms >= ThresholdMilliseconds)
        {
            // Reverse preorder: each immediate child's inclusive time is counted exactly once.
            Span<long> children = stackalloc long[256];
            children.Clear();
            long max = 0;
            int best = 0;
            for (int i = entries.Length - 1; i >= 0; i--)
            {
                ref readonly var e = ref entries[i];
                long elapsed = Math.Max(0, e.EndTicks - e.StartTicks);
                long self = elapsed - children[e.Depth];
                children[e.Depth] = 0;
                if (e.Depth > 0) children[e.Depth - 1] += elapsed;
                if (self > max) { max = self; best = e.Id; }
            }
            double selfMs = max * ProfilerFrames.MsPerTick;
            string operation = ProfilerFrames.NameOf(best);
            if (present.EndMs > selfMs)
                (operation, selfMs) = ("EndFrame", present.EndMs);
            double outside = ms - markedMs - present.EndMs;
            if (outside > selfMs)
                (operation, selfMs) = ("Outside profiler scopes", outside);
            s_history[s_next] = new SlowFrame(frame, ms, operation, selfMs,
                s_scriptType == null ? null : $"{s_scriptType}.{s_method}", s_longestScript * ProfilerFrames.MsPerTick)
            {
                GcPauseMilliseconds = present.PauseMs,
                MainThreadAllocatedBytes = present.AllocatedBytes,
                EndFrameMilliseconds = present.EndMs,
                RenderThreadWaitMilliseconds = present.WaitMs
            };
            s_next = (s_next + 1) % s_history.Length;
            Count = Math.Min(Count + 1, s_history.Length);
        }
        ResetScript();
    }
}
