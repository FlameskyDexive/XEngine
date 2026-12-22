// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Runtime.InteropServices;

using BenchmarkDotNet.Attributes;

using XEngine.Runtime.RHI;
using XEngine.Runtime.RHI.Shaders;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

using GenericUniformOpKind = XEngine.Runtime.Rendering.GenericMaterialUniformPacking.GenericUniformOpKind;

namespace XEngine.Runtime.Benchmarks;

/// <summary>
/// Measures the generic reflection-driven cbuffer packer (<see cref="GenericMaterialUniformPacking"/>)
/// against the hand-written fast-path packer for the built-in Standard shader (the engine still
/// ships Standard as a fast path). The generic path is the fallback for game-owned shaders (e.g.
/// Zonezero/Toon), so it is expected to be slower than the hand-written fast path; the pass/fail
/// line is <b>zero steady-state allocation</b> (MemoryDiagnoser), and timing is recorded for the
/// evidence document.
/// </summary>
[MemoryDiagnoser]
public class MaterialUniformPackingBenchmarks
{
    private Resources.Shader _standardShader = null!;
    private PropertyState _properties = null!;
    private GenericMaterialUniformPacking.GenericUniformOp[] _toonPlan = null!;
    private GenericMaterialUniformPacking.GenericUniformOp[] _standardPlan = null!;
    private byte[] _toonScratch = null!;
    private byte[] _standardScratch = null!;

    [GlobalSetup]
    public void Setup()
    {
        _standardShader = Resources.Shader.LoadDefault(Resources.DefaultShader.Standard);
        _properties = new PropertyState();
        _properties.SetColor("_MainColor", new Color(0.8f, 0.8f, 0.8f, 0f));
        _properties.SetFloat("_AlphaCutoff", 0.5f);

        // The Toon plan mirrors the former hand-written 336B layout (now a game-owned shader
        // packed only through the generic fallback). The Standard plan mirrors the built-in
        // StandardMaterialUniformsData layout.
        _toonPlan = BuildToonPlan();
        _toonScratch = new byte[336];
        _standardPlan = BuildStandardPlan();
        _standardScratch = new byte[Marshal.SizeOf<StandardMaterialUniformsData>()];
    }

    [Benchmark(Baseline = true)]
    public void PackStandard_HandWritten()
    {
        _ = MaterialUniformPacking.PackStandard(_properties, _standardShader);
    }

    [Benchmark]
    public void PackStandard_Generic()
    {
        GenericMaterialUniformPacking.Pack(_standardPlan, _properties, _standardShader, _standardScratch);
    }

    [Benchmark]
    public void PackToon_Generic()
    {
        // Game-owned 336B layout — generic fallback only (no hand-written fast path anymore).
        GenericMaterialUniformPacking.Pack(_toonPlan, _properties, _standardShader, _toonScratch);
    }

    // The plans below mirror the field layout of the (former) hand-written structs exactly, so the
    // benchmark measures the hot pack loop, not reflection (plans are pre-compiled in production).

    private static GenericMaterialUniformPacking.GenericUniformOp[] BuildToonPlan()
    {
        return BuildPlan(
            ("_Tiling", 0, GenericUniformOpKind.Vec2),
            ("_Offset", 8, GenericUniformOpKind.Vec2),
            ("_MainColor", 16, GenericUniformOpKind.Vec4),
            ("_Ambient", 32, GenericUniformOpKind.Vec4),
            ("_GColor1", 48, GenericUniformOpKind.Vec4),
            ("_GColor2", 64, GenericUniformOpKind.Vec4),
            ("_MainLightMidPoint", 80, GenericUniformOpKind.Float),
            ("_MainLightSmoothness", 84, GenericUniformOpKind.Float),
            ("_ReceiveShadowsEnabled", 88, GenericUniformOpKind.Float),
            ("_MainShadowsPower", 92, GenericUniformOpKind.Float),
            ("_ShadowSmoothness", 96, GenericUniformOpKind.Float),
            ("_OcclusionPower", 100, GenericUniformOpKind.Float),
            ("_AdditionalLightsEnabled", 104, GenericUniformOpKind.Float),
            ("_AdditionalLightsMidPoint", 108, GenericUniformOpKind.Float),
            ("_AdditionalLightsSmoothness", 112, GenericUniformOpKind.Float),
            ("_AdditionalLightShadows", 116, GenericUniformOpKind.Float),
            ("_AdditionalShadowsPower", 120, GenericUniformOpKind.Float),
            ("_GradientEnabled", 124, GenericUniformOpKind.Float),
            ("_GradientMultiplier", 128, GenericUniformOpKind.Float),
            ("_GradientOffset", 132, GenericUniformOpKind.Float),
            ("_InverseColors", 136, GenericUniformOpKind.Float),
            ("_GradientDirection", 140, GenericUniformOpKind.Float),
            ("_AlphaCutoff", 144, GenericUniformOpKind.Float),
            ("_RimColor", 160, GenericUniformOpKind.Vec4),
            ("_EmissionColor", 176, GenericUniformOpKind.Vec4),
            ("_SpecularTint", 192, GenericUniformOpKind.Vec4),
            ("_SpecularTextureColor", 208, GenericUniformOpKind.Vec4),
            ("_RimEnabled", 224, GenericUniformOpKind.Float),
            ("_RimMidPoint", 228, GenericUniformOpKind.Float),
            ("_RimSmoothness", 232, GenericUniformOpKind.Float),
            ("_DynamicRemap", 236, GenericUniformOpKind.Float),
            ("_RimHideOnShadow", 240, GenericUniformOpKind.Float),
            ("_MainLightSpecular", 244, GenericUniformOpKind.Float),
            ("_AdditionalLightsSpecular", 248, GenericUniformOpKind.Float),
            ("_SpecularMapPower", 252, GenericUniformOpKind.Float),
            ("_SpecularMidPoint", 256, GenericUniformOpKind.Float),
            ("_SpecularSmoothness", 260, GenericUniformOpKind.Float),
            ("_SpecularCustomizeEnabled", 264, GenericUniformOpKind.Float),
            ("_SpecularHideOnShadows", 268, GenericUniformOpKind.Float),
            ("_Emission", 272, GenericUniformOpKind.Float),
            ("_IsFace", 276, GenericUniformOpKind.Float),
            ("_ShrinkSize", 280, GenericUniformOpKind.Float),
            ("_FaceX", 288, GenericUniformOpKind.Vec4),
            ("_FaceY", 304, GenericUniformOpKind.Vec4),
            ("_FaceZ", 320, GenericUniformOpKind.Vec4));
    }

    private static GenericMaterialUniformPacking.GenericUniformOp[] BuildStandardPlan()
    {
        return BuildPlan(
            ("_Tiling", 0, GenericUniformOpKind.Vec2),
            ("_Offset", 8, GenericUniformOpKind.Vec2),
            ("_MainColor", 16, GenericUniformOpKind.Vec4),
            ("_EmissionIntensity", 32, GenericUniformOpKind.Float),
            ("_AlphaCutoff", 36, GenericUniformOpKind.Float),
            ("_Parallax", 40, GenericUniformOpKind.Float),
            ("_ParallaxSteps", 44, GenericUniformOpKind.Int),
            ("_TranslucencyStrength", 48, GenericUniformOpKind.Float),
            ("_ScatteringPower", 52, GenericUniformOpKind.Float),
            ("_ScatteringDistortion", 56, GenericUniformOpKind.Float),
            ("_ScatteringScale", 60, GenericUniformOpKind.Float));
    }

    private static GenericMaterialUniformPacking.GenericUniformOp[] BuildPlan(
        params (string Name, int Offset, GenericMaterialUniformPacking.GenericUniformOpKind Kind)[] fields)
    {
        GenericMaterialUniformPacking.GenericUniformOp[] plan =
            new GenericMaterialUniformPacking.GenericUniformOp[fields.Length];
        for (int i = 0; i < fields.Length; i++)
        {
            (string name, int offset, GenericMaterialUniformPacking.GenericUniformOpKind kind) = fields[i];
            plan[i] = new GenericMaterialUniformPacking.GenericUniformOp(name, offset, kind, default, default);
        }
        return plan;
    }
}
