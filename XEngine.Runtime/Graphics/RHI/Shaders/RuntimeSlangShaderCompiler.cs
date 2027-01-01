// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

using XEngine.Slang;

using SlangShaderStage = XEngine.Slang.ShaderStage;

namespace XEngine.Runtime.RHI.Shaders;

/// <summary>
/// In-process Slang adapter for Slang-compatible HLSL to SPIR-V, DXIL, WGSL, MetalLib, or GLSL ES.
/// </summary>
public sealed class RuntimeSlangShaderCompiler : IShaderCompiler
{
    internal const string MatrixLayout = "column-major";
    internal static readonly string[] GlslEsProfileCandidates =
    [
        "glsl_es_300",
        "glsl_300",
        "glsl_320",
        "glsl_330",
        "glsl_450",
    ];
    private const string VertexSourcePath = "xengine_vertex.slang";
    private const string FragmentSourcePath = "xengine_fragment.slang";
    private const string ComputeSourcePath = "xengine_compute.slang";
    private const int TargetIndex = 0;
    private const int MaximumCompilesPerSession = 512;
    private static readonly object s_compileLock = new();
    private static Session? s_logicalSession;
    private static Session? s_logicalRayQuerySession;
    private static Session? s_dxilRtLibSession;
    private static Session? s_spirvRtLibSession;
    private static Session? s_dxbcSession;
    private static Session? s_physicalSession;
    private static Session? s_wgslSession;
    private static readonly Session?[] s_metalSessions = new Session?[3];
    private static readonly string?[] s_metalCompilerPaths = new string?[3];
    private static readonly string?[] s_metallibLinkerPaths = new string?[3];
    private static readonly string?[] s_iosMetalSdkPaths = new string?[2];
    private static Session? s_glslSession;
    private static string? s_glslEsProfile;
    private static int s_sessionCompileCount;

    internal static string CompilerIdentity => $"Slang {GlobalSession.GetBuildTagString()}; XEngine adapter 11";

    internal static string GetTargetProfile(GraphicsBackend backend)
        => GetTargetProfile(backend, requiresRayQuery: false);

    internal static string GetTargetProfile(GraphicsBackend backend, bool requiresRayQuery) => backend switch
    {
        GraphicsBackend.Vulkan => "spirv_1_5",
        GraphicsBackend.Direct3D12 => requiresRayQuery ? "sm_6_5" : "sm_6_0",
        GraphicsBackend.Direct3D11 => "sm_5_0",
        GraphicsBackend.WebGPU => "wgsl_1_0",
        GraphicsBackend.Metal => "metal",
        GraphicsBackend.WebGL2 => ResolveGlslEsProfile(),
        _ => throw new ArgumentOutOfRangeException(nameof(backend), backend, "Slang profiles require a modern backend."),
    };

    private static bool ContainsRayQuerySyntax(string? source) =>
        !string.IsNullOrEmpty(source)
        && (source.Contains("RayQuery", StringComparison.Ordinal)
            || source.Contains("RaytracingAccelerationStructure", StringComparison.Ordinal));

    private static bool HasKeywordOrDefine(ShaderCompileRequest request, string name)
    {
        if (request.Keywords != null && request.Keywords.TryGetValue(name, out bool enabled) && enabled)
            return true;
        if (request.ExtraDefines != null)
        {
            for (int i = 0; i < request.ExtraDefines.Count; i++)
            {
                string def = request.ExtraDefines[i];
                if (string.Equals(def, name, StringComparison.Ordinal)
                    || (def.StartsWith(name, StringComparison.Ordinal) && def.Length > name.Length && def[name.Length] == '='))
                    return true;
            }
        }
        return false;
    }

    internal static bool RequiresRayQuery(ShaderCompileRequest request)
    {
        if (request.RequiresRayQuery || HasKeywordOrDefine(request, "XENGINE_RT_HARDWARE"))
            return true;
        if (HasKeywordOrDefine(request, "XENGINE_RT_COMPUTE"))
            return false;
        return ContainsRayQuerySyntax(request.ComputeSource)
            || ContainsRayQuerySyntax(request.FragmentSource)
            || ContainsRayQuerySyntax(request.VertexSource);
    }

    /// <summary>
    /// Returns the artifact identity for a backend and platform environment. Metal's Slang
    /// language profile remains <c>metal</c>; these artifact names additionally partition its
    /// platform-specific compiler output and runtime catalog tier.
    /// </summary>
    internal static string GetArtifactTargetProfile(
        GraphicsBackend backend,
        ShaderTargetEnvironment targetEnvironment)
    {
        if (backend != GraphicsBackend.Metal)
        {
            if (targetEnvironment != ShaderTargetEnvironment.Default)
            {
                throw new ArgumentException(
                    $"Target environment {targetEnvironment} is only supported for Metal shaders.",
                    nameof(targetEnvironment));
            }
            return GetTargetProfile(backend);
        }

        return targetEnvironment switch
        {
            ShaderTargetEnvironment.Default or ShaderTargetEnvironment.MacOS => "metal",
            ShaderTargetEnvironment.IOS => "metal-ios",
            ShaderTargetEnvironment.IOSSimulator => "metal-ios-simulator",
            _ => throw new ArgumentOutOfRangeException(
                nameof(targetEnvironment), targetEnvironment, "Unknown Metal shader target environment."),
        };
    }

    /// <summary>Reads the platform environment encoded in an artifact's target profile.</summary>
    internal static ShaderTargetEnvironment GetArtifactTargetEnvironment(
        GraphicsBackend backend,
        string targetProfile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetProfile);
        if (backend != GraphicsBackend.Metal)
            return ShaderTargetEnvironment.Default;

        return targetProfile switch
        {
            "metal" => ShaderTargetEnvironment.Default,
            "metal-ios" => ShaderTargetEnvironment.IOS,
            "metal-ios-simulator" => ShaderTargetEnvironment.IOSSimulator,
            _ => throw new InvalidDataException(
                $"Metal artifact has an unknown platform target profile '{targetProfile}'."),
        };
    }

    public ShaderCompileResult Compile(ShaderCompileRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.Language != ShaderLanguage.Hlsl)
            return ShaderCompileResult.Fail($"RuntimeSlangShaderCompiler only accepts HLSL source (got {request.Language}).");

        try
        {
            _ = GetArtifactTargetProfile(request.TargetBackend, request.TargetEnvironment);
        }
        catch (ArgumentException ex)
        {
            return ShaderCompileResult.Fail(ex.Message);
        }

        if (request.TargetBackend is not GraphicsBackend.Vulkan
            and not GraphicsBackend.Direct3D12
            and not GraphicsBackend.Direct3D11
            and not GraphicsBackend.WebGPU
            and not GraphicsBackend.Metal
            and not GraphicsBackend.WebGL2)
            return ShaderCompileResult.Fail($"Slang bytecode output is not supported for {request.TargetBackend}.");

        bool hasCompute = !string.IsNullOrWhiteSpace(request.ComputeSource);
        bool hasVertex = !string.IsNullOrWhiteSpace(request.VertexSource);
        bool hasFragment = !string.IsNullOrWhiteSpace(request.FragmentSource);
        bool hasGraphics = hasVertex && hasFragment;
        if (hasVertex != hasFragment)
            return ShaderCompileResult.Fail("Graphics compilation requires both vertex and fragment sources.");
        if (!hasGraphics && !hasCompute)
            return ShaderCompileResult.Fail("Vertex source is null or empty.");
        if (hasCompute && request.TargetBackend == GraphicsBackend.WebGL2)
        {
            if (!hasGraphics)
                return ShaderCompileResult.Fail("Slang compute-stage compilation is not supported for WebGL2.");
            hasCompute = false;
        }
        if (!string.IsNullOrWhiteSpace(request.GeometrySource))
            return ShaderCompileResult.Fail("Slang geometry-stage compilation is not enabled in the SM2 adapter.");

        lock (s_compileLock)
            return CompileLocked(request, hasGraphics, hasCompute);
    }

    /// <summary>
    /// RT-7: Compiles a multi-entry HLSL/Slang ray-tracing shader library (<c>[shader("raygeneration")]</c>,
    /// <c>[shader("miss")]</c>, <c>[shader("closesthit")]</c>, optional <c>[shader("anyhit")]</c> /
    /// <c>[shader("intersection")]</c>) into DXIL (<c>lib_6_5</c>) for D3D12 DXR or unified SPIR-V
    /// (<c>SPV_KHR_ray_tracing</c>) for Vulkan <c>VK_KHR_ray_tracing_pipeline</c>, returning full reflected
    /// <see cref="ShaderBindingLayout"/> across <see cref="ShaderStageMask.AllRayTracing"/>.
    /// </summary>
    public static RayTracingLibraryCompileResult CompileRayTracingLibrary(RayTracingLibraryCompileRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Source))
            return RayTracingLibraryCompileResult.Fail("Ray tracing library source is empty.");
        if (string.IsNullOrWhiteSpace(request.RayGenEntryPoint))
            return RayTracingLibraryCompileResult.Fail("RayGenEntryPoint is required.");
        if (request.TargetBackend is not GraphicsBackend.Direct3D12 and not GraphicsBackend.Vulkan)
            return RayTracingLibraryCompileResult.Fail($"Native ray tracing pipeline libraries are supported on Direct3D12 and Vulkan (got {request.TargetBackend}).");

        lock (s_compileLock)
        {
            string step = "init";
            try
            {
                s_sessionCompileCount++;
                int compileId = s_sessionCompileCount;
                Session dxilSession = s_dxilRtLibSession ??= CreateRayTracingLibrarySession(GraphicsBackend.Direct3D12);
                string preamble = CreatePreprocessorPreamble(request.Keywords, request.ExtraDefines);
                string fullSource = preamble.Length == 0 ? request.Source : string.Concat(preamble, request.Source);
                string safeName = string.IsNullOrWhiteSpace(request.Name) ? "rt_library" : request.Name;

                // Collect unique entry points in deterministic order: RayGen -> Misses -> HitGroup shaders.
                var entries = new List<(string Name, SlangShaderStage Stage)>();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                void AddUnique(string epName, SlangShaderStage stage)
                {
                    if (!string.IsNullOrWhiteSpace(epName) && seen.Add(epName))
                        entries.Add((epName, stage));
                }

                AddUnique(request.RayGenEntryPoint, SlangShaderStage.RayGeneration);
                if (request.MissEntryPoints != null)
                {
                    for (int i = 0; i < request.MissEntryPoints.Length; i++)
                        AddUnique(request.MissEntryPoints[i], SlangShaderStage.Miss);
                }
                if (request.HitGroups != null)
                {
                    for (int i = 0; i < request.HitGroups.Length; i++)
                    {
                        var hg = request.HitGroups[i];
                        AddUnique(hg.ClosestHitExport, SlangShaderStage.ClosestHit);
                        if (!string.IsNullOrWhiteSpace(hg.AnyHitExport))
                            AddUnique(hg.AnyHitExport!, SlangShaderStage.AnyHit);
                        if (!string.IsNullOrWhiteSpace(hg.IntersectionExport))
                            AddUnique(hg.IntersectionExport!, SlangShaderStage.Intersection);
                    }
                }

                // Step 1: Logical reflection + (on D3D12) whole-program DXIL lib_6_5 emission.
                step = "load-logical";
                using Module logicalModule = dxilSession.LoadModuleFromSourceString(
                    $"xengine_rt_{compileId}_logical",
                    $"logical/xengine_rt_{compileId}/{safeName}.slang",
                    fullSource,
                    out DiagnosticInfo loadDiag);
                var logicalComponents = new List<ComponentType>(1 + entries.Count) { logicalModule };
                var logicalEntryDisposables = new List<EntryPoint>(entries.Count);
                try
                {
                    step = "find-logical-entries";
                    for (int i = 0; i < entries.Count; i++)
                    {
                        EntryPoint ep = logicalModule.FindAndCheckEntryPoint(entries[i].Name, entries[i].Stage, out _);
                        logicalEntryDisposables.Add(ep);
                        logicalComponents.Add(ep);
                    }

                    step = "compose-logical";
                    using ComponentType logicalComposite = dxilSession.CreateCompositeComponentType(
                        logicalComponents.ToArray(),
                        out _);
                    step = "link-logical";
                    using ComponentType logicalLinked = logicalComposite.Link(out _);
                    step = "reflect-logical";
                    SlangStageReflection logicalReflection = RuntimeSlangReflection.ReflectLogical(
                        logicalLinked,
                        TargetIndex,
                        ShaderStageMask.AllRayTracing);

                    if (request.TargetBackend == GraphicsBackend.Direct3D12)
                    {
                        step = "emit-dxil";
                        byte[] dxilLib = logicalLinked.GetTargetCode(TargetIndex, out _).ToArray();
                        return new RayTracingLibraryCompileResult
                        {
                            Success = true,
                            Format = ShaderBytecodeFormat.Dxil,
                            LibraryBytecode = dxilLib,
                            BindingLayout = logicalReflection.BindingLayout,
                            RayGenEntryPoint = request.RayGenEntryPoint,
                            MissEntryPoints = request.MissEntryPoints ?? Array.Empty<string>(),
                            HitGroups = request.HitGroups ?? Array.Empty<RayTracingHitGroupDesc>(),
                            MaxPayloadSizeBytes = Math.Max(request.MaxPayloadSizeBytes, 4u),
                            MaxAttributeSizeBytes = Math.Max(request.MaxAttributeSizeBytes, 8u),
                            MaxRecursionDepth = Math.Clamp(request.MaxRecursionDepth, 1u, 31u),
                        };
                    }

                    // Step 2: Vulkan whole-program SPIR-V multi-entry module emission with unified bindings.
                    step = "load-spirv";
                    Session physicalSession = s_spirvRtLibSession ??= CreateRayTracingLibrarySession(GraphicsBackend.Vulkan);
                    using Module physicalModule = physicalSession.LoadModuleFromSourceString(
                        $"xengine_rt_{compileId}_physical",
                        $"physical/xengine_rt_{compileId}/{safeName}.slang",
                        fullSource,
                        out _);
                    var physicalComponents = new List<ComponentType>(1 + entries.Count) { physicalModule };
                    var physicalEntryDisposables = new List<EntryPoint>(entries.Count);
                    try
                    {
                        step = "find-spirv-entries";
                        for (int i = 0; i < entries.Count; i++)
                        {
                            EntryPoint ep = physicalModule.FindAndCheckEntryPoint(entries[i].Name, entries[i].Stage, out _);
                            physicalEntryDisposables.Add(ep);
                            physicalComponents.Add(ep);
                        }

                        step = "compose-spirv";
                        using ComponentType physicalComposite = physicalSession.CreateCompositeComponentType(
                            physicalComponents.ToArray(),
                            out _);
                        step = "link-spirv";
                        using ComponentType physicalLinked = physicalComposite.Link(out _);
                        step = "emit-spirv";
                        byte[] spirvLib = physicalLinked.GetTargetCode(TargetIndex, out _).ToArray();
                        step = "reflect-spirv";
                        ShaderBindingLayout physicalLayout = RuntimeSlangReflection.AttachPhysicalLayout(
                            logicalReflection.BindingLayout,
                            physicalLinked,
                            TargetIndex,
                            ShaderStageMask.AllRayTracing,
                            metalPerKindSlots: false);

                        return new RayTracingLibraryCompileResult
                        {
                            Success = true,
                            Format = ShaderBytecodeFormat.SpirV,
                            LibraryBytecode = spirvLib,
                            BindingLayout = physicalLayout,
                            RayGenEntryPoint = request.RayGenEntryPoint,
                            MissEntryPoints = request.MissEntryPoints ?? Array.Empty<string>(),
                            HitGroups = request.HitGroups ?? Array.Empty<RayTracingHitGroupDesc>(),
                            MaxPayloadSizeBytes = Math.Max(request.MaxPayloadSizeBytes, 4u),
                            MaxAttributeSizeBytes = Math.Max(request.MaxAttributeSizeBytes, 8u),
                            MaxRecursionDepth = Math.Clamp(request.MaxRecursionDepth, 1u, 31u),
                        };
                    }
                    finally
                    {
                        for (int i = 0; i < physicalEntryDisposables.Count; i++)
                            physicalEntryDisposables[i].Dispose();
                    }
                }
                finally
                {
                    for (int i = 0; i < logicalEntryDisposables.Count; i++)
                        logicalEntryDisposables[i].Dispose();
                }
            }
            catch (CompilationException ex)
            {
                string diag = string.IsNullOrWhiteSpace(ex.Diagnostics.Message) ? ex.Message : ex.Diagnostics.Message.Trim();
                return RayTracingLibraryCompileResult.Fail($"Slang RT library compile failed ({request.TargetBackend} @ {step}): {diag}");
            }
            catch (Exception ex)
            {
                return RayTracingLibraryCompileResult.Fail($"Slang RT library compile exception ({request.TargetBackend} @ {step}): {ex.Message}");
            }
        }
    }

    private static Session CreateRayTracingLibrarySession(GraphicsBackend backend)
    {
        if (backend == GraphicsBackend.Vulkan)
        {
            SessionDescription vkDesc = new()
            {
                Targets =
                [
                    new TargetDescription
                    {
                        Format = CompileTarget.Spirv,
                        Profile = GlobalSession.FindProfile("spirv_1_5"),
                        Flags = TargetFlags.GenerateWholeProgram | TargetFlags.GenerateSpirvDirectly,
                        CompilerOptionEntries = CreateSpirvBindingNamespaceOptions(),
                    },
                ],
                DefaultMatrixLayoutMode = GetMatrixLayoutMode(),
            };
            return GlobalSession.CreateSession(vkDesc);
        }

        SessionDescription dxDesc = new()
        {
            Targets =
            [
                new TargetDescription
                {
                    Format = OperatingSystem.IsWindows() ? CompileTarget.Dxil : CompileTarget.Hlsl,
                    Profile = GlobalSession.FindProfile("sm_6_5"),
                    Flags = TargetFlags.GenerateWholeProgram,
                },
            ],
            DefaultMatrixLayoutMode = GetMatrixLayoutMode(),
        };
        return GlobalSession.CreateSession(dxDesc);
    }

    private static ShaderCompileResult CompileLocked(ShaderCompileRequest request, bool hasGraphics, bool hasCompute)
    {
        try
        {
            bool requiresRayQuery = RequiresRayQuery(request);
            (Session logicalSession, Session? emitSession, int compileId) =
                AcquireSessions(request.TargetBackend, request.TargetEnvironment, requiresRayQuery);
            bool isD3D11 = request.TargetBackend == GraphicsBackend.Direct3D11;
            Session stageSession = isD3D11 ? emitSession! : logicalSession;
            string preamble = CreatePreprocessorPreamble(request.Keywords, request.ExtraDefines);
            if (request.TargetBackend == GraphicsBackend.Metal)
                preamble = "#define XENGINE_METAL 1\n" + preamble;
            else if (isD3D11)
                preamble = "#define XENGINE_D3D11 1\n" + preamble;
            else if (request.TargetBackend == GraphicsBackend.WebGPU)
                preamble = "#define XENGINE_WEBGPU 1\n" + preamble;
            else if (request.TargetBackend == GraphicsBackend.WebGL2)
                preamble = "#define XENGINE_WEBGL2 1\n" + preamble;
            (uint threadsX, uint threadsY, uint threadsZ) = ParseComputeThreads(request.ComputeSource);

            SlangStageCompilation? logicalCompute = null;
            if (hasCompute)
            {
                string computeSource = preamble.Length == 0
                    ? request.ComputeSource!
                    : string.Concat(preamble, request.ComputeSource);
                logicalCompute = CompileLogicalStage(
                    stageSession,
                    computeSource,
                    $"xengine_compute_{compileId}",
                    $"xengine_compile_{compileId}/{ComputeSourcePath}",
                    request.ComputeEntryPoint,
                    SlangShaderStage.Compute,
                    includeStructuredElementStride: isD3D11);
            }

            if (!hasGraphics)
            {
                SlangStageCompilation computeOnlyStage = logicalCompute!.Value;
                byte[] computeOnlyBytecode = computeOnlyStage.Bytecode;
                ShaderBindingLayout? computeLayout = computeOnlyStage.Reflection.BindingLayout;
                ShaderBytecodeFormat format = ShaderBytecodeFormats.GetExpected(request.TargetBackend);
                if (request.TargetBackend is not GraphicsBackend.Direct3D12 and not GraphicsBackend.Direct3D11)
                {
                    SlangStageCompilation physicalCompute = CompilePhysicalCompute(
                        emitSession!,
                        preamble.Length == 0 ? request.ComputeSource! : string.Concat(preamble, request.ComputeSource),
                        compileId,
                        request.ComputeEntryPoint,
                        request.TargetBackend == GraphicsBackend.Metal,
                        computeOnlyStage.Reflection.BindingLayout);
                    computeOnlyBytecode = physicalCompute.Bytecode;
                    computeLayout = physicalCompute.Reflection.BindingLayout;
                    if (request.TargetBackend == GraphicsBackend.Metal)
                    {
                        computeLayout = RuntimeSlangReflection.AttachMetalSourcePhysicalSlots(
                            computeLayout,
                            computeOnlyBytecode);
                        if (ShouldCompactMetalIndices(request.TargetBackend, request.TargetEnvironment))
                        {
                            computeOnlyBytecode = RuntimeSlangReflection.CompactMetalSourceIndices(
                                computeOnlyBytecode, computeLayout);
                            computeLayout = RuntimeSlangReflection.CompactMetalPhysicalSlots(computeLayout);
                        }
                        else if (ShouldCompactMetalSamplers(request.TargetBackend))
                        {
                            computeOnlyBytecode = RuntimeSlangReflection.CompactMetalSamplerSourceIndices(
                                computeOnlyBytecode, computeLayout);
                            computeLayout = RuntimeSlangReflection.CompactMetalSamplerPhysicalSlots(computeLayout);
                        }
                        computeOnlyBytecode = CompileMetalSourceForApplePlatform(
                            computeOnlyBytecode,
                            request.TargetEnvironment,
                            requiresRayQuery);
                    }
                }

                return new ShaderCompileResult
                {
                    Success = true,
                    Format = format,
                    VertexBytecode = [],
                    FragmentBytecode = [],
                    ComputeBytecode = computeOnlyBytecode,
                    BindingLayout = computeLayout,
                    ComputeThreadsX = threadsX,
                    ComputeThreadsY = threadsY,
                    ComputeThreadsZ = threadsZ,
                };
            }

            string vertexSource = preamble.Length == 0 ? request.VertexSource : string.Concat(preamble, request.VertexSource);
            string fragmentSource = preamble.Length == 0 ? request.FragmentSource : string.Concat(preamble, request.FragmentSource);
            SlangStageCompilation logicalVertex = CompileLogicalStage(
                stageSession,
                vertexSource,
                $"xengine_vertex_{compileId}",
                $"xengine_compile_{compileId}/{VertexSourcePath}",
                request.VertexEntryPoint,
                SlangShaderStage.Vertex,
                includeStructuredElementStride: isD3D11);
            SlangStageCompilation logicalFragment = CompileLogicalStage(
                stageSession,
                fragmentSource,
                $"xengine_fragment_{compileId}",
                $"xengine_compile_{compileId}/{FragmentSourcePath}",
                request.FragmentEntryPoint,
                SlangShaderStage.Fragment,
                includeStructuredElementStride: isD3D11);

            byte[] vertexBytecode;
            byte[] fragmentBytecode;
            ShaderBindingLayout graphicsLayout;
            ShaderVertexInputLayout? vertexInput;
            if (request.TargetBackend is GraphicsBackend.Direct3D12 or GraphicsBackend.Direct3D11)
            {
                vertexBytecode = logicalVertex.Bytecode;
                fragmentBytecode = logicalFragment.Bytecode;
                graphicsLayout = RuntimeSlangReflection.Merge(
                    logicalVertex.Reflection.BindingLayout,
                    logicalFragment.Reflection.BindingLayout);
                vertexInput = logicalVertex.Reflection.VertexInputLayout;
            }
            else
            {
                SlangProgramCompilation emitted = CompilePhysicalProgram(
                    emitSession!,
                    vertexSource,
                    fragmentSource,
                    compileId,
                    request.VertexEntryPoint,
                    request.FragmentEntryPoint,
                    logicalVertex.Reflection,
                    logicalFragment.Reflection,
                    request.TargetBackend == GraphicsBackend.Metal);
                vertexBytecode = emitted.VertexBytecode;
                fragmentBytecode = emitted.FragmentBytecode;
                SlangStageReflection vertexReflection = emitted.VertexReflection;
                SlangStageReflection fragmentReflection = emitted.FragmentReflection;
                if (request.TargetBackend == GraphicsBackend.Metal)
                {
                    vertexReflection = new SlangStageReflection(
                        RuntimeSlangReflection.AttachMetalSourcePhysicalSlots(
                            vertexReflection.BindingLayout,
                            vertexBytecode),
                        vertexReflection.VertexInputLayout);
                    fragmentReflection = new SlangStageReflection(
                        RuntimeSlangReflection.AttachMetalSourcePhysicalSlots(
                            fragmentReflection.BindingLayout,
                            fragmentBytecode),
                        fragmentReflection.VertexInputLayout);
                    if (ShouldCompactMetalIndices(request.TargetBackend, request.TargetEnvironment))
                    {
                        vertexBytecode = RuntimeSlangReflection.CompactMetalSourceIndices(
                            vertexBytecode, vertexReflection.BindingLayout);
                        fragmentBytecode = RuntimeSlangReflection.CompactMetalSourceIndices(
                            fragmentBytecode, fragmentReflection.BindingLayout);
                        vertexReflection = new SlangStageReflection(
                            RuntimeSlangReflection.CompactMetalPhysicalSlots(vertexReflection.BindingLayout),
                            vertexReflection.VertexInputLayout);
                        fragmentReflection = new SlangStageReflection(
                            RuntimeSlangReflection.CompactMetalPhysicalSlots(fragmentReflection.BindingLayout),
                            fragmentReflection.VertexInputLayout);
                    }
                    else if (ShouldCompactMetalSamplers(request.TargetBackend))
                    {
                        vertexBytecode = RuntimeSlangReflection.CompactMetalSamplerSourceIndices(
                            vertexBytecode, vertexReflection.BindingLayout);
                        fragmentBytecode = RuntimeSlangReflection.CompactMetalSamplerSourceIndices(
                            fragmentBytecode, fragmentReflection.BindingLayout);
                        vertexReflection = new SlangStageReflection(
                            RuntimeSlangReflection.CompactMetalSamplerPhysicalSlots(vertexReflection.BindingLayout),
                            vertexReflection.VertexInputLayout);
                        fragmentReflection = new SlangStageReflection(
                            RuntimeSlangReflection.CompactMetalSamplerPhysicalSlots(fragmentReflection.BindingLayout),
                            fragmentReflection.VertexInputLayout);
                    }
                    vertexBytecode = CompileMetalSourceForApplePlatform(vertexBytecode, request.TargetEnvironment);
                    fragmentBytecode = CompileMetalSourceForApplePlatform(fragmentBytecode, request.TargetEnvironment);
                }
                graphicsLayout = RuntimeSlangReflection.Merge(
                    vertexReflection.BindingLayout,
                    fragmentReflection.BindingLayout,
                    request.TargetBackend == GraphicsBackend.Metal);
                vertexInput = vertexReflection.VertexInputLayout;
            }

            byte[]? computeBytecode = null;
            ShaderBindingLayout bindingLayout = graphicsLayout;
            if (logicalCompute is { } computeStage)
            {
                if (request.TargetBackend is GraphicsBackend.Direct3D12 or GraphicsBackend.Direct3D11)
                {
                    computeBytecode = computeStage.Bytecode;
                    bindingLayout = RuntimeSlangReflection.Merge(
                        graphicsLayout,
                        computeStage.Reflection.BindingLayout);
                }
                else
                {
                    string computeSource = preamble.Length == 0
                        ? request.ComputeSource!
                        : string.Concat(preamble, request.ComputeSource);
                    SlangStageCompilation physicalCompute = CompilePhysicalCompute(
                        emitSession!,
                        computeSource,
                        compileId,
                        request.ComputeEntryPoint,
                        request.TargetBackend == GraphicsBackend.Metal,
                        computeStage.Reflection.BindingLayout);
                    computeBytecode = physicalCompute.Bytecode;
                    ShaderBindingLayout physicalComputeLayout = physicalCompute.Reflection.BindingLayout;
                    if (request.TargetBackend == GraphicsBackend.Metal)
                    {
                        physicalComputeLayout = RuntimeSlangReflection.AttachMetalSourcePhysicalSlots(
                            physicalComputeLayout,
                            computeBytecode);
                        if (ShouldCompactMetalIndices(request.TargetBackend, request.TargetEnvironment))
                        {
                            computeBytecode = RuntimeSlangReflection.CompactMetalSourceIndices(
                                computeBytecode, physicalComputeLayout);
                            physicalComputeLayout = RuntimeSlangReflection.CompactMetalPhysicalSlots(physicalComputeLayout);
                        }
                        else if (ShouldCompactMetalSamplers(request.TargetBackend))
                        {
                            computeBytecode = RuntimeSlangReflection.CompactMetalSamplerSourceIndices(
                                computeBytecode, physicalComputeLayout);
                            physicalComputeLayout = RuntimeSlangReflection.CompactMetalSamplerPhysicalSlots(physicalComputeLayout);
                        }
                        computeBytecode = CompileMetalSourceForApplePlatform(computeBytecode, request.TargetEnvironment);
                    }
                    bindingLayout = RuntimeSlangReflection.Merge(
                        graphicsLayout,
                        physicalComputeLayout,
                        request.TargetBackend == GraphicsBackend.Metal);
                }
            }

            if (request.TargetBackend == GraphicsBackend.WebGPU)
            {
                NormalizeWgslInterpolation(vertexBytecode);
                vertexBytecode = NormalizeWgslVertexPosition(vertexBytecode);
                NormalizeWgslInterpolation(fragmentBytecode);
            }
            else if (request.TargetBackend == GraphicsBackend.Vulkan)
            {
                vertexBytecode = NormalizeSpirvVertexPosition(vertexBytecode);
            }

            return new ShaderCompileResult
            {
                Success = true,
                Format = ShaderBytecodeFormats.GetExpected(request.TargetBackend),
                VertexBytecode = vertexBytecode,
                FragmentBytecode = fragmentBytecode,
                ComputeBytecode = computeBytecode,
                BindingLayout = bindingLayout,
                VertexInputLayout = vertexInput,
                ComputeThreadsX = threadsX,
                ComputeThreadsY = threadsY,
                ComputeThreadsZ = threadsZ,
            };
        }
        catch (SlangStageCompilationException ex)
        {
            return ShaderCompileResult.Fail(ex.Message);
        }
        catch (Exception ex)
        {
            return ShaderCompileResult.Fail($"Slang compile exception for {request.TargetBackend}: {ex.Message}");
        }
    }

    // Equal-depth passes can link against very different fragment interfaces.
    // Request the same clip-space result even when one pass drops varyings.
    // Slang emits one vertex entry point per module. Preserve both direct
    // Position outputs and Position members of a per-vertex interface block.
    internal static byte[] NormalizeSpirvVertexPosition(byte[] source)
    {
        const uint magic = 0x07230203, opDecorate = 71, opMemberDecorate = 72;
        const uint builtIn = 11, position = 0, invariant = 18;
        var words = MemoryMarshal.Cast<byte, uint>(source.AsSpan());
        if ((source.Length & 3) != 0 || words.Length < 5 || words[0] != magic)
            return source;

        int insertion = -1, prefix = 0;
        for (int offset = 5; offset < words.Length;)
        {
            int length = (int)(words[offset] >> 16);
            if (length == 0 || length > words.Length - offset) return source;
            int operands = (words[offset] & 0xffff) switch
            {
                opDecorate => 1,
                opMemberDecorate => 2,
                _ => 0,
            };
            if (operands != 0 && length == operands + 3 &&
                words[offset + operands + 1] == builtIn && words[offset + operands + 2] == position)
            {
                insertion = offset;
                prefix = operands + 1;
                break;
            }
            offset += length;
        }
        if (insertion < 0) return source;

        // Invariant may precede or follow BuiltIn. Only the same variable
        // (and the same member number, when present) can satisfy it.
        int size = prefix + 1;
        uint instruction = ((uint)size << 16) | (words[insertion] & 0xffff);
        for (int offset = 5; offset < words.Length;)
        {
            int length = (int)(words[offset] >> 16);
            if (length == 0 || length > words.Length - offset) return source;
            if (words[offset] == instruction && words[offset + prefix] == invariant &&
                words.Slice(offset + 1, prefix - 1).SequenceEqual(words.Slice(insertion + 1, prefix - 1)))
                return source;
            offset += length;
        }

        byte[] result = new byte[source.Length + size * sizeof(uint)];
        var output = MemoryMarshal.Cast<byte, uint>(result.AsSpan());
        words[..(insertion + prefix)].CopyTo(output);
        output[insertion] = instruction;
        output[insertion + prefix] = invariant;
        words[insertion..].CopyTo(output[(insertion + size)..]);
        return result;
    }

    // Depth-primed passes must compute identical clip coordinates. Slang
    // currently drops 'precise' on SV_Position and can emit the HLSL-only
    // 'precise var' spelling for intermediate locals. WGSL places the
    // invariant on the vertex position output, never a fragment input.
    // This method sees only Slang-generated single-entry vertex modules.
    internal static byte[] NormalizeWgslVertexPosition(byte[] source)
    {
        ReadOnlySpan<byte> output = "@builtin(position)"u8;
        ReadOnlySpan<byte> attribute = "@invariant "u8;
        int index = source.AsSpan().IndexOf(output);
        if (index < 0) return source;
        ReadOnlySpan<byte> qualifier = "precise var "u8;
        Span<byte> tail = source;
        while (true)
        {
            int pos = tail.IndexOf(qualifier);
            if (pos < 0) break;
            if (pos == 0 || tail[pos - 1] is 9 or 10 or 13 or 32)
                tail.Slice(pos, "precise"u8.Length).Fill((byte)' ');
            tail = tail[(pos + qualifier.Length)..];
        }
        if (source.AsSpan().IndexOf("@invariant"u8) >= 0) return source;
        byte[] decorated = new byte[source.Length + attribute.Length];
        source.AsSpan(0, index).CopyTo(decorated);
        attribute.CopyTo(decorated.AsSpan(index));
        source.AsSpan(index).CopyTo(decorated.AsSpan(index + attribute.Length));
        return decorated;
    }

    // Slang may emit an interface struct and a second, plain value type
    // for the same HLSL payload when it is passed to a helper. The latter
    // has no @location, but inherits the field's @interpolate. That is not
    // a legal WGSL binding. Blank only a standalone member decoration in
    // Slang output. Preserve locations in either order and diagnostic offsets.
    internal static void NormalizeWgslInterpolation(Span<byte> source)
    {
        static bool Space(byte b) => b is 9 or 10 or 13 or 32;
        ReadOnlySpan<byte> tag = "@interpolate("u8;
        int offset = 0;
        while (offset < source.Length)
        {
            int found = source[offset..].IndexOf(tag);
            if (found < 0) return;
            int start = offset + found;
            offset = start + tag.Length;
            int end = source[offset..].IndexOf((byte)')');
            if (end < 0) return;
            offset += end + 1;
            int before = start - 1;
            while (before >= 0 && Space(source[before])) before--;
            if (before < 0 || source[before] is not ((byte)'{' or (byte)',')) continue;
            int field = offset;
            while (field < source.Length && Space(source[field])) field++;
            if (field >= source.Length || source[field] == (byte)'@') continue;
            int p = field;
            while (p < source.Length && (char.IsAsciiLetterOrDigit((char)source[p]) || source[p] == (byte)'_')) p++;
            if (p == field) continue;
            while (p < source.Length && Space(source[p])) p++;
            if (p < source.Length && source[p] == (byte)':')
                source[start..offset].Fill((byte)' ');
        }
    }

    internal static MatrixLayoutMode GetMatrixLayoutMode() => MatrixLayoutMode.ColumnMajor;

    private static bool ShouldCompactMetalIndices(
        GraphicsBackend backend,
        ShaderTargetEnvironment targetEnvironment) =>
        backend == GraphicsBackend.Metal
        && targetEnvironment is ShaderTargetEnvironment.IOS or ShaderTargetEnvironment.IOSSimulator;

    private static bool ShouldCompactMetalSamplers(GraphicsBackend backend) => backend == GraphicsBackend.Metal;

    private static (Session Logical, Session? Emit, int CompileId) AcquireSessions(
        GraphicsBackend backend,
        ShaderTargetEnvironment targetEnvironment,
        bool requiresRayQuery = false)
    {
        if (s_logicalSession == null || s_sessionCompileCount >= MaximumCompilesPerSession)
        {
            s_logicalSession?.Dispose();
            s_logicalRayQuerySession?.Dispose();
            s_dxbcSession?.Dispose();
            s_physicalSession?.Dispose();
            s_wgslSession?.Dispose();
            for (int i = 0; i < s_metalSessions.Length; i++)
            {
                s_metalSessions[i]?.Dispose();
                s_metalSessions[i] = null;
            }
            s_glslSession?.Dispose();
            s_logicalSession = CreateLogicalSession(requiresRayQuery: false);
            s_logicalRayQuerySession = null;
            s_dxbcSession = null;
            s_physicalSession = null;
            s_wgslSession = null;
            s_glslSession = null;
            s_sessionCompileCount = 0;
        }

        Session logical = s_logicalSession;
        if (requiresRayQuery)
        {
            s_logicalRayQuerySession ??= CreateLogicalSession(requiresRayQuery: true);
            logical = s_logicalRayQuerySession;
        }

        Session? emit = null;
        if (backend == GraphicsBackend.Direct3D11)
        {
            s_dxbcSession ??= CreateDxbcSession();
            emit = s_dxbcSession;
        }
        else if (backend == GraphicsBackend.Vulkan)
        {
            s_physicalSession ??= CreatePhysicalSession();
            emit = s_physicalSession;
        }
        else if (backend == GraphicsBackend.WebGPU)
        {
            s_wgslSession ??= CreateWgslSession();
            emit = s_wgslSession;
        }
        else if (backend == GraphicsBackend.Metal)
        {
            int metalSessionIndex = GetMetalSessionIndex(targetEnvironment);
            s_metalSessions[metalSessionIndex] ??= CreateMetalLibSession(targetEnvironment);
            emit = s_metalSessions[metalSessionIndex];
        }
        else if (backend == GraphicsBackend.WebGL2)
        {
            s_glslSession ??= CreateGlslEsSession();
            emit = s_glslSession;
        }

        s_sessionCompileCount++;
        return (logical, emit, s_sessionCompileCount);
    }

    private static Session CreateLogicalSession(bool requiresRayQuery = false)
    {
        SessionDescription sessionDescription = new()
        {
            Targets =
            [
                new TargetDescription
                {
                    // The logical session exists for validation and reflection; only the D3D12
                    // backend (Windows, DXC vendored) consumes its bytecode as product DXIL.
                    // Non-Windows hosts have no DXC downstream compiler, and a DXIL target makes
                    // every compile fail there (E52002/E00100) before the physical emit runs —
                    // including Vulkan/Metal/WGSL. Use the HLSL text target instead: it emits
                    // in-process, and its reflection uses the same HLSL register layout.
                    Format = OperatingSystem.IsWindows() ? CompileTarget.Dxil : CompileTarget.Hlsl,
                    Profile = GlobalSession.FindProfile(GetTargetProfile(GraphicsBackend.Direct3D12, requiresRayQuery)),
                },
            ],
            DefaultMatrixLayoutMode = GetMatrixLayoutMode(),
        };
        return GlobalSession.CreateSession(sessionDescription);
    }

    private static Session CreateDxbcSession()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Building Direct3D 11 SM 5.0 DXBC shaders requires Windows (d3dcompiler_47.dll).");

        SessionDescription sessionDescription = new()
        {
            Targets =
            [
                new TargetDescription
                {
                    Format = CompileTarget.Dxbc,
                    Profile = GlobalSession.FindProfile(GetTargetProfile(GraphicsBackend.Direct3D11)),
                },
            ],
            DefaultMatrixLayoutMode = GetMatrixLayoutMode(),
        };
        return GlobalSession.CreateSession(sessionDescription);
    }

    private static Session CreatePhysicalSession()
    {
        SessionDescription sessionDescription = new()
        {
            Targets =
            [
                new TargetDescription
                {
                    Format = CompileTarget.Spirv,
                    Profile = GlobalSession.FindProfile(GetTargetProfile(GraphicsBackend.Vulkan)),
                    CompilerOptionEntries = CreateSpirvBindingNamespaceOptions(),
                },
            ],
            DefaultMatrixLayoutMode = GetMatrixLayoutMode(),
        };
        return GlobalSession.CreateSession(sessionDescription);
    }

    private static Session CreateWgslSession()
    {
        SessionDescription sessionDescription = new()
        {
            Targets =
            [
                new TargetDescription
                {
                    Format = CompileTarget.Wgsl,
                    Profile = GlobalSession.FindProfile(GetTargetProfile(GraphicsBackend.WebGPU)),
                    // WGSL has a single @binding namespace per @group. HLSL b0 and t0 would both
                    // become @binding(0) without a kind shift, which Slang then rejects. Reuse the
                    // SPIR-V namespace bases (CB 0, SRV 64, sampler 128, UAV 192) so default
                    // shaders keep their HLSL registers without collisions.
                    CompilerOptionEntries = CreateSpirvBindingNamespaceOptions(),
                },
            ],
            DefaultMatrixLayoutMode = GetMatrixLayoutMode(),
        };
        return GlobalSession.CreateSession(sessionDescription);
    }

    private static Session CreateMetalLibSession(ShaderTargetEnvironment targetEnvironment)
    {
        SessionDescription sessionDescription = new()
        {
            Targets =
            [
                new TargetDescription
                {
                    // Emit Metal source for every Apple target so binding indices can be normalized
                    // before Apple's compiler enforces platform limits. Slang's MetalLib downstream
                    // compiles too early for sparse sampler compaction on macOS.
                    Format = CompileTarget.Metal,
                    Profile = GlobalSession.FindProfile(GetTargetProfile(GraphicsBackend.Metal)),
                },
            ],
            DefaultMatrixLayoutMode = GetMatrixLayoutMode(),
        };
        return GlobalSession.CreateSession(sessionDescription);
    }

    internal static string? GetMetalTargetTriple(ShaderTargetEnvironment targetEnvironment) => targetEnvironment switch
    {
        ShaderTargetEnvironment.Default or ShaderTargetEnvironment.MacOS => null,
        ShaderTargetEnvironment.IOS => "air64-apple-ios16.0",
        ShaderTargetEnvironment.IOSSimulator => "air64-apple-ios16.0-simulator",
        _ => throw new ArgumentOutOfRangeException(
            nameof(targetEnvironment), targetEnvironment, "Unknown Metal shader target environment."),
    };

    private static int GetMetalSessionIndex(ShaderTargetEnvironment targetEnvironment) => targetEnvironment switch
    {
        ShaderTargetEnvironment.Default or ShaderTargetEnvironment.MacOS => 0,
        ShaderTargetEnvironment.IOS => 1,
        ShaderTargetEnvironment.IOSSimulator => 2,
        _ => throw new ArgumentOutOfRangeException(
            nameof(targetEnvironment), targetEnvironment, "Unknown Metal shader target environment."),
    };

    private static byte[] CompileMetalSourceForApplePlatform(
        byte[] metalSource,
        ShaderTargetEnvironment targetEnvironment,
        bool requiresRayQuery = false)
    {
        string? targetTriple = GetMetalTargetTriple(targetEnvironment);
        if (!OperatingSystem.IsMacOS())
            throw new PlatformNotSupportedException("Building Apple MetalLib artifacts requires the macOS Apple Metal toolchain.");

        string sdkName = GetMetalSdkName(targetEnvironment);
        string metalCompiler = GetAppleMetalToolPath(targetEnvironment, "metal");
        string metallibLinker = GetAppleMetalToolPath(targetEnvironment, "metallib");
        string? sdkPath = targetTriple == null ? null : GetIosMetalSdkPath(sdkName);
        string tempRoot = Path.GetTempPath();
        string workDirectory = Path.Combine(tempRoot, "xengine-metal-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDirectory);

        try
        {
            string sourcePath = Path.Combine(workDirectory, "shader.metal");
            string airPath = Path.Combine(workDirectory, "shader.air");
            string libraryPath = Path.Combine(workDirectory, "shader.metallib");
            File.WriteAllBytes(sourcePath, metalSource);

            var compileArguments = new List<string>(10);
            if (targetTriple != null)
            {
                compileArguments.Add("-target");
                compileArguments.Add(targetTriple);
                compileArguments.Add("-isysroot");
                compileArguments.Add(sdkPath!);
            }
            if (requiresRayQuery)
            {
                compileArguments.Add(targetEnvironment is ShaderTargetEnvironment.IOS or ShaderTargetEnvironment.IOSSimulator
                    ? "-std=ios-metal2.4"
                    : "-std=macos-metal2.4");
            }
            compileArguments.Add("-c");
            compileArguments.Add(sourcePath);
            compileArguments.Add("-o");
            compileArguments.Add(airPath);
            RunAppleMetalTool(metalCompiler, compileArguments, "Metal compilation");
            RunAppleMetalTool(metallibLinker, [airPath, "-o", libraryPath], "Metal library linking");

            byte[] library = File.ReadAllBytes(libraryPath);
            if (library.Length < 4 || library[0] != (byte)'M' || library[1] != (byte)'T'
                || library[2] != (byte)'L' || library[3] != (byte)'B')
                throw new InvalidDataException($"Apple Metal toolchain produced an invalid MetalLib for {targetEnvironment}.");
            return library;
        }
        finally
        {
            try
            {
                Directory.Delete(workDirectory, recursive: true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static string GetMetalSdkName(ShaderTargetEnvironment targetEnvironment) => targetEnvironment switch
    {
        ShaderTargetEnvironment.Default or ShaderTargetEnvironment.MacOS => "macosx",
        ShaderTargetEnvironment.IOS => "iphoneos",
        ShaderTargetEnvironment.IOSSimulator => "iphonesimulator",
        _ => throw new ArgumentOutOfRangeException(
            nameof(targetEnvironment), targetEnvironment, "Unknown Metal shader target environment."),
    };

    private static string GetAppleMetalToolPath(ShaderTargetEnvironment targetEnvironment, string tool)
    {
        int toolchainIndex = GetMetalSessionIndex(targetEnvironment);
        string?[] paths = tool == "metal" ? s_metalCompilerPaths : s_metallibLinkerPaths;
        if (paths[toolchainIndex] is string cachedPath)
            return cachedPath;

        string sdkName = GetMetalSdkName(targetEnvironment);
        string path = FindKnownAppleMetalToolOnPath(tool)
            ?? RunXcrun(sdkName, ["--find", tool], $"{tool} lookup").Trim();
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path))
            throw new FileNotFoundException($"Apple Metal tool '{tool}' was not found for SDK '{sdkName}'.", path);
        paths[toolchainIndex] = path;
        return path;
    }

    private static string? FindKnownAppleMetalToolOnPath(string tool)
    {
        string? path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path))
            return null;

        string? developerDirectory = Environment.GetEnvironmentVariable("DEVELOPER_DIR");
        string? defaultToolchainBin = string.IsNullOrWhiteSpace(developerDirectory)
            ? null
            : Path.GetFullPath(Path.Combine(
                developerDirectory,
                "Toolchains",
                "XcodeDefault.xctoolchain",
                "usr",
                "bin"));
        string metalToolchainSuffix = Path.Combine("Metal.xctoolchain", "usr", "bin");
        foreach (string directory in path.Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(directory))
                continue;

            string candidate = Path.Combine(directory, tool);
            if (!File.Exists(candidate))
                continue;

            string fullDirectory = Path.GetFullPath(directory);
            if (fullDirectory.Contains(metalToolchainSuffix, StringComparison.Ordinal)
                || string.Equals(fullDirectory, defaultToolchainBin, StringComparison.Ordinal))
                return candidate;
        }

        return null;
    }

    private static void RunAppleMetalTool(string executable, IReadOnlyList<string> arguments, string operation)
    {
        var startInfo = new ProcessStartInfo(executable)
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        for (int i = 0; i < arguments.Count; i++)
            startInfo.ArgumentList.Add(arguments[i]);

        using Process process = Process.Start(startInfo)
            ?? throw new IOException($"Could not start {operation} with '{executable}'.");
        var standardOutput = new StringBuilder();
        var standardError = new StringBuilder();
        process.OutputDataReceived += (_, eventArgs) =>
        {
            if (eventArgs.Data != null)
                standardOutput.AppendLine(eventArgs.Data);
        };
        process.ErrorDataReceived += (_, eventArgs) =>
        {
            if (eventArgs.Data != null)
                standardError.AppendLine(eventArgs.Data);
        };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        if (!process.WaitForExit(120_000))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"{operation} timed out using '{executable}'.");
        }
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            string details = standardError.ToString().Trim();
            string output = standardOutput.ToString().Trim();
            throw new IOException(
                $"{operation} failed with exit code {process.ExitCode}: " +
                (details.Length > 0 ? details : output));
        }
    }

    private static string GetIosMetalSdkPath(string sdkName)
    {
        int sdkIndex = sdkName == "iphoneos" ? 0 : 1;
        if (s_iosMetalSdkPaths[sdkIndex] is string cachedPath)
            return cachedPath;

        string sdkPath = RunXcrun(sdkName, ["--show-sdk-path"], "Apple SDK lookup").Trim();
        if (!Path.IsPathFullyQualified(sdkPath) || !Directory.Exists(sdkPath))
            throw new DirectoryNotFoundException($"Apple SDK '{sdkName}' was not found at '{sdkPath}'.");
        s_iosMetalSdkPaths[sdkIndex] = sdkPath;
        return sdkPath;
    }

    private static string RunXcrun(string sdkName, string[] arguments, string operation)
    {
        var startInfo = new ProcessStartInfo("/usr/bin/xcrun")
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add("--sdk");
        startInfo.ArgumentList.Add(sdkName);
        foreach (string argument in arguments)
            startInfo.ArgumentList.Add(argument);

        using Process process = Process.Start(startInfo)
            ?? throw new IOException($"Could not start xcrun for {operation}.");
        var standardOutput = new StringBuilder();
        var standardError = new StringBuilder();
        process.OutputDataReceived += (_, eventArgs) =>
        {
            if (eventArgs.Data != null)
                standardOutput.AppendLine(eventArgs.Data);
        };
        process.ErrorDataReceived += (_, eventArgs) =>
        {
            if (eventArgs.Data != null)
                standardError.AppendLine(eventArgs.Data);
        };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        if (!process.WaitForExit(120_000))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"xcrun timed out during {operation}.");
        }
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            string details = standardError.ToString().Trim();
            throw new IOException($"xcrun {operation} failed with exit code {process.ExitCode}: {details}");
        }
        return standardOutput.ToString();
    }

    private static Session CreateGlslEsSession()
    {
        SessionDescription sessionDescription = new()
        {
            Targets =
            [
                new TargetDescription
                {
                    Format = CompileTarget.Glsl,
                    Profile = GlobalSession.FindProfile(ResolveGlslEsProfile()),
                    CompilerOptionEntries = CreateSpirvBindingNamespaceOptions(),
                },
            ],
            DefaultMatrixLayoutMode = GetMatrixLayoutMode(),
        };
        return GlobalSession.CreateSession(sessionDescription);
    }

    internal static string ResolveGlslEsProfile()
    {
        if (s_glslEsProfile != null)
            return s_glslEsProfile;

        lock (s_compileLock)
        {
            if (s_glslEsProfile != null)
                return s_glslEsProfile;

            for (int i = 0; i < GlslEsProfileCandidates.Length; i++)
            {
                string name = GlslEsProfileCandidates[i];
                if (GlobalSession.FindProfile(name) != ProfileID.Unknown)
                {
                    s_glslEsProfile = name;
                    return name;
                }
            }

            s_glslEsProfile = GlslEsProfileCandidates[0];
            return s_glslEsProfile;
        }
    }

    private static CompilerOptionEntry[] CreateSpirvBindingNamespaceOptions() =>
    [
        CreateSpirvBindingNamespaceOption(SlangVulkanResourceKind.ConstantBuffer, 0),
        CreateSpirvBindingNamespaceOption(SlangVulkanResourceKind.ShaderResource, 64),
        CreateSpirvBindingNamespaceOption(SlangVulkanResourceKind.Sampler, 128),
        CreateSpirvBindingNamespaceOption(SlangVulkanResourceKind.UnorderedAccess, 192),
    ];

    private static CompilerOptionEntry CreateSpirvBindingNamespaceOption(
        SlangVulkanResourceKind kind,
        int bindingBase) => new()
    {
        Name = CompilerOptionName.VulkanBindShiftAll,
        Value = new CompilerOptionValue
        {
            Kind = CompilerOptionValueKind.Int,
            IntValue0 = (int)kind,
            IntValue1 = bindingBase,
        },
    };

    private static SlangStageCompilation CompileLogicalStage(
        Session logicalSession,
        string source,
        string moduleName,
        string sourcePath,
        string entryPointName,
        SlangShaderStage stage,
        bool includeStructuredElementStride = false)
    {
        try
        {
            using Module logicalModule = logicalSession.LoadModuleFromSourceString(
                $"{moduleName}_logical",
                $"logical/{sourcePath}",
                source,
                out _);
            using EntryPoint logicalEntryPoint = logicalModule.FindAndCheckEntryPoint(entryPointName, stage, out _);
            using ComponentType logicalProgram = logicalSession.CreateCompositeComponentType(
                [logicalModule, logicalEntryPoint],
                out _);
            ShaderStageMask stageMask = stage switch
            {
                SlangShaderStage.Vertex => ShaderStageMask.Vertex,
                SlangShaderStage.Fragment => ShaderStageMask.Fragment,
                SlangShaderStage.Compute => ShaderStageMask.Compute,
                _ => throw new ArgumentOutOfRangeException(nameof(stage), stage, "Unsupported Slang shader stage."),
            };
            SlangStageReflection logicalReflection = RuntimeSlangReflection.ReflectLogical(
                logicalProgram,
                TargetIndex,
                stageMask,
                includeStructuredElementStride: includeStructuredElementStride);
            byte[] bytecode = logicalProgram.GetEntryPointCode(0, TargetIndex, out _).ToArray();
            return new SlangStageCompilation(bytecode, logicalReflection);
        }
        catch (CompilationException ex)
        {
            string stageName = stage switch
            {
                SlangShaderStage.Vertex => "vertex",
                SlangShaderStage.Fragment => "fragment",
                SlangShaderStage.Compute => "compute",
                _ => stage.ToString().ToLowerInvariant(),
            };
            string diagnostics = string.IsNullOrWhiteSpace(ex.Diagnostics.Message)
                ? ex.Message
                : ex.Diagnostics.Message.Trim();
            if (Environment.GetEnvironmentVariable("XENGINE_DUMP_FAILED_SLANG") is string dumpDir && dumpDir.Length > 0)
            {
                System.IO.Directory.CreateDirectory(dumpDir);
                System.IO.File.WriteAllText(
                    System.IO.Path.Combine(dumpDir, $"failed_{stageName}_{sourcePath.Replace('/', '_')}"),
                    source);
            }
            throw new SlangStageCompilationException(
                $"Slang {stageName} compile failed for '{sourcePath}': {diagnostics}",
                ex);
        }
    }

    private static SlangProgramCompilation CompilePhysicalProgram(
        Session physicalSession,
        string vertexSource,
        string fragmentSource,
        int compileId,
        string vertexEntryPointName,
        string fragmentEntryPointName,
        SlangStageReflection logicalVertex,
        SlangStageReflection logicalFragment,
        bool metalPerKindSlots)
    {
        string vertexSourcePath = $"xengine_compile_{compileId}/{VertexSourcePath}";
        string fragmentSourcePath = $"xengine_compile_{compileId}/{FragmentSourcePath}";

        try
        {
            using Module vertexModule = physicalSession.LoadModuleFromSourceString(
                $"xengine_vertex_{compileId}_physical",
                $"physical/{vertexSourcePath}",
                vertexSource,
                out _);
            using EntryPoint vertexEntryPoint = vertexModule.FindAndCheckEntryPoint(
                vertexEntryPointName,
                SlangShaderStage.Vertex,
                out _);
            using Module fragmentModule = physicalSession.LoadModuleFromSourceString(
                $"xengine_fragment_{compileId}_physical",
                $"physical/{fragmentSourcePath}",
                fragmentSource,
                out _);
            using EntryPoint fragmentEntryPoint = fragmentModule.FindAndCheckEntryPoint(
                fragmentEntryPointName,
                SlangShaderStage.Fragment,
                out _);
            using ComponentType physicalProgram = physicalSession.CreateCompositeComponentType(
                [vertexModule, vertexEntryPoint, fragmentModule, fragmentEntryPoint],
                out _);

            byte[] vertexBytecode = physicalProgram.GetEntryPointCode(0, TargetIndex, out _).ToArray();
            byte[] fragmentBytecode = physicalProgram.GetEntryPointCode(1, TargetIndex, out _).ToArray();
            (SlangStageReflection vertexReflection, SlangStageReflection fragmentReflection) =
                RuntimeSlangReflection.AttachPhysicalLayouts(
                    logicalVertex,
                    logicalFragment,
                    physicalProgram,
                    TargetIndex,
                    metalPerKindSlots);
            return new SlangProgramCompilation(
                vertexBytecode,
                fragmentBytecode,
                vertexReflection,
                fragmentReflection);
        }
        catch (CompilationException ex)
        {
            string diagnostics = string.IsNullOrWhiteSpace(ex.Diagnostics.Message)
                ? ex.Message
                : ex.Diagnostics.Message.Trim();
            if (Environment.GetEnvironmentVariable("XENGINE_DUMP_FAILED_SLANG") is string programDumpDir && programDumpDir.Length > 0)
            {
                System.IO.Directory.CreateDirectory(programDumpDir);
                System.IO.File.WriteAllText(
                    System.IO.Path.Combine(programDumpDir, $"failed_program_{compileId}_vertex.slang"),
                    vertexSource);
                System.IO.File.WriteAllText(
                    System.IO.Path.Combine(programDumpDir, $"failed_program_{compileId}_fragment.slang"),
                    fragmentSource);
            }
            throw new SlangStageCompilationException(
                $"Slang program compile failed for '{vertexSourcePath}' and '{fragmentSourcePath}': {diagnostics}",
                ex);
        }
    }

    private static SlangStageCompilation CompilePhysicalCompute(
        Session physicalSession,
        string computeSource,
        int compileId,
        string computeEntryPointName,
        bool metalPerKindSlots,
        ShaderBindingLayout logicalLayout)
    {
        string computeSourcePath = $"xengine_compile_{compileId}/{ComputeSourcePath}";
        try
        {
            using Module computeModule = physicalSession.LoadModuleFromSourceString(
                $"xengine_compute_{compileId}_physical",
                $"physical/{computeSourcePath}",
                computeSource,
                out _);
            using EntryPoint computeEntryPoint = computeModule.FindAndCheckEntryPoint(
                computeEntryPointName,
                SlangShaderStage.Compute,
                out _);
            using ComponentType physicalProgram = physicalSession.CreateCompositeComponentType(
                [computeModule, computeEntryPoint],
                out _);
            byte[] bytecode = physicalProgram.GetEntryPointCode(0, TargetIndex, out _).ToArray();
            SlangStageReflection reflection;
            if (metalPerKindSlots)
            {
                reflection = new SlangStageReflection(
                    RuntimeSlangReflection.AttachPhysicalLayout(
                        logicalLayout,
                        physicalProgram,
                        TargetIndex,
                        ShaderStageMask.Compute,
                        metalPerKindSlots: true),
                    new ShaderVertexInputLayout());
            }
            else
            {
                SlangStageReflection rawPhysical = RuntimeSlangReflection.ReflectLogical(
                    physicalProgram,
                    TargetIndex,
                    ShaderStageMask.Compute);
                bool allSetZero = AllBindingsInSpaceZero(rawPhysical.BindingLayout);
                reflection = allSetZero
                    ? new SlangStageReflection(
                        RuntimeSlangReflection.AttachPhysicalLayout(
                            logicalLayout,
                            physicalProgram,
                            TargetIndex,
                            ShaderStageMask.Compute,
                            metalPerKindSlots: false),
                        new ShaderVertexInputLayout())
                    : rawPhysical;
            }
            return new SlangStageCompilation(bytecode, reflection);
        }
        catch (CompilationException ex)
        {
            string diagnostics = string.IsNullOrWhiteSpace(ex.Diagnostics.Message)
                ? ex.Message
                : ex.Diagnostics.Message.Trim();
            throw new SlangStageCompilationException(
                $"Slang compute compile failed for '{computeSourcePath}': {diagnostics}",
                ex);
        }
    }

    private static bool AllBindingsInSpaceZero(ShaderBindingLayout layout)
    {
        for (int i = 0; i < layout.Buffers.Length; i++)
            if (layout.Buffers[i].Space != 0) return false;
        for (int i = 0; i < layout.Textures.Length; i++)
            if (layout.Textures[i].Space != 0) return false;
        for (int i = 0; i < layout.Samplers.Length; i++)
            if (layout.Samplers[i].Space != 0) return false;
        return true;
    }

    private static string CreatePreprocessorPreamble(
        IReadOnlyDictionary<string, bool>? keywords,
        IReadOnlyList<string>? extraDefines)
    {
        int capacity = (keywords?.Count ?? 0) + (extraDefines?.Count ?? 0);
        if (capacity == 0)
            return string.Empty;

        var names = new HashSet<string>(StringComparer.Ordinal);
        var preamble = new System.Text.StringBuilder(capacity * 24);

        if (keywords != null)
        {
            foreach ((string name, bool enabled) in keywords)
            {
                if (enabled && names.Add(name))
                    preamble.Append("#define ").Append(name).Append(" 1\n");
            }
        }

        if (extraDefines != null)
        {
            for (int i = 0; i < extraDefines.Count; i++)
            {
                string name = extraDefines[i];
                if (!string.IsNullOrWhiteSpace(name) && names.Add(name))
                    preamble.Append("#define ").Append(name).Append(" 1\n");
            }
        }

        return preamble.ToString();
    }

    private static (uint X, uint Y, uint Z) ParseComputeThreads(string? source)
    {
        if (string.IsNullOrEmpty(source))
            return (8, 8, 1);
        int marker = source.IndexOf("numthreads", StringComparison.OrdinalIgnoreCase);
        if (marker < 0)
            return (8, 8, 1);
        int open = source.IndexOf('(', marker);
        int close = open < 0 ? -1 : source.IndexOf(')', open + 1);
        if (open < 0 || close < 0)
            return (8, 8, 1);
        ReadOnlySpan<char> args = source.AsSpan(open + 1, close - open - 1);
        uint[] values = [8, 8, 1];
        int valueIndex = 0, position = 0;
        while (position < args.Length && valueIndex < 3)
        {
            while (position < args.Length && (args[position] == ' ' || args[position] == '\t' || args[position] == ',')) position++;
            int start = position;
            while (position < args.Length && args[position] >= '0' && args[position] <= '9') position++;
            if (start == position) break;
            if (uint.TryParse(args[start..position], out uint parsed) && parsed > 0) values[valueIndex++] = parsed;
            else break;
        }
        return (values[0], values[1], values[2]);
    }

    private sealed class SlangStageCompilationException(string message, Exception innerException)
        : Exception(message, innerException);

    private readonly record struct SlangStageCompilation(
        byte[] Bytecode,
        SlangStageReflection Reflection);

    private readonly record struct SlangProgramCompilation(
        byte[] VertexBytecode,
        byte[] FragmentBytecode,
        SlangStageReflection VertexReflection,
        SlangStageReflection FragmentReflection);

    private enum SlangVulkanResourceKind
    {
        UnorderedAccess,
        Sampler,
        ShaderResource,
        ConstantBuffer,
    }
}
