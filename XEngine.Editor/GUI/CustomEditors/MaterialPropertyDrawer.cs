// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

using XEngine.Editor.GUI;
using XEngine.Editor.GUI.PropertyEditors;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using XEngine.Runtime.Rendering.Shaders;
using XEngine.Runtime.Resources;
using XEngine.Vector;

using PropertyGridUtils = XEngine.Editor.GUI.PropertyGridUtils;

namespace XEngine.Editor.Inspector;

/// <summary>
/// The material property area, following Unity's <c>MaterialEditor.PropertiesDefaultGUI</c>:
/// properties are split into foldout groups by their <c>[Foldout]</c> markers, and each property
/// draws its decorators (<c>[Header]</c>, <c>[Space]</c>), then the drawer its attributes select
/// (<c>[Toggle]</c>, <c>[Enum]</c>, <c>[Power]</c>…), or the default field for its type.
/// Used by the standalone material Inspector and by a Renderer's embedded material.
/// </summary>
public static class MaterialPropertyDrawer
{
    // Enum option labels are rebuilt from the attribute text; cache them per shader property.
    private static readonly ConditionalWeakTable<ShaderProperty, string[]> s_enumLabels = new();

    /// <summary>The materials an edit in the drawn Inspector applies to, as Unity's MaterialEditor.targets:
    /// null, or several materials selected together. The material handed to the drawers is the first of
    /// them; a value is mixed when another differs, and a change is made on all of them in one step.
    /// It is set only while the properties are drawn: a control's callback runs before that and has to
    /// capture the list itself (<see cref="InScope{T}"/>).</summary>
    [ThreadStatic] internal static IReadOnlyList<Material>? Targets;

    /// <summary>Draws the material as the first of several selected together.</summary>
    internal readonly struct TargetsScope : IDisposable
    {
        private readonly IReadOnlyList<Material>? _previous;

        internal TargetsScope(IReadOnlyList<Material>? targets)
        {
            _previous = Targets;
            Targets = targets;
        }

        public void Dispose() => Targets = _previous;
    }

    /// <summary>True when another selected material differs from the first one, as Unity's
    /// <c>hasMixedValue</c>: the first one's value is shown and the control reports it as mixed.</summary>
    internal static bool MixedValue(Material first, Func<Material, bool> differs)
    {
        if (Targets is not { Count: > 1 } targets) return false;
        for (int i = 1; i < targets.Count; i++)
            if (differs(targets[i])) return true;
        return false;
    }

    private static bool MixedFloat(Material material, ShaderProperty prop)
        => MixedValue(material, m => FloatValue(m, prop) != FloatValue(material, prop));

    private static bool MixedInt(Material material, ShaderProperty prop)
        => MixedValue(material, m => IntValue(m, prop) != IntValue(material, prop));

    /// <summary>True when the materials disagree on the shader property <paramref name="name"/> or, when
    /// they did not set it, on the shader's default for it.</summary>
    internal static bool MixedFloat(Material material, string name)
        => MixedValue(material, m => MaterialSurfaceOptions.Float(m, name) != MaterialSurfaceOptions.Float(material, name));

    /// <summary>Applies a one-step change and records it as a single undo step: on the material, or on every
    /// one of the selected materials it stands for.</summary>
    internal static void Change(Material material, string label, Action<Material> mutation, string[] fields, bool titled = false)
    {
        if (Targets is { Count: > 1 } many) MaterialFieldsEditGroup.Change(many, label, mutation, fields, titled);
        else MaterialFieldsEdit.Change(material, label, mutation, fields, titled);
    }

    internal static void Set(Material material, string label, Action<Material> mutation, string field, bool titled = false)
    {
        if (Targets is { Count: > 1 } many) MaterialFieldsEditGroup.Set(many, label, mutation, field, titled);
        else MaterialFieldsEdit.Set(material, label, mutation, field, titled);
    }

    /// <summary>Wraps a control's change callback so that it runs on the materials that were selected
    /// when the control was drawn. Paper starts a control's change before the Inspector draws again, so
    /// the scope that names the selected materials is not active when the callback runs.</summary>
    internal static Action<T> InScope<T>(Action<T> change)
    {
        var targets = Targets;
        return value =>
        {
            using var scope = new TargetsScope(targets);
            change(value);
        };
    }

    /// <summary>Opens the drag gesture of the material's field for the pointer. The selected materials
    /// come from the drag's start, which Paper reports before the Inspector draws.</summary>
    private static void Open(Paper paper, IReadOnlyList<Material>? targets, Material material, string label, string field)
    {
        if (MaterialTargets.Many(targets)) MaterialFieldsEditGroup.Open(paper, targets!, label, [field], pointer: true);
        else MaterialFieldsEdit.Open(paper, material, label, field, pointer: true);
    }

    /// <summary>Draws every visible property of the material, grouped by <c>[Foldout]</c>.</summary>
    internal static void DrawProperties(Paper paper, string id, Material material, Action? onChanged = null)
    {
        var shader = material.Shader;
        if (shader == null) return;

        List<ShaderPropertyGroup> groups = ShaderPropertyGroups.Resolve(shader.Properties);
        int index = 0;
        for (int g = 0; g < groups.Count; g++)
        {
            ShaderPropertyGroup group = groups[g];
            if (!HasVisibleProperty(material, group.Properties)) continue;

            string groupId = $"{id}_g{index++}";
            if (group.Title == null)
            {
                DrawGroup(paper, groupId, material, group.Properties, onChanged);
            }
            else
            {
                string title = group.Title;
                Origami.Foldout(paper, groupId, title).DefaultExpanded(true)
                    .Body(() => DrawGroup(paper, groupId, material, group.Properties, onChanged));
            }
        }
    }

    private static bool HasVisibleProperty(Material material, List<ShaderProperty> properties)
    {
        for (int i = 0; i < properties.Count; i++)
            if (IsListed(material, properties[i])) return true;
        return false;
    }

    /// <summary>Exclude fields already edited by Surface Options or the main texture rows.</summary>
    private static bool IsListed(Material material, ShaderProperty property)
        => !ShaderPropertyAttributes.IsHidden(property)
            && !(EditorGUI.UsesCompactInspectorStyle && (MaterialSurfaceOptions.IsThreshold(material, property)
                || IsMainTextureTransform(material, property)));

    private static bool IsMainTextureTransform(Material material, ShaderProperty property)
    {
        if (property.PropertyType != ShaderPropertyType.Vector2 || property.Name is not ("_Tiling" or "_Offset")
            || material.TextureScaleField("_MainTex") != "_Tiling" || material.Shader is not { } shader)
            return false;

        // Some ported shaders expose the pair explicitly. Keep it editable when the texture
        // has no transform controls or when the material uses a separate _MainTex_ST.
        foreach (var texture in shader.PropertyArray)
            if (texture.Name == "_MainTex")
                return texture.PropertyType == ShaderPropertyType.Texture2D
                    && !ShaderPropertyAttributes.IsHidden(texture)
                    && !ShaderPropertyAttributes.IsPerRendererData(texture)
                    && ShaderPropertyAttributes.HasScaleOffset(texture);
        return false;
    }

    private static void DrawGroup(Paper paper, string id, Material material, List<ShaderProperty> properties, Action? onChanged)
    {
        for (int i = 0; i < properties.Count; i++)
            DrawProperty(paper, $"{id}_{properties[i].Name}", material, properties[i], onChanged);
    }

    /// <summary>Draws one property with its decorators; hidden properties draw nothing.</summary>
    public static void DrawProperty(Paper paper, string id, Material material, ShaderProperty prop, Action? onChanged = null)
        => DrawProperty(paper, id, material, prop, onChanged, debug: false);

    /// <summary>One property the way Unity's Debug inspector shows it: by reference name, without the
    /// decorators, and whether or not it is hidden.</summary>
    internal static void DrawDebugProperty(Paper paper, string id, Material material, ShaderProperty prop, Action? onChanged)
    {
        s_referenceNames++;
        try { DrawProperty(paper, id, material, prop, onChanged, debug: true); }
        finally { s_referenceNames--; }
    }

    // Depth of DrawDebugProperty calls on the stack; above zero Label() returns the reference name.
    [ThreadStatic] private static int s_referenceNames;

    private static void DrawProperty(Paper paper, string id, Material material, ShaderProperty prop, Action? onChanged, bool debug)
    {
        if (!debug && !IsListed(material, prop)) return;
        if (!EditorGUI.UsesCompactInspectorStyle)
        {
            DrawLegacyProperty(paper, id, material, prop, onChanged);
            return;
        }

        if (!debug && ShaderPropertyAttributes.GetHeader(prop) is string header)
            MaterialPropertyRows.Header(paper, id + "_h", header);
        if (!debug)
        {
            float space = ShaderPropertyAttributes.GetSpace(prop);
            if (space > 0f) MaterialPropertyRows.Space(paper, id + "_s", space);
        }

        // Unity disables PerRendererData properties in the material Inspector.
        using (Origami.BeginReadOnlyScope(ShaderPropertyAttributes.IsPerRendererData(prop)))
        {
            ShaderPropertyDrawerKind kind = ShaderPropertyAttributes.GetDrawerKind(prop);
            if (kind != ShaderPropertyDrawerKind.None && ShaderPropertyAttributes.IsDrawerApplicable(prop, kind))
                DrawDrawer(paper, id, material, prop, kind, onChanged);
            else
                DrawDefaultField(paper, id, material, prop, onChanged);
        }
    }

    /// <summary>One property outside the grouped list, for callers that place properties themselves.</summary>
    public static void DrawPropertyRow(Paper paper, string id, Material material, ShaderProperty prop, Action? onChanged = null)
        => DrawProperty(paper, id, material, prop, onChanged);

    private static void DrawDrawer(Paper paper, string id, Material material, ShaderProperty prop,
        ShaderPropertyDrawerKind kind, Action? onChanged)
    {
        string label = Label(prop);
        switch (kind)
        {
            case ShaderPropertyDrawerKind.Toggle:
            case ShaderPropertyDrawerKind.ToggleOff:
            case ShaderPropertyDrawerKind.ToggleUI:
                DrawToggle(paper, id, label, material, prop, onChanged);
                break;
            case ShaderPropertyDrawerKind.KeywordEnum:
            case ShaderPropertyDrawerKind.Enum:
                if (ShaderPropertyAttributes.TryGetEnumOptions(prop, out IReadOnlyList<ShaderEnumOption> options))
                    DrawEnum(paper, id, label, material, prop, options, onChanged);
                else
                    DrawDefaultField(paper, id, material, prop, onChanged);
                break;
            case ShaderPropertyDrawerKind.PowerSlider:
                DrawSlider(paper, id, label, material, prop, onChanged);
                break;
            case ShaderPropertyDrawerKind.IntRange:
                MaterialPropertyRows.LabelField(paper, id, label, () =>
                    Origami.IntSlider(paper, id + "_v", (int)MathF.Round(FloatValue(material, prop)),
                        v => { material.SetFloat(prop.Name, v); onChanged?.Invoke(); },
                        (int)prop.Range.X, (int)prop.Range.Y).ValueWidth(MaterialPropertyRows.SliderValueWidth)
                        .ShowTooltip(false).Width(UnitValue.Stretch()).Show(), 0f, ShaderPropertyAttributes.GetTooltip(prop));
                break;
        }
    }

    /// <summary>Unity's range slider: the thumb travels the property's range and a value box sits
    /// at its right end. <c>[Power(n)]</c> curves the thumb while the box keeps the real value; when the
    /// selected materials disagree on the value, the thumb shows the first one's and the box is mixed.</summary>
    private static void DrawSlider(Paper paper, string id, string label, Material material, ShaderProperty prop, Action? onChanged)
        => DrawSlider(paper, id, label, material, prop, onChanged, 0f);

    /// <summary>The same slider placed by another block, such as the Threshold under Alpha Clipping.</summary>
    internal static void DrawSlider(Paper paper, string id, string label, Material material, ShaderProperty prop, Action? onChanged, float indent)
    {
        // Typed and scrubbed values in the slider's box edit the property through the same gesture as a drag.
        using var fields = MaterialFieldsEdit.Fields(paper, material, label, prop.Name);
        float min = prop.Range.X, max = prop.Range.Y;
        string? tooltip = ShaderPropertyAttributes.GetTooltip(prop);
        float power = ShaderPropertyAttributes.GetDrawerKind(prop) == ShaderPropertyDrawerKind.PowerSlider
            && ShaderPropertyAttributes.TryGetPower(prop, out float declared) ? MathF.Max(0.01f, declared) : 1f;
        bool mixed = MixedFloat(material, prop);

        if (power == 1f && !mixed)
        {
            MaterialPropertyRows.LabelField(paper, id, label, () =>
                Tracked(Origami.Slider(paper, id + "_v", FloatValue(material, prop),
                    InScope<float>(v => { SetFloat(material, label, prop, v); onChanged?.Invoke(); }), min, max), paper, material, label, prop)
                    .ValueWidth(MaterialPropertyRows.SliderValueWidth).Format("0.##").ShowTooltip(false)
                    .Width(UnitValue.Stretch()).Show(),
                indent, tooltip);
            return;
        }

        float span = max - min;
        float value = FloatValue(material, prop);
        float thumb = MathF.Pow(span <= 0f ? 0f : Math.Clamp((value - min) / span, 0f, 1f), 1f / power);
        MaterialPropertyRows.LabelField(paper, id, label, () =>
        {
            using (paper.Row(id + "_s").Height(MaterialPropertyRows.RowHeight)
                .RowBetween(MaterialPropertyRows.SliderValueGap).Enter())
            {
                Tracked(Origami.Slider(paper, id + "_v", thumb,
                    InScope<float>(t => { SetFloat(material, label, prop, min + MathF.Pow(t, power) * span); onChanged?.Invoke(); }), 0f, 1f), paper, material, label, prop)
                    .ShowValue(false).ShowTooltip(false).Width(UnitValue.Stretch()).Show();
                Origami.NumericField<float>(paper, id + "_nv", value,
                    InScope<float>(v => { SetFloat(material, label, prop, v); onChanged?.Invoke(); }))
                    .MixedValue(mixed).Width(MaterialPropertyRows.SliderValueWidth).Show();
            }
        }, indent, tooltip);
    }

    // Every scalar edit goes through MaterialFieldsEdit: field-only history that survives the reimport a
    // save triggers. A slider reports its drag, so one drag is one undo step; a typed value joins the
    // gesture its control opened and becomes a step when that control is done with it. With several
    // materials selected the gesture is on all of them and the step is one.
    private static void SetFloat(Material material, string label, ShaderProperty prop, float value)
        => Set(material, label, m => m.SetFloat(prop.Name, value), prop.Name);

    private static void SetInt(Material material, string label, ShaderProperty prop, int value)
        => Set(material, label, m => m.SetInt(prop.Name, value), prop.Name);

    private static void SetVector(Material material, string label, ShaderProperty prop, Float2 value)
        => Set(material, label, m => m.SetVector(prop.Name, value), prop.Name);

    private static void SetVector(Material material, string label, ShaderProperty prop, Float3 value)
        => Set(material, label, m => m.SetVector(prop.Name, value), prop.Name);

    private static void SetVector(Material material, string label, ShaderProperty prop, Float4 value)
        => Set(material, label, m => m.SetVector(prop.Name, value), prop.Name);

    private static SliderBuilder<float> Tracked(SliderBuilder<float> slider, Paper paper, Material material, string label, ShaderProperty prop)
    {
        // One drag is one gesture, from the pointer taking the track to releasing it. The selected
        // materials are captured for the drag's start, which Paper reports before the Inspector draws.
        var targets = Targets;
        return slider.OnDragStart(() => Open(paper, targets, material, label, prop.Name))
            .OnDragEnd(() => MaterialFieldsEdit.End(material));
    }

    private static void DrawDefaultField(Paper paper, string id, Material material, ShaderProperty prop, Action? onChanged)
    {
        string label = Label(prop);
        using var fields = MaterialFieldsEdit.Fields(paper, material, label, prop.Name);
        switch (prop.PropertyType)
        {
            case ShaderPropertyType.Float:
                if (prop.HasRange)
                    DrawSlider(paper, id, label, material, prop, onChanged);
                else
                {
                    MaterialPropertyRows.LabelField(paper, id, label, () =>
                        Origami.NumericField<float>(paper, id + "_v", FloatValue(material, prop),
                            InScope<float>(v => { SetFloat(material, label, prop, v); onChanged?.Invoke(); })).MixedValue(MixedFloat(material, prop))
                            .Width(UnitValue.Stretch()).Show(), 0f, ShaderPropertyAttributes.GetTooltip(prop));
                }
                break;

            case ShaderPropertyType.Int:
                MaterialPropertyRows.LabelField(paper, id, label, () =>
                    Origami.NumericField<int>(paper, id + "_v", IntValue(material, prop),
                        InScope<int>(v => { SetInt(material, label, prop, v); onChanged?.Invoke(); })).MixedValue(MixedInt(material, prop))
                        .Width(UnitValue.Stretch()).Show(), 0f, ShaderPropertyAttributes.GetTooltip(prop));
                break;

            case ShaderPropertyType.Color:
                MaterialColorField.Draw(paper, id, label, material, prop, ColorValue(material, prop), onChanged, Targets);
                break;

            case ShaderPropertyType.Vector2:
                MaterialPropertyRows.LabelField(paper, id, label, () =>
                {
                    var vf = Origami.Float2Field(paper, id + "_v", Vector2Value(material, prop),
                        InScope<Float2>(v => { SetVector(material, label, prop, v); onChanged?.Invoke(); }));
                    if (EditorGUI.UsesCompactInspectorStyle) vf.AxisLabelColor(EditorTheme.Ink400);
                    vf.Show();
                }, 0f, ShaderPropertyAttributes.GetTooltip(prop));
                break;

            case ShaderPropertyType.Vector3:
                MaterialPropertyRows.LabelField(paper, id, label, () =>
                {
                    var vf = Origami.Float3Field(paper, id + "_v", Vector3Value(material, prop),
                        InScope<Float3>(v => { SetVector(material, label, prop, v); onChanged?.Invoke(); }));
                    if (EditorGUI.UsesCompactInspectorStyle) vf.AxisLabelColor(EditorTheme.Ink400);
                    vf.Show();
                }, 0f, ShaderPropertyAttributes.GetTooltip(prop));
                break;

            case ShaderPropertyType.Vector4:
                MaterialPropertyRows.LabelField(paper, id, label, () =>
                {
                    var vf = Origami.Float4Field(paper, id + "_v", Vector4Value(material, prop),
                        InScope<Float4>(v => { SetVector(material, label, prop, v); onChanged?.Invoke(); }));
                    if (EditorGUI.UsesCompactInspectorStyle) vf.AxisLabelColor(EditorTheme.Ink400);
                    vf.Show();
                }, 0f, ShaderPropertyAttributes.GetTooltip(prop));
                break;

            case ShaderPropertyType.Texture2D:
                // Unity's default texture property: a large thumbnail, then Tiling/Offset rows.
                AssetRef<Texture2D> texture = material._properties.HasTexture(prop.Name)
                    ? material._properties.GetTextureRef(prop.Name)
                    : new AssetRef<Texture2D>(prop.Texture2DValue);
                MaterialTextureField.Draw(paper, id, label, material, prop, texture, onChanged, large: true,
                    assigned: material._properties.HasTexture(prop.Name), targets: Targets);
                if (ShaderPropertyAttributes.HasScaleOffset(prop))
                {
                    // Unity's Tiling and Offset rows. Where the value lives is the shader's choice (Unity's
                    // <name>_ST, or the engine's _Tiling / _Offset pair); each row edits its own field.
                    string scaleField = material.TextureScaleField(prop.Name), offsetField = material.TextureOffsetField(prop.Name);
                    using (MaterialFieldsEdit.Fields(paper, material, label, scaleField))
                        MaterialPropertyRows.LabelField(paper, id + "_tiling", label + " Tiling", () =>
                        {
                            var vf = Origami.Float2Field(paper, id + "_tiling_v", material.GetTextureScale(prop.Name),
                                InScope<Float2>(v => { Set(material, label, m => m.SetTextureScale(prop.Name, v), scaleField); onChanged?.Invoke(); }));
                            if (EditorGUI.UsesCompactInspectorStyle) vf.AxisLabelColor(EditorTheme.Ink400);
                            vf.Show();
                        });
                    using (MaterialFieldsEdit.Fields(paper, material, label, offsetField))
                        MaterialPropertyRows.LabelField(paper, id + "_offset", "Offset", () =>
                        {
                            var vf = Origami.Float2Field(paper, id + "_offset_v", material.GetTextureOffset(prop.Name),
                                InScope<Float2>(v => { Set(material, label, m => m.SetTextureOffset(prop.Name, v), offsetField); onChanged?.Invoke(); }));
                            if (EditorGUI.UsesCompactInspectorStyle) vf.AxisLabelColor(EditorTheme.Ink400);
                            vf.Show();
                        });
                }
                break;

            default:
                // Texture3D / Texture2DArray and anything without a dedicated control keep the
                // generic asset field, which carries its own label.
                DrawLegacyProperty(paper, id, material, prop, onChanged);
                break;
        }
    }

    private static void DrawToggle(Paper paper, string id, string label, Material material, ShaderProperty prop, Action? onChanged)
    {
        // Like Unity, the box mirrors the float for both drawers; only [ToggleOff] inverts the
        // keyword it drives (enabled while the float is 0).
        bool enabledWhenOff = ShaderPropertyAttributes.GetDrawerKind(prop) == ShaderPropertyDrawerKind.ToggleOff;
        string? keyword = ShaderPropertyAttributes.GetToggleKeyword(prop, out _);
        bool on = IsOn(material, prop);
        // Several selected materials that disagree show the box as indeterminate, like Unity's mixed value.
        bool mixed = MixedValue(material, m => IsOn(m, prop) != on);
        MaterialPropertyRows.LabelField(paper, id, label, () =>
            Origami.Checkbox(paper, id + "_v", on,
                InScope<bool>(value => SetToggle(material, label, prop, value, keyword, enabledWhenOff, onChanged))).Indeterminate(mixed).NoLabel().Show(),
            0f, ShaderPropertyAttributes.GetTooltip(prop));
    }

    private static void SetToggle(Material material, string label, ShaderProperty prop, bool on, string? keyword, bool enabledWhenOff, Action? onChanged)
    {
        // The float and its keyword are one undo step.
        Change(material, label, m =>
        {
            if (prop.PropertyType == ShaderPropertyType.Int) m.SetInt(prop.Name, on ? 1 : 0);
            else m.SetFloat(prop.Name, on ? 1f : 0f);
            if (keyword != null)
            {
                if (on != enabledWhenOff) m.EnableKeyword(keyword);
                else m.DisableKeyword(keyword);
            }
        }, [prop.Name]);
        onChanged?.Invoke();
    }

    private static bool IsOn(Material material, ShaderProperty prop)
        => prop.PropertyType == ShaderPropertyType.Int ? IntValue(material, prop) != 0 : MathF.Abs(FloatValue(material, prop)) > 0.001f;

    private static void DrawEnum(Paper paper, string id, string label, Material material, ShaderProperty prop,
        IReadOnlyList<ShaderEnumOption> options, Action? onChanged)
    {
        if (!s_enumLabels.TryGetValue(prop, out string[]? names))
        {
            names = new string[options.Count];
            for (int i = 0; i < options.Count; i++) names[i] = options[i].Label;
            s_enumLabels.AddOrUpdate(prop, names);
        }

        float current = FloatValue(material, prop);
        int selected = 0;
        for (int i = 0; i < options.Count; i++)
            if (options[i].Value == current) { selected = i; break; }

        bool keywordEnum = ShaderPropertyAttributes.GetDrawerKind(prop) == ShaderPropertyDrawerKind.KeywordEnum;
        MaterialPropertyRows.LabelField(paper, id, label, () =>
            Origami.Dropdown(paper, id + "_v", selected, InScope<int>(index =>
            {
                Change(material, label, m =>
                {
                    m.SetFloat(prop.Name, options[index].Value);
                    if (keywordEnum)
                    {
                        // Each option owns its keyword; selecting one releases the others.
                        for (int i = 0; i < options.Count; i++)
                        {
                            string keyword = ShaderPropertyAttributes.GetKeywordEnumKeyword(prop.Name, options[i].Label);
                            if (i == index) m.EnableKeyword(keyword);
                            else m.DisableKeyword(keyword);
                        }
                    }
                }, [prop.Name]);
                onChanged?.Invoke();
            }), names).Width(UnitValue.Stretch()).Show(), 0f, ShaderPropertyAttributes.GetTooltip(prop));
    }

    internal static string Label(ShaderProperty prop)
        => s_referenceNames > 0 ? prop.Name
            : !string.IsNullOrEmpty(prop.DisplayName) ? prop.DisplayName : prop.Name;

    internal static float FloatValue(Material material, ShaderProperty prop)
        => material._properties.HasFloat(prop.Name) ? material._properties.GetFloat(prop.Name) : prop.Value.X;

    internal static int IntValue(Material material, ShaderProperty prop)
        => material._properties.HasInt(prop.Name) ? material._properties.GetInt(prop.Name) : (int)prop.Value.X;

    internal static Color ColorValue(Material material, ShaderProperty prop)
        => material._properties.HasColor(prop.Name) ? material._properties.GetColor(prop.Name)
            : new Color(prop.Value.X, prop.Value.Y, prop.Value.Z, prop.Value.W);

    internal static Float2 Vector2Value(Material material, ShaderProperty prop)
        => material._properties.HasVector2(prop.Name) ? material._properties.GetVector2(prop.Name) : new Float2(prop.Value.X, prop.Value.Y);

    internal static Float3 Vector3Value(Material material, ShaderProperty prop)
        => material._properties.HasVector3(prop.Name) ? material._properties.GetVector3(prop.Name) : new Float3(prop.Value.X, prop.Value.Y, prop.Value.Z);

    internal static Float4 Vector4Value(Material material, ShaderProperty prop)
        => material._properties.HasVector4(prop.Name) ? material._properties.GetVector4(prop.Name) : prop.Value;

    /// <summary>The flat list used outside the Unity 7 Inspector profile: no groups, no decorators,
    /// an override marker and a revert button per row.</summary>
    private static void DrawLegacyProperty(Paper paper, string id, Material material, ShaderProperty prop, Action? onChanged)
    {
        bool overridden = material.IsOverridden(prop.Name);

        using (paper.Row($"{id}_row").Height(EditorTheme.RowHeight).Margin(0, EditorTheme.Spacing).Enter())
        {
            paper.Box($"{id}_marker").Width(3).Height(EditorTheme.RowHeight - 4).Margin(2, 4, 2, 2)
                .BackgroundColor(overridden ? EditorTheme.Purple400 : System.Drawing.Color.Transparent).Rounded(1.5f);

            using (paper.Box($"{id}_field").Width(UnitValue.Stretch()).Height(EditorTheme.RowHeight).Enter())
                DrawLegacyField(paper, id, material, prop, onChanged);

            if (overridden)
            {
                Origami.Button(paper, $"{id}_revert", EditorIcons.ArrowRotateLeft, () =>
                {
                    if (prop.PropertyType == ShaderPropertyType.Color)
                    { MaterialColorField.Revert(material, prop, onChanged); return; }
                    if (prop.PropertyType == ShaderPropertyType.Texture2D)
                    { if (MaterialTextureEdit.Change(material, prop.Name, default, revert: true)) onChanged?.Invoke(); return; }
                    if (!MaterialFieldsEdit.Reset(material, Label(prop), m =>
                        {
                            m.RevertProperty(prop.Name);
                            // Drop the stored value too otherwise it'd still get uploaded by the
                            // defaults path although the override flag is gone.
                            m._properties.RemoveProperty(prop.Name);
                        }, [prop.Name])) return;
                    onChanged?.Invoke();
                }).Width(24).Show();
            }
        }
    }

    private static void DrawLegacyField(Paper paper, string id, Material material, ShaderProperty prop, Action? onChanged)
    {
        string label = Label(prop);
        using var fields = MaterialFieldsEdit.Fields(paper, material, label, prop.Name);
        switch (prop.PropertyType)
        {
            case ShaderPropertyType.Float:
                if (prop.HasRange)
                {
                    EditorGUI.Row(paper, id, label, () =>
                        Tracked(Origami.Slider(paper, $"{id}_v", FloatValue(material, prop),
                            v => { SetFloat(material, label, prop, v); onChanged?.Invoke(); },
                            prop.Range.X, prop.Range.Y), paper, material, label, prop).Format("F2").Show());
                }
                else
                {
                    EditorGUI.Row(paper, id, label, () =>
                        Origami.NumericField(paper, $"{id}_v", FloatValue(material, prop),
                            v => { SetFloat(material, label, prop, v); onChanged?.Invoke(); }).Show());
                }
                break;
            case ShaderPropertyType.Int:
                EditorGUI.Row(paper, id, label, () =>
                    Origami.NumericField(paper, $"{id}_v", IntValue(material, prop),
                        v => { SetInt(material, label, prop, v); onChanged?.Invoke(); }).Show());
                break;
            case ShaderPropertyType.Color:
                Origami.ColorField(paper, $"{id}_cf", ColorValue(material, prop),
                    v => { material.SetColor(prop.Name, new Color(v.R, v.G, v.B, v.A)); onChanged?.Invoke(); }).Show();
                break;
            case ShaderPropertyType.Vector2:
                Origami.Float2Field(paper, $"{id}_vf", Vector2Value(material, prop),
                    v => { SetVector(material, label, prop, v); onChanged?.Invoke(); }).Show();
                break;
            case ShaderPropertyType.Vector3:
                Origami.Float3Field(paper, $"{id}_vf", Vector3Value(material, prop),
                    v => { SetVector(material, label, prop, v); onChanged?.Invoke(); }).Show();
                break;
            case ShaderPropertyType.Vector4:
                Origami.Float4Field(paper, $"{id}_vf", Vector4Value(material, prop),
                    v => { SetVector(material, label, prop, v); onChanged?.Invoke(); }).Show();
                break;
            case ShaderPropertyType.Texture2D:
                MaterialTextureField.Draw(paper, id, label, material, prop, material._properties.GetTextureRef(prop.Name), onChanged);
                break;
            case ShaderPropertyType.Texture3D:
                PropertyGridUtils.DrawField(paper, id, Label(prop), typeof(AssetRef<Texture3D>), material._properties.GetTexture3DRef(prop.Name),
                    newVal => { material.SetTexture3D(prop.Name, (AssetRef<Texture3D>)newVal!); onChanged?.Invoke(); }, 0);
                break;
            case ShaderPropertyType.Texture2DArray:
                PropertyGridUtils.DrawField(paper, id, Label(prop), typeof(AssetRef<Texture2DArray>), material._properties.GetTexture2DArrayRef(prop.Name),
                    newVal => { material.SetTexture2DArray(prop.Name, (AssetRef<Texture2DArray>)newVal!); onChanged?.Invoke(); }, 0);
                break;
            case ShaderPropertyType.TextureCube:
                PropertyGridUtils.DrawField(paper, id, Label(prop), typeof(AssetRef<Cubemap>), material._properties.GetTextureCubeRef(prop.Name),
                    newVal => { material.SetTextureCube(prop.Name, (AssetRef<Cubemap>)newVal!); onChanged?.Invoke(); }, 0);
                break;
        }
    }
}
