// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Runtime.Rendering;

namespace XEngine.Runtime;

/// <summary>
/// Sorts child 2D renderers (<see cref="SpriteRenderer"/>, <c>TilemapRenderer</c>, Spine
/// skeletons, particles, etc.) as a single atomic unit at the group's <see cref="SortingLayer"/>
/// and <see cref="SortingOrder"/> while preserving each child's relative internal layer/order.
/// </summary>
[AddComponentMenu("Rendering/Sorting Group")]
[ComponentIcon("\uf0c9")]
public sealed class SortingGroup : MonoBehaviour
{
    public int SortingLayer;
    public int SortingOrder;

    public string SortingLayerName
    {
        get => Rendering.SortingLayer.IDToName(SortingLayer);
        set => SortingLayer = Rendering.SortingLayer.NameToID(value);
    }
}

/// <summary>
/// Resolves effective 2D sort layer, order, and <see cref="RenderableSortKey"/>, honoring any
/// enabled ancestor (or self) <see cref="SortingGroup"/> while preserving intra-group relative order.
/// </summary>
public static class SpriteSorting
{
    public static void Resolve(SpriteRenderer renderer, out int sortingLayer, out int sortingOrder)
    {
        if (renderer == null)
        {
            sortingLayer = 0;
            sortingOrder = 0;
            return;
        }

        Resolve(renderer, renderer.SortingLayer, renderer.SortingOrder, out sortingLayer, out sortingOrder);
    }

    public static void Resolve(MonoBehaviour? renderer, int ownSortingLayer, int ownSortingOrder, out int sortingLayer, out int sortingOrder)
    {
        if (renderer == null)
        {
            sortingLayer = ownSortingLayer;
            sortingOrder = ownSortingOrder;
            return;
        }

        SortingGroup? group = FindActiveSortingGroup(renderer);
        if (group != null)
        {
            sortingLayer = group.SortingLayer;
            sortingOrder = group.SortingOrder;
            return;
        }

        sortingLayer = ownSortingLayer;
        sortingOrder = ownSortingOrder;
    }

    /// <summary>
    /// Builds an explicit <see cref="RenderableSortKey"/> for any 2D renderer.
    /// When nested under an active <see cref="SortingGroup"/>, the renderer sorts as part of that
    /// group at the group's layer/order/position, while keeping its own local layer/order internally.
    /// </summary>
    public static RenderableSortKey ResolveSortKey(MonoBehaviour? renderer, int ownSortingLayerId, int ownSortingOrder)
    {
        int ownLayerOrder = SortingLayer.GetLayerValueFromID(ownSortingLayerId);
        if (renderer == null)
            return RenderableSortKey.From2D(ownLayerOrder, ownSortingOrder);

        SortingGroup? group = FindActiveSortingGroup(renderer);
        if (group != null)
        {
            int groupLayerOrder = SortingLayer.GetLayerValueFromID(group.SortingLayer);
            return RenderableSortKey.From2D(
                sortingLayerOrder: groupLayerOrder,
                sortingOrder: group.SortingOrder,
                sortingGroupId: group.InstanceID,
                localSortingLayerOrder: ownLayerOrder,
                localSortingOrder: ownSortingOrder,
                useGroupSortPosition: true,
                groupSortPosition: group.Transform.Position);
        }

        return RenderableSortKey.From2D(ownLayerOrder, ownSortingOrder);
    }

    private static SortingGroup? FindActiveSortingGroup(MonoBehaviour component)
    {
        GameObject? current = component.GameObject;
        while (current != null)
        {
            // GetComponent enumerates the type cache through an interface on a hit.
            // This lookup runs for each sprite and ancestor, once per camera.
            var components = current._components;
            for (int i = 0; i < components.Count; ++i)
            {
                if (components[i] is not SortingGroup group) continue;
                if (!group.IsDisposed && group.Enabled) return group;
                break; // As with GetComponent, only the first group on this object counts.
            }
            current = current.Parent;
        }
        return null;
    }
}
