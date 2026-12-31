// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

namespace XEngine.Runtime;

/// <summary>
/// Coarse memory pressure tier reported by the operating system or runtime memory monitor,
/// aligned with modern Unity <c>ApplicationMemoryUsage</c> semantics.
/// </summary>
public enum ApplicationMemoryUsage
{
    /// <summary>Memory usage level could not be determined on this platform.</summary>
    Unknown = 0,
    /// <summary>Ample memory available.</summary>
    Low = 1,
    /// <summary>Moderate memory consumption; normal operation.</summary>
    Medium = 2,
    /// <summary>Elevated memory pressure; consider trimming non-essential caches.</summary>
    High = 3,
    /// <summary>Critical memory pressure; release caches immediately to avoid OS termination.</summary>
    Critical = 4,
}

/// <summary>
/// Event payload for <see cref="Application.MemoryUsageChanged"/>.
/// </summary>
public readonly struct ApplicationMemoryUsageChange
{
    /// <summary>New coarse memory usage tier.</summary>
    public ApplicationMemoryUsage MemoryUsage { get; }

    /// <summary>Creates a memory usage transition payload.</summary>
    public ApplicationMemoryUsageChange(ApplicationMemoryUsage memoryUsage)
        => MemoryUsage = memoryUsage;
}
