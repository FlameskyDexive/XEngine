// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;

namespace XEngine.Runtime.Profiling;

/// <summary>
/// Semantic category for profiler markers and counters, used for stacked CPU graphs,
/// module breakdown charts, and color-coded timeline bars.
/// </summary>
public readonly struct ProfilerCategory : IEquatable<ProfilerCategory>
{
    public const int MaxCategories = 16;

    public byte Id { get; }

    internal ProfilerCategory(byte id) => Id = id < MaxCategories ? id : (byte)(MaxCategories - 1);

    public static readonly ProfilerCategory Render = new(0);
    public static readonly ProfilerCategory Scripts = new(1);
    public static readonly ProfilerCategory Physics = new(2);
    public static readonly ProfilerCategory Animation = new(3);
    public static readonly ProfilerCategory Audio = new(4);
    public static readonly ProfilerCategory Gui = new(5);
    public static readonly ProfilerCategory Lighting = new(6);
    public static readonly ProfilerCategory Vfx = new(7);
    public static readonly ProfilerCategory Memory = new(8);
    public static readonly ProfilerCategory Loading = new(9);
    public static readonly ProfilerCategory Internal = new(10);
    public static readonly ProfilerCategory Editor = new(11);
    public static readonly ProfilerCategory Gpu = new(12);
    public static readonly ProfilerCategory Network = new(13);
    public static readonly ProfilerCategory Input = new(14);
    public static readonly ProfilerCategory Other = new(15);

    private static readonly string[] s_names =
    [
        "Rendering", "Scripts", "Physics", "Animation",
        "Audio", "UI", "Lighting", "VFX",
        "Memory", "Loading", "Internal", "Editor",
        "GPU", "Network", "Input", "Other",
    ];

    // Distinct high-contrast RGBA8888 palette (0xRRGGBBAA).
    private static readonly uint[] s_colors =
    [
        0x4CAF50FFu, // Rendering - green
        0x3B82F6FFu, // Scripts - blue
        0xF59E0BFFu, // Physics - amber
        0xA855F7FFu, // Animation - purple
        0xEC4899FFu, // Audio - pink
        0x06B6D4FFu, // UI - cyan
        0xFACC15FFu, // Lighting - yellow
        0xFB923CFFu, // VFX - orange
        0xEF4444FFu, // Memory - red
        0x14B8A6FFu, // Loading - teal
        0x64748BFFu, // Internal - slate
        0x8B5CF6FFu, // Editor - indigo
        0x22C55EFFu, // GPU - emerald
        0x0EA5E9FFu, // Network - sky
        0x84CC16FFu, // Input - lime
        0x94A3B8FFu, // Other - gray
    ];

    public string Name => s_names[Id];
    public uint ColorRgba => s_colors[Id];

    public static string NameOf(byte id) => id < MaxCategories ? s_names[id] : s_names[MaxCategories - 1];
    public static uint ColorOf(byte id) => id < MaxCategories ? s_colors[id] : s_colors[MaxCategories - 1];

    public bool Equals(ProfilerCategory other) => Id == other.Id;
    public override bool Equals(object? obj) => obj is ProfilerCategory other && Equals(other);
    public override int GetHashCode() => Id;
    public override string ToString() => Name;

    public static bool operator ==(ProfilerCategory a, ProfilerCategory b) => a.Id == b.Id;
    public static bool operator !=(ProfilerCategory a, ProfilerCategory b) => a.Id != b.Id;
}

/// <summary>Unit metadata for a registered profiler counter.</summary>
public enum ProfilerMarkerDataUnit : byte
{
    Undefined = 0,
    TimeNanoseconds = 1,
    Bytes = 2,
    Count = 3,
    Percent = 4,
    FrequencyHz = 5,
}

/// <summary>Static metadata for a registered profiler counter.</summary>
public readonly record struct ProfilerCounterDescriptor(
    int Id,
    string Name,
    ProfilerCategory Category,
    ProfilerMarkerDataUnit Unit,
    bool IsFloatingPoint);

/// <summary>One sampled counter reading captured by a <see cref="ProfilerRecorder"/>.</summary>
public readonly record struct ProfilerRecorderSample(long Value, long Count);

/// <summary>
/// Global fixed-capacity registry of low-overhead numeric profiler counters.
/// Counter writes are atomic, lock-free, and allocate zero bytes.
/// </summary>
public static class ProfilerCounters
{
    public const int MaxCounters = 256;

    private static readonly object s_registerLock = new();
    private static readonly Dictionary<string, int> s_nameToId = new(64, StringComparer.Ordinal);
    private static readonly ProfilerCounterDescriptor[] s_descriptors = new ProfilerCounterDescriptor[MaxCounters];
    private static int s_count;

    // Bit-cast double values share the same 64-bit atomic backing array as long counters.
    private static readonly long[] s_currentBits = new long[MaxCounters];
    private static readonly long[] s_completedBits = new long[MaxCounters];
    private static readonly long[] s_sampleCounts = new long[MaxCounters];
    private static readonly long[] s_completedSampleCounts = new long[MaxCounters];

    public static int Count => Volatile.Read(ref s_count);

    public static int Register(
        ProfilerCategory category,
        string name,
        ProfilerMarkerDataUnit unit,
        bool isFloatingPoint = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        lock (s_registerLock)
        {
            if (s_nameToId.TryGetValue(name, out int existing))
                return existing;
            if (s_count >= MaxCounters)
                return -1;
            int id = s_count;
            s_descriptors[id] = new ProfilerCounterDescriptor(id, name, category, unit, isFloatingPoint);
            s_nameToId[name] = id;
            Volatile.Write(ref s_count, id + 1);
            return id;
        }
    }

    public static int FindId(string name)
    {
        if (string.IsNullOrEmpty(name)) return -1;
        lock (s_registerLock)
        {
            return s_nameToId.TryGetValue(name, out int id) ? id : -1;
        }
    }

    public static bool TryGetDescriptor(int id, out ProfilerCounterDescriptor descriptor)
    {
        if ((uint)id < (uint)Volatile.Read(ref s_count))
        {
            descriptor = s_descriptors[id];
            return true;
        }
        descriptor = default;
        return false;
    }

    [HotPath]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SetLong(int id, long value)
    {
        if ((uint)id >= MaxCounters) return;
        Volatile.Write(ref s_currentBits[id], value);
        Interlocked.Increment(ref s_sampleCounts[id]);
    }

    [HotPath]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void AddLong(int id, long delta)
    {
        if ((uint)id >= MaxCounters) return;
        Interlocked.Add(ref s_currentBits[id], delta);
        Interlocked.Increment(ref s_sampleCounts[id]);
    }

    [HotPath]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SetDouble(int id, double value)
    {
        if ((uint)id >= MaxCounters) return;
        Volatile.Write(ref s_currentBits[id], BitConverter.DoubleToInt64Bits(value));
        Interlocked.Increment(ref s_sampleCounts[id]);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long GetCurrentLong(int id)
    {
        if ((uint)id >= MaxCounters) return 0;
        long bits = Volatile.Read(ref s_currentBits[id]);
        return s_descriptors[id].IsFloatingPoint
            ? (long)BitConverter.Int64BitsToDouble(bits)
            : bits;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double GetCurrentDouble(int id)
    {
        if ((uint)id >= MaxCounters) return 0.0;
        long bits = Volatile.Read(ref s_currentBits[id]);
        return s_descriptors[id].IsFloatingPoint
            ? BitConverter.Int64BitsToDouble(bits)
            : bits;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long GetCompletedLong(int id)
    {
        if ((uint)id >= MaxCounters) return 0;
        long bits = Volatile.Read(ref s_completedBits[id]);
        return s_descriptors[id].IsFloatingPoint
            ? (long)BitConverter.Int64BitsToDouble(bits)
            : bits;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double GetCompletedDouble(int id)
    {
        if ((uint)id >= MaxCounters) return 0.0;
        long bits = Volatile.Read(ref s_completedBits[id]);
        return s_descriptors[id].IsFloatingPoint
            ? BitConverter.Int64BitsToDouble(bits)
            : bits;
    }

    public static long GetCompletedSampleCount(int id)
    {
        if ((uint)id >= MaxCounters) return 0;
        return Volatile.Read(ref s_completedSampleCounts[id]);
    }

    /// <summary>Snapshot all registered counters into the completed-frame table (zero allocation).</summary>
    [HotPath]
    internal static void PublishFrame()
    {
        int n = Volatile.Read(ref s_count);
        for (int i = 0; i < n; i++)
        {
            Volatile.Write(ref s_completedBits[i], Volatile.Read(ref s_currentBits[i]));
            Volatile.Write(ref s_completedSampleCounts[i], Interlocked.Exchange(ref s_sampleCounts[i], 0));
        }
    }

    /// <summary>Copies the completed-frame raw bit values for all registered counters.</summary>
    public static int CopyCompletedRaw(long[] destination)
    {
        int n = Math.Min(Volatile.Read(ref s_count), destination.Length);
        for (int i = 0; i < n; i++)
            destination[i] = Volatile.Read(ref s_completedBits[i]);
        return n;
    }
}

/// <summary>
/// Stateful profiler counter value backed by a pre-registered slot in <see cref="ProfilerCounters"/>.
/// Reading and writing <see cref="Value"/> is allocation-free and thread-safe.
/// </summary>
public readonly struct ProfilerCounterValue<T> where T : unmanaged
{
    public readonly int Id;

    public ProfilerCounterValue(
        ProfilerCategory category,
        string name,
        ProfilerMarkerDataUnit unit = ProfilerMarkerDataUnit.Count)
    {
        bool isFloat = typeof(T) == typeof(float) || typeof(T) == typeof(double);
        Id = ProfilerCounters.Register(category, name, unit, isFloat);
    }

    public T Value
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => FromLongOrDouble(ProfilerCounters.GetCurrentLong(Id), ProfilerCounters.GetCurrentDouble(Id));

        [HotPath]
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set
        {
            if (typeof(T) == typeof(float) || typeof(T) == typeof(double))
                ProfilerCounters.SetDouble(Id, ToDouble(value));
            else
                ProfilerCounters.SetLong(Id, ToInt64(value));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static long ToInt64(T value)
    {
        if (typeof(T) == typeof(int)) return Unsafe.As<T, int>(ref value);
        if (typeof(T) == typeof(long)) return Unsafe.As<T, long>(ref value);
        if (typeof(T) == typeof(uint)) return Unsafe.As<T, uint>(ref value);
        if (typeof(T) == typeof(ulong)) return (long)Unsafe.As<T, ulong>(ref value);
        if (typeof(T) == typeof(short)) return Unsafe.As<T, short>(ref value);
        if (typeof(T) == typeof(ushort)) return Unsafe.As<T, ushort>(ref value);
        if (typeof(T) == typeof(byte)) return Unsafe.As<T, byte>(ref value);
        if (typeof(T) == typeof(sbyte)) return Unsafe.As<T, sbyte>(ref value);
        return (long)ToDouble(value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static double ToDouble(T value)
    {
        if (typeof(T) == typeof(float)) return Unsafe.As<T, float>(ref value);
        if (typeof(T) == typeof(double)) return Unsafe.As<T, double>(ref value);
        return ToInt64(value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static T FromLongOrDouble(long l, double d)
    {
        if (typeof(T) == typeof(int)) { int v = (int)l; return Unsafe.As<int, T>(ref v); }
        if (typeof(T) == typeof(long)) return Unsafe.As<long, T>(ref l);
        if (typeof(T) == typeof(uint)) { uint v = (uint)l; return Unsafe.As<uint, T>(ref v); }
        if (typeof(T) == typeof(ulong)) { ulong v = (ulong)l; return Unsafe.As<ulong, T>(ref v); }
        if (typeof(T) == typeof(float)) { float v = (float)d; return Unsafe.As<float, T>(ref v); }
        if (typeof(T) == typeof(double)) return Unsafe.As<double, T>(ref d);
        if (typeof(T) == typeof(short)) { short v = (short)l; return Unsafe.As<short, T>(ref v); }
        if (typeof(T) == typeof(ushort)) { ushort v = (ushort)l; return Unsafe.As<ushort, T>(ref v); }
        if (typeof(T) == typeof(byte)) { byte v = (byte)l; return Unsafe.As<byte, T>(ref v); }
        if (typeof(T) == typeof(sbyte)) { sbyte v = (sbyte)l; return Unsafe.As<sbyte, T>(ref v); }
        return default;
    }
}

/// <summary>
/// Per-sample profiler counter for reporting instantaneous measurements (such as per-frame
/// bytes uploaded, pass duration, or raycast count) without allocating.
/// </summary>
public readonly struct ProfilerCounter<T> where T : unmanaged
{
    public readonly int Id;

    public ProfilerCounter(
        ProfilerCategory category,
        string name,
        ProfilerMarkerDataUnit unit = ProfilerMarkerDataUnit.Count)
    {
        bool isFloat = typeof(T) == typeof(float) || typeof(T) == typeof(double);
        Id = ProfilerCounters.Register(category, name, unit, isFloat);
    }

    [HotPath]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Sample(T value)
    {
        if (typeof(T) == typeof(float) || typeof(T) == typeof(double))
            ProfilerCounters.SetDouble(Id, ProfilerCounterValue<T>.ToDouble(value));
        else
            ProfilerCounters.SetLong(Id, ProfilerCounterValue<T>.ToInt64(value));
    }
}

/// <summary>
/// Runtime reader for a registered counter or profiler marker. Captures a bounded ring of
/// samples across frames for scripts, benchmarks, and editor tooling.
/// </summary>
public struct ProfilerRecorder : IDisposable
{
    private int _counterId;
    private int _markerId;
    private bool _running;
    private ProfilerRecorderSample[]? _samples;
    private int _writeIndex;
    private int _count;
    private long _lastCapturedFrame;

    public bool Valid => _counterId >= 0 || _markerId >= 0;
    public bool IsRunning => _running && Valid;
    public int Capacity => _samples?.Length ?? 0;

    public static ProfilerRecorder StartNew(ProfilerCategory category, string statName, int capacity = 1)
    {
        _ = category;
        return StartNew(statName, capacity);
    }

    public static ProfilerRecorder StartNew(string statName, int capacity = 1)
    {
        int cap = Math.Max(1, capacity);
        int counterId = ProfilerCounters.FindId(statName);
        int markerId = counterId < 0 ? ProfilerFrames.FindId(statName) : -1;
        var recorder = new ProfilerRecorder
        {
            _counterId = counterId,
            _markerId = markerId,
            _running = counterId >= 0 || markerId >= 0,
            _samples = new ProfilerRecorderSample[cap],
            _lastCapturedFrame = -2,
        };
        if (recorder._running)
            recorder.SampleNow();
        return recorder;
    }

    public void Start()
    {
        if (Valid) _running = true;
    }

    public void Stop() => _running = false;

    public void Reset()
    {
        _writeIndex = 0;
        _count = 0;
        _lastCapturedFrame = -2;
    }

    /// <summary>Polls the underlying counter/marker for the latest completed frame.</summary>
    public void SampleNow()
    {
        if (!_running || _samples == null) return;
        long frameIdx = ProfilerFrames.CompletedFrameIndex;
        if (frameIdx == _lastCapturedFrame && _count > 0 && _markerId >= 0)
            return;

        long value = 0;
        long count = 1;
        if (_counterId >= 0)
        {
            value = ProfilerCounters.GetCurrentLong(_counterId);
            count = Math.Max(1, ProfilerCounters.GetCompletedSampleCount(_counterId));
        }
        else if (_markerId >= 0)
        {
            value = ProfilerFrames.GetCompletedMarkerNanoseconds(_markerId, out int calls);
            count = calls;
        }

        _samples[_writeIndex] = new ProfilerRecorderSample(value, count);
        _writeIndex = (_writeIndex + 1) % _samples.Length;
        if (_count < _samples.Length) _count++;
        _lastCapturedFrame = frameIdx;
    }

    public int Count => _count;

    public long CurrentValue
    {
        get
        {
            if (_counterId >= 0) return ProfilerCounters.GetCurrentLong(_counterId);
            if (_markerId >= 0) return ProfilerFrames.GetCompletedMarkerNanoseconds(_markerId, out _);
            return 0;
        }
    }

    public double CurrentValueAsDouble
    {
        get
        {
            if (_counterId >= 0) return ProfilerCounters.GetCurrentDouble(_counterId);
            if (_markerId >= 0) return ProfilerFrames.GetCompletedMarkerNanoseconds(_markerId, out _);
            return 0.0;
        }
    }

    public long LastValue
    {
        get
        {
            if (_count == 0 || _samples == null) return 0;
            int idx = (_writeIndex - 1 + _samples.Length) % _samples.Length;
            return _samples[idx].Value;
        }
    }

    public double LastValueAsDouble
    {
        get
        {
            if (_counterId >= 0) return ProfilerCounters.GetCompletedDouble(_counterId);
            return LastValue;
        }
    }

    public ProfilerRecorderSample GetSample(int index)
    {
        if (_samples == null || (uint)index >= (uint)_count)
            throw new ArgumentOutOfRangeException(nameof(index));
        int oldest = _count < _samples.Length ? 0 : _writeIndex;
        return _samples[(oldest + index) % _samples.Length];
    }

    public void Dispose()
    {
        _running = false;
        _counterId = -1;
        _markerId = -1;
        _samples = null;
        _count = 0;
    }
}
