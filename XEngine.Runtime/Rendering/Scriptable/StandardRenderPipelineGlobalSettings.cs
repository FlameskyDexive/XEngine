// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

namespace XEngine.Runtime.Rendering;

/// <summary>
/// Project-level Standard pipeline global settings, seeded at Assets root by the project template
/// and referenced from Graphics.yaml.
/// Concentrates the shader-variant stripping switches consulted at player-build collect time;
/// a missing/unassigned asset keeps every engine default behavior identical (legacy projects
/// strip exactly as before). No CreateAssetMenu on purpose — it is only created via the
/// template/package, never by hand.
/// </summary>
public sealed class StandardRenderPipelineGlobalSettings : ScriptableObject
{
    /// <summary>False skips shader-variant collection for player builds entirely.</summary>
    public bool ExportShaderVariants = true;

    /// <summary>False keeps every shader and keyword during collection.</summary>
    public bool StripUnusedVariants = true;

    /// <summary>
    /// Strip debug-only shader variants. Recorded for legacy
    /// serialization parity; XEngine debug views are uniform branches, not variants, so no
    /// stripping branch exists yet.
    /// </summary>
    public bool StripDebugVariants = true;

    /// <summary>
    /// Strip unused post-processing variants.
    /// Recorded for parity; XEngine post-processing is effect-driven (no PP shader variants),
    /// so no stripping branch exists yet.
    /// </summary>
    public bool StripUnusedPostProcessingVariants;

    /// <summary>
    /// False keeps 2D renderer shaders (SpriteLit / Light2D / Shadow2D) even when no Renderer2D
    /// is active (default off). A missing settings asset keeps
    /// the pre-settings behavior: strip by the Renderer2D feature mask.
    /// </summary>
    public bool Strip2DUnusedVariants;

    /// <summary>0 = silent, 1 = summary, 2 = per stripped shader, 3 = per stripped keyword set.</summary>
    public int ShaderVariantLogLevel;

    /// <summary>
    /// Runtime cache of the project-assigned settings (Graphics.yaml → GraphicsSettings /
    /// PlayerSettingsLoader). Null until a project wires one, or after it clears the reference.
    /// </summary>
    internal static StandardRenderPipelineGlobalSettings? Active { get; set; }

    public override void OnValidate()
    {
        if (ShaderVariantLogLevel < 0) ShaderVariantLogLevel = 0;
        if (ShaderVariantLogLevel > 3) ShaderVariantLogLevel = 3;
    }
}
