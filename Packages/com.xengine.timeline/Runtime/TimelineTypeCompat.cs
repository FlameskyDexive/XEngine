// This file is part of the XEngine Game Engine (com.xengine.timeline package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Runtime.CompilerServices;

using XEngine.Runtime;

namespace XEngine.Timeline;

/// <summary>
/// Echo <c>$type</c> aliases for the timeline track types renamed alongside the Camera Rig
/// package (node IP-C1). Timeline assets serialized before the rename carry
/// <c>XEngine.Timeline.CinemachineShotTrack</c> / <c>...CinemachineShotClip</c>; those names
/// resolve to <see cref="CameraRigShotTrack"/> / <see cref="CameraRigShotClip"/> here. Both the
/// assembly-qualified and bare-full-name forms are registered; names only, so a collectible
/// package load context is not pinned in the core registry.
/// </summary>
internal static class TimelineTypeCompat
{
    /// <summary>The timeline assembly name is unchanged by this rename, so the legacy and the
    /// current assembly qualifier are the same — only the type names moved.</summary>
    [ModuleInitializer]
    [OnAssemblyLoad(Order = -1000)]
    internal static void RegisterLegacyAliases()
    {
        Alias("XEngine.Timeline.CinemachineShotTrack", typeof(CameraRigShotTrack));
        Alias("XEngine.Timeline.CinemachineShotClip", typeof(CameraRigShotClip));
    }

    /// <summary>Registers both Echo forms of <paramref name="legacyFullName"/> for one current type.</summary>
    private static void Alias(string legacyFullName, Type current)
    {
        string assembly = current.Assembly.GetName().Name ?? string.Empty;
        string target = current.FullName ?? current.Name;
        RuntimeTypeRegistry.RegisterAlias(legacyFullName + ", " + assembly, target + ", " + assembly);
        RuntimeTypeRegistry.RegisterAlias(legacyFullName, target);
    }
}
