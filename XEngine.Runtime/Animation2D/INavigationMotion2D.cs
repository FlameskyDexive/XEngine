// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>Actual movement reported by a 2D navigation component, independent of the navigation package.</summary>
public interface INavigationMotion2D
{
    Float3 Velocity { get; }
    /// <summary>Final nonzero movement segment, retained on arrival even if Velocity has already reset.</summary>
    Float3 LastMoveVelocity => Velocity;
    /// <summary>False when a sibling controller has received newer manual movement.</summary>
    bool OwnsMotion(CharacterController2D controller) => true;
    bool IsBlocked { get; }
    bool IsStopped { get; }
}
