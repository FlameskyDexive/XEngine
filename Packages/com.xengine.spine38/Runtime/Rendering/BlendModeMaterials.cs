using System;

using Spine;

using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Spine38;

/// <summary>
/// Per-blend-mode material overrides for Spine 3.8 slots (<see cref="BlendMode.Additive"/>,
/// <see cref="BlendMode.Multiply"/>, <see cref="BlendMode.Screen"/>), matching spine-unity 3.8
/// <c>BlendModeMaterials</c>.
/// </summary>
[Serializable]
public sealed class BlendModeMaterials
{
    /// <summary>When true, Additive slots split into an Additive-material batch instead of single-pass PMA.</summary>
    public bool ApplyAdditiveMaterial = true;

    /// <summary>Optional custom material for <see cref="BlendMode.Additive"/> slots. Falls back to <c>Spine/SkeletonAdditive</c>.</summary>
    public AssetRef<Material> AdditiveMaterial;

    /// <summary>Optional custom material for <see cref="BlendMode.Multiply"/> slots. Falls back to <c>Spine/SkeletonMultiply</c>.</summary>
    public AssetRef<Material> MultiplyMaterial;

    /// <summary>Optional custom material for <see cref="BlendMode.Screen"/> slots. Falls back to <c>Spine/SkeletonScreen</c>.</summary>
    public AssetRef<Material> ScreenMaterial;

    public Material? ResolveForBlendMode(BlendMode blendMode)
    {
        switch (blendMode)
        {
            case BlendMode.Additive:
                if (!ApplyAdditiveMaterial)
                    return null;
                return AdditiveMaterial.Res ?? SpineShaderLibrary.ResolveAdditiveMaterial();

            case BlendMode.Multiply:
                return MultiplyMaterial.Res ?? SpineShaderLibrary.ResolveMultiplyMaterial();

            case BlendMode.Screen:
                return ScreenMaterial.Res ?? SpineShaderLibrary.ResolveScreenMaterial();

            default:
                return null;
        }
    }
}
