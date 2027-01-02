// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace XEngine.Runtime.Profiling;

/// <summary>Serialize optional samples on a worker. Never hold the lock while
/// writing to a pipe. Bound both queued characters and pending line count.</summary>
internal sealed class TelemetryConsole
{
    internal const int MaxLines = 256;
    internal const int MaxChars = 256 * 1024;
    private readonly Queue<string> _lines = new();
    private Task? _worker;
    private int _chars;
    private int _dropped;

    public void Write(string line)
    {
        lock (_lines)
        {
            if (_lines.Count >= MaxLines || line.Length > MaxChars - _chars)
                ++_dropped;
            else
            {
                _lines.Enqueue(line);
                _chars += line.Length;
            }
            _worker ??= Task.Run(Drain);
        }
    }

    private void Drain()
    {
        while (true)
        {
            string message;
            lock (_lines)
            {
                if (_lines.Count != 0)
                {
                    message = _lines.Dequeue();
                    _chars -= message.Length;
                }
                else if (_dropped > 0)
                {
                    message = $"[Telemetry] Console buffer limit exceeded. Dropped lines: {_dropped}.";
                    _dropped = 0;
                }
                else
                {
                    _worker = null;
                    return;
                }
            }
            try { Console.WriteLine(message); }
            catch (Exception) { /* A closed or faulty console must not stop later samples. */ }
        }
    }

    public bool Flush(int timeoutMilliseconds)
    {
        Task? pending;
        lock (_lines) pending = _worker;
        return pending == null || pending.Wait(timeoutMilliseconds);
    }
}
