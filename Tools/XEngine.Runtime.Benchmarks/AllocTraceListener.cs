// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.Tracing;

namespace XEngine.Runtime.Benchmarks;

/// <summary>
/// In-process sampler for the runtime's GCAllocationTick event (fires roughly once per 100 KB
/// allocated per type). Attribution is statistical, not exact, but thousands of measured frames
/// give a stable ranking of which types drive per-frame allocation. Enabled by
/// <c>XENGINE_ALLOC_TRACE=1</c> so the default probe path stays listener-free.
/// </summary>
internal sealed class AllocTraceListener : EventListener
{
    private readonly ConcurrentDictionary<string, long> _bytesByType = new();
    private volatile bool _recording;

    public static AllocTraceListener? TryCreate() =>
        Environment.GetEnvironmentVariable("XENGINE_ALLOC_TRACE") == "1" ? new AllocTraceListener() : null;

    protected override void OnEventSourceCreated(EventSource eventSource)
    {
        if (eventSource.Name == "Microsoft-Windows-DotNETRuntime")
            EnableEvents(eventSource, EventLevel.Verbose, (EventKeywords)0x1); // GC keyword
    }

    protected override void OnEventWritten(EventWrittenEventArgs eventData)
    {
        if (!_recording || eventData.EventName == null || !eventData.EventName.StartsWith("GCAllocationTick", StringComparison.Ordinal))
            return;
        IReadOnlyList<string>? names = eventData.PayloadNames;
        IReadOnlyList<object?>? payload = eventData.Payload;
        if (names == null || payload == null)
            return;

        string? typeName = null;
        long amount = 0;
        for (int i = 0; i < names.Count; i++)
        {
            switch (names[i])
            {
                case "TypeName":
                    typeName = payload[i] as string;
                    break;
                case "AllocationAmount64":
                    amount = Convert.ToInt64(payload[i]);
                    break;
                case "AllocationAmount" when amount == 0:
                    amount = Convert.ToInt64(payload[i]);
                    break;
            }
        }

        if (typeName != null && amount > 0)
            _bytesByType.AddOrUpdate(typeName, static (_, add) => add, static (_, existing, add) => existing + add, amount);
    }

    public void BeginScenario()
    {
        _bytesByType.Clear();
        _recording = true;
    }

    /// <summary>Stops recording and returns sampled bytes per type, descending.</summary>
    public List<KeyValuePair<string, long>> EndScenario()
    {
        _recording = false;
        var rows = new List<KeyValuePair<string, long>>(_bytesByType);
        rows.Sort(static (a, b) => b.Value.CompareTo(a.Value));
        return rows;
    }
}
