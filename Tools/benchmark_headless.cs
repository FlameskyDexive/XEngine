#!/usr/bin/env dotnet
#:project ../XEngine.Runtime/XEngine.Runtime.csproj
#:package BenchmarkDotNet@0.15.8
#:property PublishAot=false

// dotnet run --file Tools/benchmark_headless.cs -c Release [-- --check-only]
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;
using System.Diagnostics;
using XEngine.Runtime;
using XEngine.Runtime.Audio;

var game = new TickCounter();
var watch = Stopwatch.StartNew();
game.RunHeadless(new HeadlessRunOptions { TargetFps = 60, MaxFrames = 60 });
Console.WriteLine($"60 ticks without telemetry: {watch.Elapsed.TotalMilliseconds:F1} ms");
if (game.Ticks != 60 || watch.Elapsed.TotalSeconds < 0.90)
    throw new InvalidOperationException("Missing frame pacing without telemetry.");
game.Ticks = 0;
game.RunHeadless(new HeadlessRunOptions { FixedDeltaSeconds = 1f / 60, MaxFrames = 60 });
if (game.Ticks != 60) throw new InvalidOperationException("Fixed-step frame count.");
game.Ticks = 0;
game.RunHeadless(new HeadlessRunOptions { FixedDeltaSeconds = 1f / 60, MaxSeconds = 0.02, MaxFrames = 1_000_000 });
if (game.Ticks is <= 0 or >= 1_000_000) throw new InvalidOperationException("Fixed-step wall-clock limit.");
Console.WriteLine("PASS headless pacing, fixed-step count and timeout");
if (!args.Contains("--check-only")) BenchmarkRunner.Run<HeadlessPacing>();

public sealed class TickCounter : Game
{
    public int Ticks;
    public override void BeginUpdate()
    {
        if (!Application.IsHeadless || Window.InternalWindow != null || Graphics.Device != null
            || Graphics.HasDedicatedRenderThread || AudioContext.IsInitialized || Window.PresentCount != 0)
            throw new InvalidOperationException("Unexpected window, graphics or audio.");
        Ticks++;
    }
}

// One complete 12-frame run has 11 waits. Includes initialization, cleanup and optional file IO.
[InProcess, MemoryDiagnoser, WarmupCount(3), IterationCount(8), InvocationCount(1, 1)]
public class HeadlessPacing
{
    private readonly TickCounter _game = new();
    private readonly HeadlessRunOptions _options = new() { TargetFps = 60, MaxFrames = 12 };

    [Params(false, true)]
    public bool Telemetry { get; set; }

    [GlobalSetup]
    public void Setup() => _options.TelemetryPath = Telemetry ? Path.GetTempFileName() : null;

    [Benchmark]
    public void Run() => _game.RunHeadless(_options);

    [GlobalCleanup]
    public void Cleanup()
    {
        if (_options.TelemetryPath is { } file) File.Delete(file);
    }
}
