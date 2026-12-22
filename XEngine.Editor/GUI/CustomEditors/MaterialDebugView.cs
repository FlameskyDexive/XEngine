// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Runtime.Rendering.Shaders;

namespace XEngine.Editor.Inspector;

/// <summary>
/// The material Inspector's Debug mode, after Unity's: every shader property by its reference name, the
/// hidden ones included, followed by the shader's keywords. The choice is per material and lasts for the
/// editor session, like Unity's Inspector mode.
/// </summary>
internal static class MaterialDebugView
{
    // Keyed by instance: a material that was never imported has no GUID to key by.
    private static readonly ConditionalWeakTable<Material, object> s_materials = new();
    private static readonly object s_flag = new();

    internal static bool IsDebug(Material material) => s_materials.TryGetValue(material, out _);

    internal static void SetDebug(Material material, bool debug)
    {
        if (debug) s_materials.AddOrUpdate(material, s_flag);
        else s_materials.Remove(material);
    }

    internal static void ResetForTests() => s_materials.Clear();

    /// <summary>The keywords a user can switch for this material: the ones its shader properties name
    /// (Toggle, KeywordEnum) and the ones the material already carries.</summary>
    internal static List<string> Keywords(Material material)
    {
        var keywords = new SortedSet<string>(StringComparer.Ordinal);
        var shader = material.Shader;
        if (shader != null)
        {
            foreach (ShaderProperty property in shader.Properties)
            {
                if (ShaderPropertyAttributes.GetDrawerKind(property) is ShaderPropertyDrawerKind.Toggle
                    or ShaderPropertyDrawerKind.ToggleOff)
                {
                    string? keyword = ShaderPropertyAttributes.GetToggleKeyword(property, out _);
                    if (keyword != null) keywords.Add(keyword);
                }
                else if (ShaderPropertyAttributes.GetDrawerKind(property) == ShaderPropertyDrawerKind.KeywordEnum
                    && ShaderPropertyAttributes.TryGetEnumOptions(property, out var options))
                {
                    for (int i = 0; i < options.Count; i++)
                        keywords.Add(ShaderPropertyAttributes.GetKeywordEnumKeyword(property.Name, options[i].Label));
                }
            }
        }
        foreach (string keyword in material._userKeywords) keywords.Add(keyword);
        return [.. keywords];
    }

    internal static void Draw(Paper paper, string id, Material material, Action onChanged)
    {
        var shader = material.Shader;
        if (shader == null) return;

        foreach (ShaderProperty property in shader.Properties)
            MaterialPropertyDrawer.DrawDebugProperty(paper, $"{id}_dbg_{property.Name}", material, property, onChanged);

        List<string> keywords = Keywords(material);
        if (keywords.Count == 0) return;
        MaterialPropertyRows.Header(paper, $"{id}_dbg_keywords", "Keywords");
        for (int i = 0; i < keywords.Count; i++)
        {
            string keyword = keywords[i];
            MaterialPropertyRows.LabelField(paper, $"{id}_kw_{i}", keyword, () =>
                Origami.Checkbox(paper, $"{id}_kw_{i}_v", material.IsKeywordEnabled(keyword), on =>
                {
                    // Persisted like the Toggle drawers do, so the choice survives a save; one undo step.
                    MaterialFieldsEdit.Change(material, "Keywords", m =>
                    {
                        if (on) m.EnableKeyword(keyword);
                        else m.DisableKeyword(keyword);
                    }, []);
                    onChanged();
                }).NoLabel().Show());
        }
    }
}
