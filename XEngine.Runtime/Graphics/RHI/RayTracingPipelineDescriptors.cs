// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Runtime.RHI.Shaders;

namespace XEngine.Runtime.RHI;

/// <summary>Hit group definition binding ClosestHit (and optional AnyHit / Intersection) exports for a native ray tracing pipeline.</summary>
public readonly struct RayTracingHitGroupDesc
{
    public string Name { get; }
    public string ClosestHitExport { get; }
    public string? AnyHitExport { get; }
    public string? IntersectionExport { get; }

    public RayTracingHitGroupDesc(
        string name,
        string closestHitExport,
        string? anyHitExport = null,
        string? intersectionExport = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(closestHitExport);
        Name = name;
        ClosestHitExport = closestHitExport;
        AnyHitExport = string.IsNullOrWhiteSpace(anyHitExport) ? null : anyHitExport;
        IntersectionExport = string.IsNullOrWhiteSpace(intersectionExport) ? null : intersectionExport;
    }
}

/// <summary>Request to compile a multi-stage HLSL/Slang ray tracing shader library into DXIL (<c>lib_6_5</c>) or SPIR-V (<c>SPV_KHR_ray_tracing</c>).</summary>
public sealed class RayTracingLibraryCompileRequest
{
    public required GraphicsBackend TargetBackend { get; init; }
    public required string Source { get; init; }
    public string Name { get; init; } = "RayTracingLibrary";
    public required string RayGenEntryPoint { get; init; }
    public required string[] MissEntryPoints { get; init; }
    public required RayTracingHitGroupDesc[] HitGroups { get; init; }
    public uint MaxPayloadSizeBytes { get; init; } = 64;
    public uint MaxAttributeSizeBytes { get; init; } = 16;
    public uint MaxRecursionDepth { get; init; } = 4;
    public IReadOnlyDictionary<string, bool>? Keywords { get; init; }
    public IReadOnlyList<string>? ExtraDefines { get; init; }
}

/// <summary>Compiled multi-stage ray tracing library bytecode, reflection layout, and SBT entry-point manifest.</summary>
public sealed class RayTracingLibraryCompileResult
{
    public bool Success { get; init; }
    public string? ErrorMessage { get; init; }
    public ShaderBytecodeFormat Format { get; init; }
    public byte[] LibraryBytecode { get; init; } = Array.Empty<byte>();
    public ShaderBindingLayout BindingLayout { get; init; } = new();
    public string RayGenEntryPoint { get; init; } = string.Empty;
    public string[] MissEntryPoints { get; init; } = Array.Empty<string>();
    public RayTracingHitGroupDesc[] HitGroups { get; init; } = Array.Empty<RayTracingHitGroupDesc>();
    public uint MaxPayloadSizeBytes { get; init; }
    public uint MaxAttributeSizeBytes { get; init; }
    public uint MaxRecursionDepth { get; init; }

    public static RayTracingLibraryCompileResult Fail(string message) => new()
    {
        Success = false,
        ErrorMessage = message,
    };
}

/// <summary>Descriptor passed to <see cref="GraphicsRayTracingPipeline"/> to construct a native hardware RT pipeline state object and SBT.</summary>
public sealed class RayTracingPipelineDesc
{
    public string Name { get; init; } = "RayTracingPipeline";
    public required ShaderBytecodeFormat Format { get; init; }
    public required byte[] LibraryBytecode { get; init; }
    public required ShaderBindingLayout BindingLayout { get; init; }
    public required string RayGenEntryPoint { get; init; }
    public required string[] MissEntryPoints { get; init; }
    public required RayTracingHitGroupDesc[] HitGroups { get; init; }
    public uint MaxPayloadSizeBytes { get; init; } = 64;
    public uint MaxAttributeSizeBytes { get; init; } = 16;
    public uint MaxRecursionDepth { get; init; } = 4;

    public static RayTracingPipelineDesc FromCompileResult(string name, RayTracingLibraryCompileResult compiled)
    {
        ArgumentNullException.ThrowIfNull(compiled);
        if (!compiled.Success)
            throw new InvalidOperationException($"Cannot build RayTracingPipelineDesc from failed compilation: {compiled.ErrorMessage}");

        return new RayTracingPipelineDesc
        {
            Name = name,
            Format = compiled.Format,
            LibraryBytecode = compiled.LibraryBytecode,
            BindingLayout = compiled.BindingLayout,
            RayGenEntryPoint = compiled.RayGenEntryPoint,
            MissEntryPoints = compiled.MissEntryPoints,
            HitGroups = compiled.HitGroups,
            MaxPayloadSizeBytes = compiled.MaxPayloadSizeBytes,
            MaxAttributeSizeBytes = compiled.MaxAttributeSizeBytes,
            MaxRecursionDepth = compiled.MaxRecursionDepth,
        };
    }
}
