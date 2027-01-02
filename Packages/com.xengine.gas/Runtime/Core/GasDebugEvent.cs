// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

namespace XEngine.GAS;

/// <summary>Categories of diagnostic events emitted to <see cref="IGasDebugSink"/>.</summary>
public enum GasDebugEventKind : byte
{
    TagChanged = 0,
    AttributeChanged = 1,
    EffectApplied = 2,
    EffectExecuted = 3,
    EffectRemoved = 4,
    EffectImmunity = 5,
    EffectStackChanged = 6,
    AbilityGranted = 7,
    AbilityRemoved = 8,
    AbilityActivated = 9,
    AbilityActivationFailed = 10,
    AbilityEnded = 11,
    AbilityCancelled = 12,
    GameplayEventSent = 13,
    CueTriggered = 14,
}

/// <summary>Lightweight diagnostic record emitted only when a debug sink is attached.</summary>
public readonly struct GasDebugEvent
{
    public readonly float Timestamp;
    public readonly long Frame;
    public readonly GasDebugEventKind Kind;
    public readonly string OwnerName;
    public readonly string SourceName;
    public readonly string Subject;
    public readonly string Detail;

    public GasDebugEvent(
        float timestamp,
        long frame,
        GasDebugEventKind kind,
        string ownerName,
        string sourceName,
        string subject,
        string detail)
    {
        Timestamp = timestamp;
        Frame = frame;
        Kind = kind;
        OwnerName = ownerName;
        SourceName = sourceName;
        Subject = subject;
        Detail = detail;
    }
}

/// <summary>Observer interface consumed by editor debuggers and automated telemetry.</summary>
public interface IGasDebugSink
{
    void OnEvent(in GasDebugEvent evt);
}

/// <summary>Fixed-capacity ring buffer for live runtime combat logging without unbounded growth.</summary>
public sealed class GasDebugLogRingBuffer : IGasDebugSink
{
    private readonly GasDebugEvent[] _buffer;
    private int _head;
    private int _count;

    public GasDebugLogRingBuffer(int capacity = 512)
    {
        if (capacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(capacity));
        _buffer = new GasDebugEvent[capacity];
    }

    public int Capacity => _buffer.Length;
    public int Count => _count;

    public void OnEvent(in GasDebugEvent evt)
    {
        int writeIndex = (_head + _count) % _buffer.Length;
        _buffer[writeIndex] = evt;
        if (_count < _buffer.Length)
            _count++;
        else
            _head = (_head + 1) % _buffer.Length;
    }

    /// <summary>Reads entry at chronological index <paramref name="index"/> (0 = oldest).</summary>
    public ref readonly GasDebugEvent GetAt(int index)
    {
        if ((uint)index >= (uint)_count)
            throw new ArgumentOutOfRangeException(nameof(index));
        return ref _buffer[(_head + index) % _buffer.Length];
    }

    public void Clear()
    {
        Array.Clear(_buffer, 0, _buffer.Length);
        _head = 0;
        _count = 0;
    }
}
