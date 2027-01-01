// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Collections.Generic;
using XEngine.Vector;

namespace XEngine.GAS;

/// <summary>
/// Optional spatial broadphase query provider registered on <see cref="GasWorld.TargetQueryProvider"/>.
/// Allows collider-less actors (e.g. spatial-hash enemy crowds or training sandboxes) to be queried
/// deterministically by all <see cref="TargetCatcherBase"/> implementations in O(1)/O(k) without
/// allocating or requiring 3D physics colliders.
/// </summary>
public interface IGasTargetQueryProvider
{
    /// <summary>Appends living candidate ASCs whose bounding circle overlaps <c>(center, radius)</c>.</summary>
    void QueryInRadius(
        Float3 center,
        float radius,
        IAbilitySystemComponent owner,
        List<IAbilitySystemComponent> candidates);

    /// <summary>Returns the planar collision/shove radius of <paramref name="actor"/> (0 if point actor).</summary>
    float GetActorRadius(IAbilitySystemComponent actor);

    /// <summary>Returns the authoritative world position of <paramref name="actor"/>.</summary>
    Float3 GetActorPosition(IAbilitySystemComponent actor);
}
