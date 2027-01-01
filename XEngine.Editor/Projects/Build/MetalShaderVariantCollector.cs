// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Runtime.Rendering;
using XEngine.Runtime.Rendering.Shaders;
using XEngine.Runtime.RHI;
using XEngine.Runtime.RHI.Shaders;

namespace XEngine.Editor.Build;

/// <summary>
/// iOS / Metal facade over the shared variant collector. Discovery (materials, mesh layout,
/// pipeline keywords) is identical to Vulkan; descriptors stamp <see cref="GraphicsBackend.Metal"/>
/// and the Slang <c>metal</c> profile.
/// </summary>
internal static class MetalShaderVariantCollector
{
    internal const string TargetEnvironment = VulkanShaderVariantCollector.MetalTargetEnvironment;

    internal static VulkanShaderVariantCollection Collect(
        IEnumerable<VulkanShaderVariantRoot> roots,
        ShaderVariantStripper? stripper = null) =>
        VulkanShaderVariantCollector.Collect(roots, stripper, GraphicsBackend.Metal);

    internal static IReadOnlyList<ShaderArtifactBuildSelection> CreateArtifactSelections(
        VulkanShaderVariantCollection collection,
        ShaderTargetEnvironment targetEnvironment = ShaderTargetEnvironment.Default)
    {
        IReadOnlyList<ShaderArtifactBuildSelection> selections =
            VulkanShaderVariantCollector.CreateArtifactSelections(collection, targetEnvironment);
        if (targetEnvironment != ShaderTargetEnvironment.IOSSimulator)
            return selections;

        // Apple's iOS Simulator SDK does not support hardware ray tracing (acceleration_structure /
        // intersection_query); keep the compute BVH fallback variant instead.
        var filtered = new List<ShaderArtifactBuildSelection>(selections.Count);
        for (int i = 0; i < selections.Count; i++)
        {
            ShaderArtifactBuildSelection selection = selections[i];
            if (!string.IsNullOrEmpty(selection.VariantKey)
                && selection.VariantKey.Contains("XENGINE_RT_HARDWARE", StringComparison.Ordinal))
                continue;
            filtered.Add(selection);
        }
        return filtered.AsReadOnly();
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
            GraphicsBackend.Metal);
}
