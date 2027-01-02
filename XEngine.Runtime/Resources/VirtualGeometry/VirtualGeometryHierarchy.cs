// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Vector;

namespace XEngine.Runtime.VirtualGeometry;

/// <summary>
/// Runtime traversal bounds shared by the CPU and compute selectors. Baked clusters describe
/// the simplified surface itself. That surface may be smaller than its children, and a
/// submesh may stop simplifying before the others. Preserve all roots and enclose all child
/// spheres so a rejected parent cannot hide a visible descendant. Child and parent have
/// monotonic projected error when tested at the nearest point of their respective spheres.
/// </summary>
internal sealed class VirtualGeometryHierarchy
{
    internal readonly int[] Parent;
    internal readonly int[] Roots;
    internal readonly Float4[] Sphere;
    internal readonly float[] Error;

    internal VirtualGeometryHierarchy(VirtualGeometryData data)
    {
        var clusters = data.Clusters;
        Parent = new int[clusters.Length];
        Array.Fill(Parent, -1);
        Sphere = new Float4[clusters.Length];
        Error = new float[clusters.Length];
        for (int i = 0; i < clusters.Length; i++)
        {
            ref readonly var c = ref clusters[i];
            Sphere[i] = new Float4(c.Bounds.Center, Float3.Length(c.Bounds.Size) * 0.5f);
            Error[i] = c.ChildGroupsCount == 0 ? 0f : c.Error;
        }
        int rootCount = clusters.Length;
        // The baked group stream is ordered finest-to-coarsest.
        foreach (ref readonly var group in data.Groups.AsSpan())
        {
            int p = group.ParentCluster;
            for (int c = group.ClusterStart; c < group.ClusterStart + group.ClusterCount; c++)
            {
                if ((uint)p >= (uint)clusters.Length || c >= p || Parent[c] != -1)
                    throw new InvalidOperationException("Virtual geometry requires an ordered cluster tree.");
                Parent[c] = p;
                rootCount--;
                Error[p] = Math.Max(Error[p], Error[c]);
                Float4 a = Sphere[p], b = Sphere[c];
                Float3 delta = b.XYZ - a.XYZ;
                float distance = Float3.Length(delta);
                if (distance + b.W <= a.W) continue;
                if (distance + a.W <= b.W) Sphere[p] = b;
                else
                {
                    float r = (distance + a.W + b.W) * 0.5f;
                    Sphere[p] = new Float4(a.XYZ + delta * ((r - a.W) / distance), r);
                }
            }
        }
        Roots = new int[rootCount];
        int n = 0;
        for (int i = 0; i < Parent.Length; i++)
            if (Parent[i] < 0) Roots[n++] = i;
    }
}
