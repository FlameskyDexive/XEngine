// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

namespace XEngine.GAS;

/// <summary>Selects which simulation channel drives an AbilitySystemComponent.</summary>
public enum GasUpdateMode : byte
{
    /// <summary>Ticked each frame in <c>MonoBehaviour.Update</c> with scaled <c>Time.DeltaTime</c>.</summary>
    Update = 0,

    /// <summary>Ticked in <c>MonoBehaviour.FixedUpdate</c> with <c>Time.FixedDeltaTime</c>.</summary>
    FixedUpdate = 1,

    /// <summary>Only ticked when <see cref="GasWorld.Tick(float)"/> or <c>Tick(float)</c> is called manually.</summary>
    Manual = 2,
}
