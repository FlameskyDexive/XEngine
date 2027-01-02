// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine;

namespace XEngine.GAS;

/// <summary>Internal simulation contract implemented by registered AbilitySystemComponents.</summary>
public interface IGasTickable
{
    GasUpdateMode UpdateMode { get; }
    string DebugDisplayName { get; }
    void TickSimulation(float deltaTime);
}

/// <summary>
/// Central registry and deterministic simulation host for GAS components.
/// Supports engine-driven updates (each ASC ticks on its configured <see cref="GasUpdateMode"/>),
/// global pause/resume, manual headless stepping via <see cref="Tick(float)"/>, and optional debug
/// telemetry with zero overhead when no sink is attached.
/// </summary>
public sealed class GasWorld
{
    private static GasWorld? s_current;

    private readonly List<IGasTickable> _components = new(64);
    private readonly List<IGasTickable> _iterationBuffer = new(64);
    private readonly GasProjectileRunner _projectiles = new();
    private IGasClock _clock = EngineGasClock.Instance;
    private IGasDebugSink? _debugSink;
    private IGasTargetQueryProvider? _targetQueryProvider;
    private bool _isPaused;

    public static GasWorld Current => s_current ??= new GasWorld();

    public IGasClock Clock
    {
        get => _clock;
        set => _clock = value ?? EngineGasClock.Instance;
    }

    public IGasDebugSink? DebugSink
    {
        get => _debugSink;
        set => _debugSink = value;
    }

    /// <summary>Optional custom spatial broadphase query provider for collider-less actors.</summary>
    public IGasTargetQueryProvider? TargetQueryProvider
    {
        get => _targetQueryProvider;
        set => _targetQueryProvider = value;
    }

    /// <summary>Pooled scheduler for delayed, moving, and multi-pulse combat hitboxes/projectiles.</summary>
    public GasProjectileRunner Projectiles => _projectiles;

    public bool HasDebugSink => _debugSink != null;

    public bool IsPaused => _isPaused;

    public int RegisteredCount => _components.Count;

    public IReadOnlyList<IGasTickable> RegisteredComponents => _components;

    public void Pause() => _isPaused = true;

    public void Resume() => _isPaused = false;

    public bool Register(IGasTickable component)
    {
        if (component == null)
            return false;

        for (int i = 0; i < _components.Count; i++)
        {
            if (ReferenceEquals(_components[i], component))
                return false;
        }

        _components.Add(component);
        return true;
    }

    public bool Unregister(IGasTickable component)
    {
        if (component == null)
            return false;

        for (int i = 0; i < _components.Count; i++)
        {
            if (ReferenceEquals(_components[i], component))
            {
                _components.RemoveAt(i);
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Manually steps all registered components (or only those matching <paramref name="modeFilter"/>)
    /// by <paramref name="deltaTime"/>. When <see cref="Clock"/> is a <see cref="ManualGasClock"/>,
    /// advances the clock automatically before ticking.
    /// </summary>
    [HotPath]
    public void Tick(float deltaTime, GasUpdateMode? modeFilter = null)
    {
        if (_isPaused || deltaTime < 0f)
            return;

        if (_clock is ManualGasClock manualClock)
            manualClock.Advance(deltaTime);

        int count = _components.Count;
        if (count == 0)
            return;

        _iterationBuffer.Clear();
        for (int i = 0; i < count; i++)
            _iterationBuffer.Add(_components[i]);

        int iterCount = _iterationBuffer.Count;
        for (int i = 0; i < iterCount; i++)
        {
            IGasTickable item = _iterationBuffer[i];
            if (modeFilter.HasValue && item.UpdateMode != modeFilter.Value)
                continue;
            item.TickSimulation(deltaTime);
        }

        _iterationBuffer.Clear();
        _projectiles.Tick(deltaTime);
    }

    /// <summary>Emits a debug event only when a <see cref="DebugSink"/> is currently attached.</summary>
    public void EmitDebug(
        GasDebugEventKind kind,
        string ownerName,
        string sourceName,
        string subject,
        string detail)
    {
        IGasDebugSink? sink = _debugSink;
        if (sink == null)
            return;

        var evt = new GasDebugEvent(
            _clock.CurrentTime,
            _clock.FrameCount,
            kind,
            ownerName,
            sourceName,
            subject,
            detail);
        sink.OnEvent(in evt);
    }

    public void Clear()
    {
        _components.Clear();
        _iterationBuffer.Clear();
        _projectiles.Clear();
        _isPaused = false;
    }

    /// <summary>Resets global world state cleanly between automated tests.</summary>
    public static void ResetForTests(IGasClock? clock = null)
    {
        var world = Current;
        world.Clear();
        world._debugSink = null;
        world._targetQueryProvider = null;
        world._clock = clock ?? EngineGasClock.Instance;
    }
}
