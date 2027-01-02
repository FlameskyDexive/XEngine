// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>Shared tuning. Instance-bound emitters, lights, audio sources and camera rigs stay on the actor.</summary>
[CreateAssetMenu("2D/Hit Feedback")]
public sealed class HitFeedbackProfile2D : ScriptableObject
{
    /// <summary>Impact flash tint.</summary>
    public Color Tint = new(3,3,3,1);
    /// <summary>Unscaled flash seconds.</summary>
    public float FlashSeconds = .075f;
    /// <summary>Override incoming hit stop in seconds. Negative inherits the attack.</summary>
    public float FreezeSeconds = -1;
    /// <summary>Scale the attacking weapon's impulse.</summary>
    public float KnockbackScale = 1;
    /// <summary>Impact particle count.</summary>
    public int Burst = 10;
    /// <summary>Amplitude relative to the bound impulse source.</summary>
    public float ShakeScale = 1;
    /// <summary>Play the receiver's assigned impact sound.</summary>
    public bool Sound = true;
}
