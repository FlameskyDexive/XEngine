using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Spine38;

/// <summary>
/// Overrides the <see cref="Material"/> of a specific Spine submesh batch index on an ancestor
/// <see cref="SkeletonRenderer"/> (spine-unity 3.8 <c>SkeletonUtilitySubmeshRenderer</c> parity).
/// </summary>
[AddComponentMenu("Spine 3.8/Skeleton Utility Submesh Renderer")]
public sealed class SkeletonUtilitySubmeshRenderer : MonoBehaviour
{
    public SkeletonRenderer? SkeletonRenderer;
    public int SubmeshIndex;
    public AssetRef<Material> Material;

    public override void OnEnable() => ApplyOverride();

    public override void OnValidate()
    {
        if (Enabled)
            ApplyOverride();
    }

    public override void OnDisable()
    {
        SkeletonRenderer?.SetSubmeshMaterialOverride(SubmeshIndex, null);
    }

    public void ApplyOverride()
    {
        SkeletonRenderer ??= GetComponentInParent<SkeletonRenderer>();
        if (SkeletonRenderer == null)
            return;

        SkeletonRenderer.SetSubmeshMaterialOverride(SubmeshIndex, Material.Res);
    }
}
