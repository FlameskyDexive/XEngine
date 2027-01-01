// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Runtime;

namespace XEngine.GAS;

/// <summary>
/// Time source abstraction for GAS simulation. Defaults to <see cref="EngineGasClock"/> backed by
/// <see cref="Time"/>; tests and deterministic replays can inject <see cref="ManualGasClock"/>.
/// </summary>
public interface IGasClock
{
    /// <summary>Total elapsed simulation time in seconds.</summary>
    float CurrentTime { get; }

    /// <summary>Current frame delta in seconds.</summary>
    float DeltaTime { get; }

    /// <summary>Current fixed-step delta in seconds.</summary>
    float FixedDeltaTime { get; }

    /// <summary>Current monotonic simulation frame number.</summary>
    long FrameCount { get; }
}

/// <summary>Default clock wired directly to <see cref="XEngine.Runtime.Time"/>.</summary>
public sealed class EngineGasClock : IGasClock
{
    public static readonly EngineGasClock Instance = new();

    public float CurrentTime => Time.TimeSinceStartup;
    public float DeltaTime => Time.DeltaTime;
    public float FixedDeltaTime => Time.FixedDeltaTime;
    public long FrameCount => Time.FrameCount;
}

/// <summary>Deterministic manual clock for unit tests, headless simulation, and replay verification.</summary>
public sealed class ManualGasClock : IGasClock
{
    private float _currentTime;
    private float _deltaTime;
    private float _fixedDeltaTime;
    private long _frameCount;

    public ManualGasClock(float startTime = 0f, float fixedDeltaTime = 1f / 60f)
    {
        _currentTime = startTime;
        _fixedDeltaTime = fixedDeltaTime;
    }

    public float CurrentTime => _currentTime;
    public float DeltaTime => _deltaTime;
    public float FixedDeltaTime => _fixedDeltaTime;
    public long FrameCount => _frameCount;

    public void Advance(float deltaTime)
    {
        if (deltaTime < 0f)
            deltaTime = 0f;
        _deltaTime = deltaTime;
        _currentTime += deltaTime;
        _frameCount++;
    }

    public void Reset(float startTime = 0f)
    {
        _currentTime = startTime;
        _deltaTime = 0f;
        _frameCount = 0;
    }
}
