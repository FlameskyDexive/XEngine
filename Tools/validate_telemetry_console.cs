#!/usr/bin/env dotnet
#:project ../XEngine.Runtime/XEngine.Runtime.csproj
#:property AssemblyName=XEngine.Runtime.Test
#:property PublishAot=false

// Run with standard output redirected on Windows to exercise the player path.
using XEngine.Runtime;
using XEngine.Runtime.Profiling;

static void Check(bool ok, string message)
{
    if (!ok) throw new InvalidOperationException(message);
}

var saved = Console.Out;
var output = new DelayedOutput();
var queue = new TelemetryConsole();
try
{
    Console.SetOut(output);
    Check(queue.Flush(0), "Empty console blocked");
    queue.Write("start");
    Check(output.Writing.Wait(5000), "No background write");
    Check(!queue.Flush(1), "Writer ignored timeout");
    for (int i = 0; i < TelemetryConsole.MaxLines; i++) queue.Write($"#{i}");
    queue.Write("overflow1");
    queue.Write("overflow2");
    output.Release.Set();
    Check(queue.Flush(5000), "Writer did not drain");
    string[] lines = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
    Check(lines.Length == TelemetryConsole.MaxLines + 2 && lines[0] == "start" &&
        lines[^1].Contains("Dropped lines: 2."), "Lost line count");
    for (int i = 0; i < TelemetryConsole.MaxLines; i++) Check(lines[i + 1] == $"#{i}", "Reordered output");
    queue.Write(new string('x', TelemetryConsole.MaxChars + 1));
    Check(queue.Flush(5000) && output.ToString().Contains("Dropped lines: 1."), "Missing size guard");
    output.ThrowOnce = true;
    queue.Write("closed");
    queue.Write("next");
    Check(queue.Flush(5000) && output.ToString().EndsWith("next" + Environment.NewLine), "Failed to resume");

    int thread = Environment.CurrentManagedThreadId;
    int logs = 0;
    void Observe(string message, DebugStackTrace? trace, LogSeverity level)
    {
        Check(thread == Environment.CurrentManagedThreadId && trace?.StackFrames.Length > 0, "Subscriber context");
        Check(level == LogSeverity.Normal && message == "observed", "Subscriber payload");
        logs++;
    }
    Debug.OnLog += Observe;
    try { Debug.LogTelemetry("observed"); }
    finally { Debug.OnLog -= Observe; }
    Check(logs == 1, "Missed subscriber");
    Debug.LogTelemetry("player");
    Check(Debug.FlushTelemetry(5000) && output.ToString().EndsWith("player" + Environment.NewLine), "Lost player sample");
}
finally
{
    output.Release.Set();
    Console.SetOut(saved);
}

Console.WriteLine("PASS bounded console, slow pipe, ordering, recovery, subscriber trace and flush");

sealed class DelayedOutput : StringWriter
{
    public ManualResetEventSlim Writing = new();
    public ManualResetEventSlim Release = new();
    public bool ThrowOnce;
    public override void WriteLine(string? value)
    {
        if (value == "start")
        {
            Writing.Set();
            if (!Release.Wait(8000)) throw new IOException("Producer blocked");
        }
        if (ThrowOnce)
        {
            ThrowOnce = false;
            throw new IOException("Closed pipe");
        }
        base.WriteLine(value);
    }
}
