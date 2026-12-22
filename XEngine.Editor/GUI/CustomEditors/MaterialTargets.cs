// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.
using System;
using System.Collections.Generic;

using XEngine.Runtime.Resources;

namespace XEngine.Editor.Inspector;

/// <summary>
/// Several materials selected together, as the targets of Unity's <c>MaterialEditor</c> (which is
/// <c>CanEditMultipleObjects</c>): values are read from the first one and reported as mixed when
/// another differs, and every change is made on all of them.
/// </summary>
internal static class MaterialTargets
{
    /// <summary>Unity's <c>targetTitle</c> for a multi-selection: "2 Materials".</summary>
    internal static string Title(IReadOnlyList<Material> materials) => $"{materials.Count} Materials";

    /// <summary>The name of a step on all of them: Unity's "Modify &lt;displayName&gt; of 2 Materials".</summary>
    internal static string StepName(string verb, string label, IReadOnlyList<Material> materials)
        => MaterialFieldsEdit.StepName(verb, label, materials);

    /// <summary>True when the list stands for a multi-selection.</summary>
    internal static bool Many(IReadOnlyList<Material>? targets) => targets is { Count: > 1 };

    /// <summary>Unity's <c>hasMixedValue</c>: another material differs from the first one.</summary>
    internal static bool Mixed(IReadOnlyList<Material>? targets, Func<Material, bool> differs)
    {
        if (targets is not { Count: > 1 }) return false;
        for (int i = 1; i < targets.Count; i++)
            if (differs(targets[i])) return true;
        return false;
    }

    /// <summary>Unity's <c>HasMultipleMixedShaderValues</c>: then the Shader field shows a mixed value
    /// and the Inspector draws no property at all.</summary>
    internal static bool MixedShaders(IReadOnlyList<Material>? targets)
    {
        if (targets is not { Count: > 1 }) return false;
        var first = targets[0].Shader;
        return Mixed(targets, m => !ReferenceEquals(m.Shader, first));
    }
}
