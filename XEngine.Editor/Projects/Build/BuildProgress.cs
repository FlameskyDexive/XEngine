// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;

using XEngine.Runtime;

namespace XEngine.Editor.Build;

/// <summary>
/// A single log entry produced during a build, carrying severity metadata
/// so the UI can render it with the same style as the console panel.
/// </summary>
public sealed class BuildLogEntry
{
    public string Message { get; init; } = string.Empty;
    public LogSeverity Severity { get; init; } = LogSeverity.Normal;
    public DateTime Timestamp { get; init; } = DateTime.Now;
}

/// <summary>
/// Container for build progress information.
/// The build pipeline writes log lines from a background thread,
/// while the editor UI reads them from the main thread.
/// </summary>
public sealed class BuildProgress
{
    /// <summary>
    /// The progress value of the build, between 0 and 1.
    /// It's thread-safe and can be updated from the build pipeline to reflect progress in the UI.
    /// </summary>
    public volatile float ProgressValue;

    private readonly object _lock = new();
    private readonly List<BuildLogEntry> _entries = [];
    private readonly CancellationTokenSource _cancellation = new();
    private bool _acceptCancellation = true;

    public CancellationToken CancellationToken => _cancellation.Token;
    public bool CanCancel
    {
        get { lock (_lock) return _acceptCancellation && !_cancellation.IsCancellationRequested; }
    }

    /// <summary>Request cancellation without blocking the editor on process cleanup.</summary>
    public void Cancel()
    {
        lock (_lock)
        {
            if (!_acceptCancellation || _cancellation.IsCancellationRequested) return;
            _ = _cancellation.CancelAsync();
        }
    }

    // Serialize the last cancellation request with committing the output and launching it.
    internal void StopAcceptingCancellation()
    {
        lock (_lock) _acceptCancellation = false;
    }

    /// <summary>
    /// Whether the build has finished, including cleanup after cancellation.
    /// </summary>
    public bool IsComplete => Result != null;

    /// <summary>
    /// The final result, available once <see cref="IsComplete"/> is true.
    /// </summary>
    public BuildResult? Result => _result;
    private volatile BuildResult? _result;

    /// <summary>Only explicit progress updates, excluding raw compiler output.</summary>
    public Action<string, float>? OnLog;

    internal Action<string, LogSeverity>? CompilerOutput;

    internal void LogCompilerLine(string line, bool isError)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        LogSeverity severity = isError ? LogSeverity.Error : BuildPipeline.ClassifyDotnetLine(line);
        Log(line, severity);
        CompilerOutput?.Invoke(line, severity);
    }

    /// <summary>
    /// Appends a log line with default (Normal) severity and updates the <see cref="ProgressValue"/>.
    /// </summary>
    public void Log(string message, float value)
    {
        ProgressValue = value;
        Log(message, LogSeverity.Normal);
        OnLog?.Invoke(message, value);
    }

    /// <summary>
    /// Appends a log line with default (Normal) severity.
    /// </summary>
    public void Log(string message)
    {
        Log(message, LogSeverity.Normal);
    }

    /// <summary>
    /// Appends a log line with the given severity.
    /// </summary>
    public void Log(string message, LogSeverity severity)
    {
        lock (_lock)
        {
            _entries.Add(new BuildLogEntry
            {
                Message = message,
                Severity = severity,
                Timestamp = DateTime.Now,
            });
        }
    }

    /// <summary>
    /// Marks the build as complete with the given result. It's thread-safe but should only be called once at the end of the build pipeline.
    /// </summary>
    public void Complete(BuildResult result)
    {
        StopAcceptingCancellation();
        if (result.Success) ProgressValue = 1f;
        _result = result;
    }

    public string ToString(LogSeverity severity)
    {
        var sb = new StringBuilder();
        lock (_lock)
        {
            foreach (var entry in _entries)
            {
                if (entry.Severity == severity)
                    sb.AppendLine(entry.Message);
            }
        }
        return sb.ToString();
    }

    public override string ToString()
    {
        var sb = new StringBuilder();
        lock (_lock)
        {
            foreach (var entry in _entries)
            {
                sb.AppendLine(entry.Message);
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// Returns a thread-safe snapshot of all log entries accumulated so far.
    /// </summary>
    public List<BuildLogEntry> GetEntries()
    {
        lock (_lock)
        {
            return [.. _entries];
        }
    }

    /// <summary>
    /// Returns the last entry as the current build state.
    /// </summary>
    public BuildLogEntry GetState()
    {
        lock (_lock)
        {
            if (_entries.Count > 0)
                return _entries[^1];
            else
                return null;
        }
    }

    /// <summary>
    /// Returns the thread-safe number of log entries.
    /// </summary>
    public int EntryCount
    {
        get { lock (_lock) { return _entries.Count; } }
    }
}

