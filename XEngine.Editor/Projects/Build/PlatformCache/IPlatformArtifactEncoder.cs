// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Editor.Projects;

namespace XEngine.Editor.Build.PlatformCache;

public enum PlatformEncodeOutcome : byte
{
    PassThroughBase = 0,
    EncodedBlob = 1,
    MissingTool = 2,
    Failed = 3,
}

public readonly record struct PlatformEncodeResult(
    PlatformEncodeOutcome Outcome,
    byte[]? Payload = null,
    string? Diagnostic = null);

public readonly record struct PlatformEncodeContext(
    Project Project,
    AssetEntry Entry,
    string SourceCachePath,
    byte[] SourcePayload,
    PlatformCacheTargetSpec Target);

/// <summary>
/// Produces platform-specific derived payloads from the platform-agnostic base cache
/// (<c>Library/cache/{guid}.asset</c>). Implementations must be thread-safe.
/// </summary>
public interface IPlatformArtifactEncoder
{
    PlatformAssetKind AssetKind { get; }

    bool CanHandle(AssetEntry entry);

    string GetEncoderIdentity(PlatformCacheTargetSpec target);

    PlatformEncodeResult Encode(in PlatformEncodeContext context);
}
