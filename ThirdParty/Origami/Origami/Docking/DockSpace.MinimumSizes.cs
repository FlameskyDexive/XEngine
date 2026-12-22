using System;
using System.Collections.Generic;
using XEngine.Vector;

namespace XEngine.OrigamiUI;

public partial class DockSpace
{
    private readonly Dictionary<DockNode, Float2> _nodeMinimumSizes = new();

    /// <summary>Minimum logical root extent, including tab bars and splitters. Floating windows are independent.</summary>
    public Float2 MeasureMinimumSize(float splitterSize)
        => MeasureNodeMinimum(Root, ValidMinimum(splitterSize), null);

    private void RefreshMinimumSizes(float splitterSize)
    {
        _nodeMinimumSizes.Clear();
        MeasureNodeMinimum(Root, ValidMinimum(splitterSize), _nodeMinimumSizes);
        for (int i = 0; i < FloatingWindows.Count; i++)
            MeasureNodeMinimum(FloatingWindows[i].Node, ValidMinimum(splitterSize), _nodeMinimumSizes);
    }

    private static float ValidMinimum(float value) => float.IsFinite(value) && value > 0 ? value : 0;

    private static Float2 MeasureNodeMinimum(DockNode? node, float splitterSize, Dictionary<DockNode, Float2>? cache)
    {
        if (node == null) return Float2.Zero;
        Float2 minimum;
        if (node.IsLeaf)
        {
            minimum = Float2.Zero;
            var tabs = node.Tabs!;
            for (int i = 0; i < tabs.Count; i++)
            {
                if (!tabs[i].IsOpen) continue;
                Float2 size = tabs[i].MinimumSize;
                minimum.X = MathF.Max(minimum.X, ValidMinimum(size.X));
                minimum.Y = MathF.Max(minimum.Y, ValidMinimum(size.Y));
            }
        }
        else
        {
            Float2 a = MeasureNodeMinimum(node.ChildA, splitterSize, cache);
            Float2 b = MeasureNodeMinimum(node.ChildB, splitterSize, cache);
            // A legacy all-zero subtree remains unconstrained, including nested splitters.
            if (a.X == 0 && a.Y == 0 && b.X == 0 && b.Y == 0) minimum = Float2.Zero;
            else minimum = node.Direction == SplitDirection.Horizontal
                ? new Float2(a.X + b.X + splitterSize, MathF.Max(a.Y, b.Y))
                : new Float2(MathF.Max(a.X, b.X), a.Y + b.Y + splitterSize);
        }
        if (cache != null) cache[node] = minimum;
        return minimum;
    }

    private Float2 NodeMinimum(DockNode? node)
        => node != null && _nodeMinimumSizes.TryGetValue(node, out var minimum) ? minimum : Float2.Zero;

    private bool HasAxisMinimum(DockNode node, bool horizontal)
    {
        var a = NodeMinimum(node.ChildA); var b = NodeMinimum(node.ChildB);
        return horizontal ? a.X > 0 || b.X > 0 : a.Y > 0 || b.Y > 0;
    }

    private float ConstrainedExtent(DockNode node, float available, float ratio, bool horizontal)
    {
        var a = NodeMinimum(node.ChildA); var b = NodeMinimum(node.ChildB);
        float minA = horizontal ? a.X : a.Y, minB = horizontal ? b.X : b.Y;
        // Preserve legacy split ratios for trees without an explicit panel constraint.
        return minA > 0 || minB > 0 ? ClampSplitExtent(available, ratio, minA, minB) : available * ratio;
    }

    internal static float ClampSplitExtent(float available, float ratio, float minA, float minB)
    {
        if (!(available > 0)) return 0;
        minA = ValidMinimum(minA); minB = ValidMinimum(minB);
        double sum = (double)minA + minB;
        if (sum > available) return (float)(available * (minA / sum));
        if (!float.IsFinite(ratio)) ratio = .5f;
        return Math.Clamp(available * ratio, minA, available - minB);
    }

    private Float2 FloatingMinimum(DockNode node)
    {
        Float2 minimum = NodeMinimum(node);
        return new Float2(MathF.Max(MinWindowWidth, minimum.X), MathF.Max(MinWindowHeight, minimum.Y));
    }
}
