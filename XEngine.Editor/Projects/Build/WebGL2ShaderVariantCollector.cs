// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Editor.Build.Web;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Rendering.Shaders;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;

namespace XEngine.Editor.Build;

/// <summary>
/// Web / mini-game facade over the shared variant collector. Discovery is identical to Vulkan;
/// descriptors stamp <see cref="GraphicsBackend.WebGL2"/> and the resolved GLSL ES profile.
/// Compute-only passes are skipped because WebGL2 (OpenGL ES 3.0) has no compute stage.
/// </summary>
internal static class WebGL2ShaderVariantCollector
{
    internal const string TargetEnvironment = VulkanShaderVariantCollector.WebGL2TargetEnvironment;

    internal static VulkanShaderVariantCollection Collect(
        IEnumerable<VulkanShaderVariantRoot> roots,
        ShaderVariantStripper? stripper = null) =>
        VulkanShaderVariantCollector.Collect(roots, stripper, GraphicsBackend.WebGL2);

    internal static IReadOnlyList<ShaderArtifactBuildSelection> CreateArtifactSelections(
        VulkanShaderVariantCollection collection,
        WebResolvedFeatureManifest? features = null)
    {
        ArgumentNullException.ThrowIfNull(collection);
        IReadOnlyList<ShaderArtifactBuildSelection> raw = VulkanShaderVariantCollector.CreateArtifactSelections(collection);

        // Index descriptors so we can preserve 100% of explicit scene/material/UI/trace variants
        // while pruning desktop-only multi-compile Cartesian permutations for WebGL2 / MiniGame budgets.
        var descriptorByKey = new Dictionary<(Guid, string, string), VulkanShaderVariantDescriptor>(collection.Descriptors.Count);
        for (int i = 0; i < collection.Descriptors.Count; i++)
        {
            VulkanShaderVariantDescriptor d = collection.Descriptors[i];
            descriptorByKey[(d.ShaderAssetGuid, d.PassName, d.CanonicalKeywordSet)] = d;
        }

        var filtered = new List<ShaderArtifactBuildSelection>(raw.Count);
        for (int i = 0; i < raw.Count; i++)
        {
            ShaderArtifactBuildSelection selection = raw[i];
            if (!IsWebGL2Eligible(selection, descriptorByKey, features))
                continue;
            filtered.Add(selection);
        }
        return filtered;
    }

    private static readonly string[] s_excludedDesktopPassTokens =
    [
        "GBuffer",
        "Deferred",
        "MotionVector",
        "VirtualGeometry",
        "RayTracing",
        "SurfaceCache",
        "Cull",
        "HiZ",
    ];

    private static readonly string[] s_excludedDesktopKeywordTokens =
    [
        "DEFERRED",
        "FORWARD_PLUS",
        "VOLUMETRIC",
        "PROBE_VOLUMES",
        "SCREEN_SPACE_REFLECTIONS",
        "VIRTUAL_GEOMETRY",
        "RAYTRACING",
        "DIRLIGHTMAP",
    ];

    private static readonly string[] s_postProcessPassOrKeywordTokens =
    [
        "Tonemap",
        "Bloom",
        "PostProcess",
        "FXAA",
        "SMAA",
        "VIGNETTE",
        "CHROMATIC_ABERRATION",
        "COLOR_GRADING",
    ];

    private static readonly string[] s_terrainPassOrKeywordTokens =
    [
        "Terrain",
        "TERRAIN_SPLAT",
        "SPLATMAP",
    ];

    private static readonly string[] s_twoDPassOrKeywordTokens =
    [
        "Sprite",
        "Light2D",
        "SHAPE_LIGHT_TYPE",
    ];

    private static readonly string[] s_threeDPassOrKeywordTokens =
    [
        "ShadowCaster",
        "SKINNED",
        "SHADOWS",
        "SHADOW_CASTER",
        "GPU_INSTANCING",
    ];

    private static bool IsWebGL2Eligible(
        ShaderArtifactBuildSelection selection,
        Dictionary<(Guid, string, string), VulkanShaderVariantDescriptor> descriptorByKey,
        WebResolvedFeatureManifest? features)
    {
        for (int i = 0; i < s_excludedDesktopPassTokens.Length; i++)
        {
            if (selection.PassName.Contains(s_excludedDesktopPassTokens[i], StringComparison.OrdinalIgnoreCase))
                return false;
        }

        if (features != null && IsPrunedByFeatureManifest(selection, features))
            return false;

        if (AssetDatabase.Get(selection.ShaderAssetGuid) is Shader shader)
        {
            foreach (ShaderPass pass in shader.Passes)
            {
                if (string.Equals(pass.Name, selection.PassName, StringComparison.Ordinal))
                {
                    if (pass.HasCompute && !pass.HasHlslGraphics)
                        return false;
                    break;
                }
            }
        }

        // Always keep baseline default variant (no keywords).
        if (string.IsNullOrEmpty(selection.VariantKey))
            return true;

        for (int i = 0; i < s_excludedDesktopKeywordTokens.Length; i++)
        {
            if (selection.VariantKey.Contains(s_excludedDesktopKeywordTokens[i], StringComparison.OrdinalIgnoreCase))
                return false;
        }

        // Preserve any variant explicitly requested by a scene, material, UI, or approved trace.
        if (descriptorByKey.TryGetValue((selection.ShaderAssetGuid, selection.PassName, selection.VariantKey), out VulkanShaderVariantDescriptor? descriptor))
        {
            for (int i = 0; i < descriptor.Reasons.Count; i++)
            {
                string reason = descriptor.Reasons[i];
                if (reason.StartsWith("material:", StringComparison.OrdinalIgnoreCase) ||
                    reason.StartsWith("scene:", StringComparison.OrdinalIgnoreCase) ||
                    reason.StartsWith("ui:", StringComparison.OrdinalIgnoreCase) ||
                    reason.StartsWith("trace:", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        // For synthetic fallback permutations on WebGL2 / MiniGames, keep pure mesh-attribute
        // combinations (so dynamically spawned 3D primitives and shadows have Standard variants)
        // plus single-keyword variants so compilation stays fast and within the 20 MiB budget.
        return !selection.VariantKey.Contains(';', StringComparison.Ordinal)
            || IsPureMeshAttributeVariant(selection.VariantKey);
    }

    private static bool IsPrunedByFeatureManifest(
        ShaderArtifactBuildSelection selection,
        WebResolvedFeatureManifest features)
    {
        if (!features.EnablePostProcessing && MatchesAnyToken(selection, s_postProcessPassOrKeywordTokens))
            return true;
        if (!features.EnableTerrain && MatchesAnyToken(selection, s_terrainPassOrKeywordTokens))
            return true;
        if (!features.Enable2D && MatchesAnyToken(selection, s_twoDPassOrKeywordTokens))
            return true;
        if (!features.Enable3D && MatchesAnyToken(selection, s_threeDPassOrKeywordTokens))
            return true;
        return false;
    }

    private static bool MatchesAnyToken(ShaderArtifactBuildSelection selection, string[] tokens)
    {
        for (int i = 0; i < tokens.Length; i++)
        {
            if (selection.PassName.Contains(tokens[i], StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrEmpty(selection.VariantKey) &&
                 selection.VariantKey.Contains(tokens[i], StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsPureMeshAttributeVariant(string variantKey)
    {
        foreach (string token in variantKey.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            if (token is not ("HAS_NORMALS" or "HAS_TANGENTS" or "HAS_UV" or "HAS_UV2" or "HAS_COLORS" or "SKINNED" or "DIRECTIONAL_ONLY" or "GPU_INSTANCING"))
                return false;
        }
        return true;
    }

    internal static VulkanShaderVariantCollection CollectForBuild(
        IEnumerable<Guid> collectedAssets,
        IEnumerable<IVulkanShaderVariantContributor>? contributors = null,
        IEnumerable<ShaderVariantTraceReplay>? traceReplay = null,
        bool includeBuiltInShaders = true,
        ShaderVariantStripper? stripper = null) =>
        VulkanShaderVariantCollector.CollectForBuild(
            collectedAssets,
            contributors,
            traceReplay,
            includeBuiltInShaders,
            stripper,
            GraphicsBackend.WebGL2);
}
