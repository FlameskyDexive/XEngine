// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Editor.Projects.Settings;

namespace XEngine.Editor.Build.PlatformCache;

/// <summary>
/// Configuration for multi-platform pre-import caching. Stored on
/// <see cref="BuildSettings.PlatformCache"/> so teams can share which build profiles stay warm;
/// never exported into player builds.
/// </summary>
public sealed class PlatformCacheSettings
{
    /// <summary>BuildProfile asset GUIDs checked for pre-caching.</summary>
    public List<Guid> CachedProfileGuids = [];

    /// <summary>Optional target platforms checked when no specific profile is used.</summary>
    public List<BuildTarget> CachedTargets = [];

    /// <summary>Automatically refresh checked platform caches in the background after imports.</summary>
    public bool AutoUpdateOnImport = true;

    /// <summary>Pre-compile collected shader variants for checked targets during pre-caching.</summary>
    public bool PrecacheShaders = true;

    /// <summary>Max parallel worker count for CPU/encoder tasks (0 = auto).</summary>
    public int MaxParallelism = 0;

    /// <summary>Soft disk budget in MiB for platform cache blobs (0 = unlimited).</summary>
    public int MaxCacheSizeMB = 0;

    public bool IsProfileCached(Guid profileGuid)
        => profileGuid != Guid.Empty && CachedProfileGuids.Contains(profileGuid);

    public bool SetProfileCached(Guid profileGuid, bool enabled)
    {
        if (profileGuid == Guid.Empty) return false;

        int index = CachedProfileGuids.IndexOf(profileGuid);
        if (enabled)
        {
            if (index >= 0) return false;
            CachedProfileGuids.Add(profileGuid);
            return true;
        }

        if (index < 0) return false;
        CachedProfileGuids.RemoveAt(index);
        return true;
    }

    public bool IsTargetCached(BuildTarget target)
        => CachedTargets.Contains(target);

    public bool SetTargetCached(BuildTarget target, bool enabled)
    {
        int index = CachedTargets.IndexOf(target);
        if (enabled)
        {
            if (index >= 0) return false;
            CachedTargets.Add(target);
            return true;
        }

        if (index < 0) return false;
        CachedTargets.RemoveAt(index);
        return true;
    }
}
