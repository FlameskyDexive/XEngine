// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Runtime.CompilerServices;

namespace XEngine.Runtime.Rendering;

/// <summary>
/// Echo <c>$type</c> aliases for pipeline classes that were renamed. Data serialized under an
/// earlier name still resolves to the current class:
/// <list type="bullet">
/// <item><description><c>XEngine.Runtime.Rendering.Scriptable.PipelineAsset</c> /
/// <c>...Scriptable.RendererData</c> — the names before the Unity 6.7-aligned rename of the asset
/// classes.</description></item>
/// <item><description><c>Universal*</c> — the names before the pipeline became the Common Render
/// Pipeline.</description></item>
/// <item><description><c>Common*</c> — the names before the pipeline became the Standard Render
/// Pipeline (<see cref="StandardRenderPipeline"/> and its asset, settings, renderer and
/// additional-data classes).</description></item>
/// </list>
/// Both the assembly-qualified and bare-full-name forms are registered because Echo writers have
/// emitted each at different times; misses fall through untouched to the normal resolution chain.
/// Serialized files are never rewritten: old projects keep their <c>$type</c> strings and load
/// through these aliases.
/// </summary>
internal static class PipelineTypeCompat
{
    [ModuleInitializer]
    internal static void RegisterLegacyAliases()
    {
        Alias("XEngine.Runtime.Rendering.Scriptable.PipelineAsset", typeof(StandardRenderPipelineAsset));
        Alias("XEngine.Runtime.Rendering.Scriptable.RendererData", typeof(StandardRenderData));
        Alias("XEngine.Runtime.Rendering.UniversalRenderPipeline", typeof(StandardRenderPipeline));
        Alias("XEngine.Runtime.Rendering.UniversalRenderPipelineAsset", typeof(StandardRenderPipelineAsset));
        Alias("XEngine.Runtime.Rendering.UniversalRenderPipelineGlobalSettings",
            typeof(StandardRenderPipelineGlobalSettings));
        Alias("XEngine.Runtime.Rendering.UniversalRenderData", typeof(StandardRenderData));
        Alias("XEngine.Runtime.UniversalAdditionalCameraData", typeof(StandardAdditionalCameraData));
        Alias("XEngine.Runtime.UniversalAdditionalLightData", typeof(StandardAdditionalLightData));
        Alias("XEngine.Runtime.Rendering.CommonRenderPipeline", typeof(StandardRenderPipeline));
        Alias("XEngine.Runtime.Rendering.CommonRenderPipelineAsset", typeof(StandardRenderPipelineAsset));
        Alias("XEngine.Runtime.Rendering.CommonRenderPipelineGlobalSettings",
            typeof(StandardRenderPipelineGlobalSettings));
        Alias("XEngine.Runtime.Rendering.CommonRenderData", typeof(StandardRenderData));
        Alias("XEngine.Runtime.CommonAdditionalCameraData", typeof(StandardAdditionalCameraData));
        Alias("XEngine.Runtime.CommonAdditionalLightData", typeof(StandardAdditionalLightData));
    }

    /// <summary>Registers both Echo forms of <paramref name="legacyFullName"/> for one current type.</summary>
    private static void Alias(string legacyFullName, Type current)
    {
        string assembly = current.Assembly.GetName().Name ?? string.Empty;
        string target = current.FullName ?? current.Name;
        RuntimeTypeRegistry.RegisterAlias(legacyFullName + ", " + assembly, target + ", " + assembly);
        RuntimeTypeRegistry.RegisterAlias(legacyFullName, target);
    }
}
