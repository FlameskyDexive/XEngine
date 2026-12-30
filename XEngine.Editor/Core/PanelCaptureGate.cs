// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Diagnostics;
using System.Threading;
using XEngine.Runtime;

namespace XEngine.Editor.Core;

/// <summary>One-shot rendezvous between a panel capture and a live log entry.
/// Never searches previous frames or the editor log file. The main thread
/// keeps updating and rendering while the producer finishes its work.</summary>
internal sealed class PanelCaptureGate(string prefix, TimeSpan timeout, long started)
{
    internal enum Status { Waiting, Ready, TimedOut }
    private int _state;

    internal string Prefix => prefix;

    internal void Observe(string message, LogSeverity severity, long now)
    {
        if (severity is not (LogSeverity.Normal or LogSeverity.Success) ||
            message == null || !message.StartsWith(prefix, StringComparison.Ordinal)) return;
        Interlocked.CompareExchange(ref _state,
            (int)(Expired(now) ? Status.TimedOut : Status.Ready), (int)Status.Waiting);
    }

    internal Status Poll(long now)
    {
        if (Expired(now))
            Interlocked.CompareExchange(ref _state, (int)Status.TimedOut, (int)Status.Waiting);
        return (Status)Volatile.Read(ref _state);
    }

    private bool Expired(long now) => Stopwatch.GetElapsedTime(started, now) >= timeout;
}
