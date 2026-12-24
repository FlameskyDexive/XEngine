using XEngine.Runtime;
using XEngine.Runtime.Navigation;

namespace XEngine.AI.Navigation;

/// <summary>Marks a GameObject (and optionally its children) as ignored or area-overridden during bake.</summary>
[AddComponentMenu("AI/NavMesh Modifier")]
[Preserve]
public sealed class NavMeshModifier : MonoBehaviour
{
    public bool IgnoreFromBuild;
    public bool OverrideArea;
    public int Area = NavMeshAreas.Walkable;
    public bool ApplyToChildren = true;

    public static bool ShouldIgnore(GameObject go)
    {
        NavMeshModifier? modifier = FindApplicable(go);
        return modifier != null && modifier.IgnoreFromBuild;
    }

    public static bool TryGetAreaOverride(GameObject go, out int area)
    {
        NavMeshModifier? modifier = FindApplicable(go);
        if (modifier != null && modifier.OverrideArea)
        {
            area = modifier.Area;
            return true;
        }

        area = NavMeshAreas.Walkable;
        return false;
    }

    private static NavMeshModifier? FindApplicable(GameObject go)
    {
        NavMeshModifier? modifier = go.GetComponentInParent<NavMeshModifier>();
        if (modifier == null) return null;
        if (modifier.GameObject == go) return modifier;
        return modifier.ApplyToChildren ? modifier : null;
    }
}
