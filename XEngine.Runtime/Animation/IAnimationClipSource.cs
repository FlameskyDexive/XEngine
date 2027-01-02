// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Runtime;

namespace XEngine.Animation;

/// <summary>Exposes an actor's clips to animation tools without requiring the owning package.</summary>
public interface IAnimationClipSource
{
    ReadOnlySpan<AssetRef<AnimationClip>> GetAnimationClips();
    void AddAnimationClip(AnimationClip clip);
}
