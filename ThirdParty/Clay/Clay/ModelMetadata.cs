// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Text.Json;

namespace XEngine.Clay;

/// <summary>How the source-unit conversion was obtained, independently of whether conversion was enabled.</summary>
public enum SourceUnitOrigin
{
    /// <summary>The format reader did not supply source-unit information.</summary>
    Unknown = 0,
    /// <summary>Explicitly authored by the source file.</summary>
    Declared = 1,
    /// <summary>Specified by the format rather than an individual file.</summary>
    FormatDefined = 2,
    /// <summary>No source unit exists in the format; the importer assumes one metre.</summary>
    Assumed = 3,
    /// <summary>A file-specific declaration was absent; the importer used its own default.</summary>
    Defaulted = 4,
    /// <summary>The supplied conversion cannot be expressed as a finite, positive float.</summary>
    Invalid = 5,
}

/// <summary>
/// File-level metadata captured from the source: format identification, generator strings,
/// copyright, and any unmodeled root extensions (e.g. VRM JSON).
/// </summary>
public sealed class ModelMetadata
{
    /// <summary>Metres per source unit, or null when not known or not a finite positive value.</summary>
    public float? SourceUnitToMeters { get; init; }

    /// <summary>How <see cref="SourceUnitToMeters"/> was determined.</summary>
    public SourceUnitOrigin SourceUnitOrigin { get; init; }

    /// <summary>Short format token, e.g. <c>"gltf"</c>, <c>"glb"</c>, <c>"obj"</c>, <c>"fbx"</c>, <c>"vrm"</c>.</summary>
    public required string Format { get; init; }

    /// <summary>Format version string when available, e.g. <c>"2.0"</c> for glTF, <c>"7400"</c> for FBX.</summary>
    public string? FormatVersion { get; init; }

    /// <summary>Tool that produced the file (glTF <c>asset.generator</c>, FBX <c>FBXHeaderExtension.Creator</c>, etc.).</summary>
    public string? Generator { get; init; }

    /// <summary>Copyright string declared by the source, if any.</summary>
    public string? Copyright { get; init; }

    /// <summary>
    /// Unmodeled root-level extension data. For glTF this is the contents of <c>extensions</c> on the
    /// top-level asset (e.g. <c>VRMC_vrm</c>, <c>VRMC_springBone</c>).
    /// </summary>
    public IReadOnlyDictionary<string, JsonElement> RawExtensions { get; init; } =
        new Dictionary<string, JsonElement>();

    /// <summary>Other free-form metadata (FBX user properties at scene level, glTF <c>asset.extras</c>, ...).</summary>
    public IReadOnlyDictionary<string, object?> Extras { get; init; } =
        new Dictionary<string, object?>();
}
