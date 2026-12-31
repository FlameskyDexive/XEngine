#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:package BenchmarkDotNet@0.15.8
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/benchmark_editor_pointer.cs -c Release
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;
using XEngine.Editor.Core;
using XEngine.Runtime;

BenchmarkRunner.Run<BackgroundPointer>();

// Measure scheduling only. A true result would also submit a frame in the editor.
[InProcess, MemoryDiagnoser, WarmupCount(3), IterationCount(8)]
public class BackgroundPointer
{
    private readonly EditorApplication _editor = new();

    [GlobalSetup]
    public void Setup() => _editor.FrameScheduler.SetFocused(false);

    [Benchmark(Baseline = true)]
    public bool RawMotion()
    {
        _editor.InvalidateSurface(EditorSurfaceDirtyReason.Input);
        return _editor.FrameScheduler.ShouldRender(1);
    }

    [Benchmark]
    public bool UnroutedMotion()
    {
        _editor.OnEditorMouseChanged(MouseButton.Unknown, 42, 64, false, true);
        _editor.FrameScheduler.UpdatePointer(null, false);
        return _editor.FrameScheduler.ShouldRender(1);
    }
}
