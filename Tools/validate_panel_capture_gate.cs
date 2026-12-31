#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

using XEngine.Editor.Core;
using XEngine.Runtime;
using State = XEngine.Editor.Core.PanelCaptureGate.Status;

const string prefix = "[World] loaded ";
long second = System.Diagnostics.Stopwatch.Frequency;
PanelCaptureGate Begin() => new(prefix, TimeSpan.FromSeconds(2), second);
static void Expect(State state, State expected)
{
    if (state != expected) throw new Exception($"Unexpected gate {state}, expected {expected}.");
}

var gate = Begin();
gate.Observe("Old message " + prefix, LogSeverity.Normal, second);
gate.Observe("[world] loaded 1", LogSeverity.Normal, second);
gate.Observe(prefix, LogSeverity.Warning, second);
gate.Observe(prefix, LogSeverity.Exception, second);
gate.Observe(prefix, LogSeverity.Error, second);
Expect(gate.Poll(second * 2), State.Waiting);
await Task.Run(() => gate.Observe(prefix + "12", LogSeverity.Normal, second * 2));
// Polling can be late when the next frame includes a pipeline build.
Expect(gate.Poll(second * 4), State.Ready);
var ready = Begin();
ready.Observe(prefix, LogSeverity.Success, second);
Expect(ready.Poll(second), State.Ready);
var missing = Begin();
Expect(missing.Poll(second * 3 - 1), State.Waiting);
Expect(missing.Poll(second * 3), State.TimedOut);
missing.Observe(prefix, LogSeverity.Normal, second * 2);
Expect(missing.Poll(second * 4), State.TimedOut);
var late = Begin();
late.Observe(prefix, LogSeverity.Normal, second * 3);
Expect(late.Poll(second * 3), State.TimedOut);
Console.WriteLine("PASS live panel readiness, literal prefix, severity, worker delivery, missed and late signals");
