using System;
using System.Collections.Generic;
using XEngine.Echo;
using XEngine.Runtime;

namespace XEngine.Editor;

[Flags]
public enum AssetImportLogFlags { None = 0, Error = 1, Warning = 2 }

/// <summary>A bounded diagnostic from the latest accepted import attempt, not the global Console.</summary>
[Serializable]
public sealed class AssetImportDiagnostic
{
    [SerializeField] public AssetImportLogFlags Severity;
    [SerializeField] public string Message = "";
    [SerializeField] public string StackTrace = "";
}

/// <summary>
/// Importers are synchronous even when dispatched to the import worker. Capture only the top
/// import scope on the emitting thread; unrelated threads and nested dependency imports cannot
/// donate their diagnostics to this asset. Dispose before publishing the diagnostic snapshot.
/// </summary>
internal sealed class ImportDiagnosticScope : IDisposable
{
    internal const int MaxRecords = 64, MaxTextLength = 4096, MaxRetainedCharacters = 65536;
    [ThreadStatic] private static ImportDiagnosticScope? s_current;
    private readonly ImportDiagnosticScope? _previous;
    private readonly List<AssetImportDiagnostic> _records = new();
    private int _characters, _droppedErrors, _droppedWarnings;

    internal ImportDiagnosticScope(AssetImportDiagnostic[]? initial = null)
    {
        if (initial != null)
            foreach (var record in initial) Add(record.Severity, record.Message, record.StackTrace);
        _previous = s_current;
        s_current = this;
        Debug.OnLog += Capture;
    }

    private void Capture(string message, DebugStackTrace? trace, LogSeverity severity)
    {
        if (!ReferenceEquals(s_current, this)) return;
        AssetImportLogFlags kind = severity switch
        {
            LogSeverity.Warning => AssetImportLogFlags.Warning,
            LogSeverity.Error or LogSeverity.Exception => AssetImportLogFlags.Error,
            _ => AssetImportLogFlags.None,
        };
        if (kind != AssetImportLogFlags.None) Add(kind, message, trace?.ToString());
    }

    internal void Add(AssetImportLogFlags severity, string message, string? stack = null)
    {
        message = Limit(message);
        stack = Limit(stack ?? "");
        // Leave two slots for overflow summaries, so a late error after a warning flood still
        // participates in i:errors. No history, unbounded strings, assets or exception objects.
        if (_records.Count >= MaxRecords - 2 || _characters + message.Length + stack.Length > MaxRetainedCharacters)
        {
            if (severity == AssetImportLogFlags.Error) _droppedErrors++;
            else _droppedWarnings++;
            return;
        }
        _characters += message.Length + stack.Length;
        _records.Add(new() { Severity = severity, Message = message, StackTrace = stack });
    }

    internal void AddFailure(string message, string? stack)
    {
        foreach (var record in _records)
            if (record.Severity == AssetImportLogFlags.Error && record.Message.Contains(Limit(message), StringComparison.Ordinal)) return;
        Add(AssetImportLogFlags.Error, message, stack);
    }

    internal AssetImportDiagnostic[] Snapshot()
    {
        if (_records.Count == 0 && _droppedErrors == 0 && _droppedWarnings == 0) return Array.Empty<AssetImportDiagnostic>();
        var result = new List<AssetImportDiagnostic>(_records);
        if (_droppedErrors > 0) result.Add(new() { Severity = AssetImportLogFlags.Error, Message = $"{_droppedErrors} additional import errors omitted." });
        if (_droppedWarnings > 0) result.Add(new() { Severity = AssetImportLogFlags.Warning, Message = $"{_droppedWarnings} additional import warnings omitted." });
        return result.ToArray();
    }

    private static string Limit(string text) => text.Length <= MaxTextLength ? text : text[..(MaxTextLength - 1)] + "…";

    public void Dispose()
    {
        Debug.OnLog -= Capture;
        s_current = _previous;
    }
}
