// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace XEngine.Runtime.Capture;

// Preserve the original manifest's capitalized dimensions and frame rate.
internal sealed record CaptureManifest(
    [property: JsonPropertyName("Width")] int Width,
    [property: JsonPropertyName("Height")] int Height,
    [property: JsonPropertyName("Fps")] int Fps,
    int RequestedFrames,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int WarmupFrames,
    int CapturedFrames,
    IReadOnlyList<string> FrameHashes,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool RawRgbaStream,
    string? InputScript,
    string? InputScriptHash,
    int? Seed,
    float FixedDeltaSeconds,
    string? EngineVersion);

internal sealed record CaptureTelemetry(
    int Frames,
    float FixedDeltaSeconds,
    double CpuFrameTimeP95Ms,
    long ManagedMemoryBytes,
    long ProcessPrivateMemoryBytes,
    string Backend,
    float GpuFrameTimeMs,
    int DrawCalls,
    long Triangles,
    int Width,
    int Height);

internal sealed record HeadlessTelemetry(
    long Frames,
    float FixedDeltaSeconds,
    string? InputScript,
    string? InputScriptHash,
    int? Seed,
    double CpuFrameTimeP95Ms,
    long ManagedMemoryBytes,
    long ProcessPrivateMemoryBytes,
    string Backend,
    float GpuFrameTimeMs,
    int DrawCalls,
    long Triangles,
    string? EngineVersion);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true,
    GenerationMode = JsonSourceGenerationMode.Serialization)]
[JsonSerializable(typeof(CaptureManifest))]
[JsonSerializable(typeof(CaptureTelemetry))]
[JsonSerializable(typeof(HeadlessTelemetry))]
internal partial class CaptureJsonContext : JsonSerializerContext { }
