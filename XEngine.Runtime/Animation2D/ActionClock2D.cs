// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

namespace XEngine.Runtime;

/// <summary>Owner-scoped time multiplier. Hit stop never modifies scene time or another owner's clock.</summary>
[ExecutionOrder(-500), AddComponentMenu("2D/Action Clock")]
public sealed class ActionClock2D : MonoBehaviour
{
    /// <summary>Multiplier outside hit stop. Zero holds the current pose.</summary>
    public float Speed = 1;
    /// <summary>Unscaled seconds still frozen.</summary>
    public float Remaining { get; private set; }
    /// <summary>Pause controlled by the bound actor simulation, independent of visual freezes.</summary>
    public bool SimulationPaused { get; set; }
    /// <summary>Resolve an optional clock. Unbound and disabled clocks do not affect playback.</summary>
    public static float Rate(ActionClock2D? clock) =>
        clock is { IsDisposed: false, Enabled: true } && clock.GameObject.EnabledInHierarchy
            ? clock.SimulationPaused || clock.Remaining > 0 || !float.IsFinite(clock.Speed) ? 0 : MathF.Max(0, clock.Speed) : 1;
    /// <summary>Overlapping requests hold the longest remaining pause.</summary>
    public void Freeze(float seconds)
    {
        if (float.IsFinite(seconds)) Remaining = MathF.Max(Remaining, seconds);
    }
    /// <summary>Release a pause without changing playback speed.</summary>
    public void Resume() => Remaining = 0;
    public override void OnDisable() { SimulationPaused = false; Resume(); }
    public override void Update() => Remaining = MathF.Max(0, Remaining - Time.UnscaledDeltaTime);
}
