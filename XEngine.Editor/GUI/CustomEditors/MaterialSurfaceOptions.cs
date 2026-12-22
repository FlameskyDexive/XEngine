// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Runtime.Rendering.Shaders;

namespace XEngine.Editor.Inspector;

/// <summary>
/// Unity's material surface and advanced options, as URP's BaseShaderGUI draws them, for shaders that
/// declare the same float properties. The rows only write those properties: the shader binds its pass
/// state to them (Cull [_Cull], Blend [_SrcBlend] [_DstBlend], ZWrite [_ZWrite], ZTest [_ZTest]) and the
/// pipeline picks the opaque or transparent bucket from the surface type and the render queue.
/// </summary>
internal static class MaterialSurfaceOptions
{
    // Unity's property names, so a material imported from Unity keeps its settings.
    internal const string SurfaceType = "_Surface";
    internal const string BlendMode = "_Blend";
    internal const string PreserveSpecular = "_BlendModePreserveSpecular";
    internal const string CullMode = "_Cull";
    internal const string ZWriteControl = "_ZWriteControl";
    internal const string ZWrite = "_ZWrite";
    internal const string ZTest = "_ZTest";
    internal const string AlphaClip = "_AlphaClip";
    internal const string Cutoff = "_Cutoff";
    // The threshold's name in the engine's own shaders, which predates the Unity-aligned ones.
    internal const string LegacyCutoff = "_AlphaCutoff";
    internal const string SrcBlend = "_SrcBlend";
    internal const string DstBlend = "_DstBlend";

    /// <summary>UnityEngine.Rendering.BlendMode as the graphics layer numbers it. OneMinusSrcAlpha has no
    /// member in the public enum; the layer numbers it 10.</summary>
    internal enum BlendFactor
    {
        Zero, One, DstColor, SrcColor, OneMinusDstColor, SrcAlpha, OneMinusSrcColor, DstAlpha, OneMinusDstAlpha,
        SrcAlphaSaturate, OneMinusSrcAlpha = 10,
    }

    // Unity's SurfaceType, BlendMode, RenderFace (Front = 2, Back = 1, Both = 0) and ZWriteControl values.
    internal const int Opaque = 0, Transparent = 1;
    internal const int DepthAuto = 0, DepthForcedOn = 1, DepthForcedOff = 2;
    internal const float DefaultDepthTest = 4f; // CompareFunction.LessEqual

    private static readonly string[] SurfaceTypeNames = ["Opaque", "Transparent"];
    private static readonly string[] BlendModeNames = ["Alpha", "Premultiply", "Additive", "Multiply"];
    private static readonly float[] RenderFaceValues = [2f, 1f, 0f];
    private static readonly string[] RenderFaceNames = ["Front", "Back", "Both"];
    private static readonly string[] DepthTestNames = ["Never", "Less", "Equal", "LEqual", "Greater", "NotEqual", "GEqual", "Always"];
    internal static readonly string[] QueueNames = ["From Shader", "Geometry", "AlphaTest", "Transparent", "Custom"];
    internal static readonly int[] QueueValues = [-1, 2000, 2450, 3000];

    /// <summary>A shader's float defaults and the range properties that can hold the alpha clip threshold.</summary>
    private sealed class Support
    {
        internal readonly Dictionary<string, float> Defaults = new(StringComparer.Ordinal);
        internal ShaderProperty? Cutoff;
        internal ShaderProperty? LegacyCutoff;
    }

    private static readonly ConditionalWeakTable<Shader, Support> s_support = new();

    private static Support For(Shader shader)
        => s_support.GetValue(shader, static shader =>
        {
            var support = new Support();
            foreach (ShaderProperty property in shader.Properties)
            {
                if (property.PropertyType is not (ShaderPropertyType.Float or ShaderPropertyType.Int)) continue;
                support.Defaults[property.Name] = property.Value.X;
                if (property.Name == Cutoff) support.Cutoff = property;
                else if (property.Name == LegacyCutoff) support.LegacyCutoff = property;
            }
            return support;
        });

    /// <summary>Any one of these turns the block on: Unity shows Surface Options for every shader built on
    /// BaseShaderGUI, and each row then appears for the properties the shader declares.</summary>
    private static readonly string[] AnySurfaceOption = [SurfaceType, CullMode, ZWriteControl, AlphaClip, Material.CastShadowsProperty];

    /// <summary>True for shaders that declare one of Unity's surface option properties, i.e. the ones
    /// Unity shows Surface Options for.</summary>
    internal static bool IsSupported(Material material)
    {
        var shader = material.Shader;
        if (shader == null) return false;
        var defaults = For(shader).Defaults;
        for (int i = 0; i < AnySurfaceOption.Length; i++)
            if (defaults.ContainsKey(AnySurfaceOption[i])) return true;
        return false;
    }

    internal static bool Has(Material material, string name) => For(material.Shader!).Defaults.ContainsKey(name);

    /// <summary>The property's value: what the material set, otherwise the shader's default.</summary>
    internal static float Float(Material material, string name)
        => material._properties.GetFloat(name, For(material.Shader!).Defaults.GetValueOrDefault(name));

    internal static bool IsTransparent(Material material) => Float(material, SurfaceType) >= .5f;

    // What the rows write besides their own property; each row's change is one undo step that owns all of it.
    // The surface type also owns alpha clipping: see TransparentStopsDefaultClipping.
    private static readonly string[] SurfaceTypeFields = [SurfaceType, SrcBlend, DstBlend, ZWrite, AlphaClip];
    private static readonly string[] BlendModeFields = [BlendMode, SrcBlend, DstBlend, ZWrite];
    private static readonly string[] PreserveSpecularFields = [PreserveSpecular, SrcBlend, DstBlend];
    private static readonly string[] DepthOverrideFields = [ZWriteControl, ZTest, ZWrite];
    private static readonly string[] WriteDepthFields = [ZWriteControl, ZWrite];
    private const string QueueField = "RenderQueue";
    private static readonly string[] RenderQueueFields = [QueueField];
    private static readonly string[] CullModeFields = [CullMode], AlphaClipFields = [AlphaClip], CastShadowsFields = [Material.CastShadowsProperty], DepthTestFields = [ZTest];

    /// <summary>Applies a row's change as one undo step over the fields it writes.</summary>
    private static void Edit(Material material, Action onChanged, string label, Action<Material> change, string[] fields)
    {
        // Unity's rows go through MaterialEditor.RegisterPropertyChangeUndo, which names the material by its title.
        MaterialPropertyDrawer.Change(material, label, change, fields, titled: true);
        onChanged();
    }

    /// <summary>The same for a row's typed value, which joins the gesture its field opened.</summary>
    private static void EditField(Material material, Action onChanged, string label, Action<Material> change)
    {
        MaterialPropertyDrawer.Set(material, label, change, QueueField, titled: true);
        onChanged();
    }

    /// <summary>Unity's BaseShaderGUI.DrawSurfaceOptions: the rows shown before the shader's own properties.
    /// A row appears for the properties it needs, so a shader that only fixes render face and shadow
    /// casting gets those two rows and no Surface Type dropdown it could not honour.</summary>
    internal static void DrawSurfaceOptions(Paper paper, string id, Material material, Action onChanged)
    {
        bool transparent = IsTransparent(material);

        if (Has(material, SurfaceType))
            Popup(paper, $"{id}_surface", "Surface Type", transparent ? Transparent : Opaque, SurfaceTypeNames, index =>
                Edit(material, onChanged, "Surface Type", m => { m.SetFloat(SurfaceType, index); ApplySurfaceState(m); TransparentStopsDefaultClipping(m, index); },
                    SurfaceTypeFields),
                0f, "Choose between Opaque or Transparent.");

        if (transparent)
        {
            int blend = (int)Math.Clamp(Float(material, BlendMode), 0f, BlendModeNames.Length - 1f);
            Popup(paper, $"{id}_blend", "Blending Mode", blend, BlendModeNames, index =>
                Edit(material, onChanged, "Blending Mode", m => { m.SetFloat(BlendMode, index); ApplySurfaceState(m); }, BlendModeFields),
                0f, "How the surface blends with what is behind it.");
            if (Has(material, PreserveSpecular) && blend != 1 && blend != 3)
                Toggle(paper, $"{id}_specular", "Preserve Specular Lighting",
                    Float(material, PreserveSpecular) > 0f,
                    on => Edit(material, onChanged, "Preserve Specular Lighting", m => { m.SetFloat(PreserveSpecular, on ? 1f : 0f); ApplySurfaceState(m); },
                        PreserveSpecularFields),
                    0f, "Keeps the size and intensity of specular highlights regardless of the surface's alpha.",
                    mixed: MaterialPropertyDrawer.MixedFloat(material, PreserveSpecular));
        }

        if (Has(material, CullMode))
        {
            float face = Float(material, CullMode);
            int selectedFace = Array.IndexOf(RenderFaceValues, face);
            Popup(paper, $"{id}_cull", "Render Face", selectedFace < 0 ? 0 : selectedFace, RenderFaceNames,
                index => Edit(material, onChanged, "Render Face", m => m.SetFloat(CullMode, RenderFaceValues[index]), CullModeFields),
                0f, "Which faces of the geometry to render. Front renders front faces only, Back back faces only.");
        }

        if (Has(material, ZWriteControl)) DrawDepthOptions(paper, id, material, transparent, onChanged);

        if (Has(material, AlphaClip))
        {
            bool clip = Float(material, AlphaClip) >= .5f;
            Toggle(paper, $"{id}_clip", "Alpha Clipping", clip,
                on => Edit(material, onChanged, "Alpha Clipping", m => m.SetFloat(AlphaClip, on ? 1f : 0f), AlphaClipFields),
                0f, "Cuts out pixels whose alpha falls below the threshold, for hard-edged holes.",
                mixed: MaterialPropertyDrawer.MixedFloat(material, AlphaClip));
            if (clip && CutoffProperty(material) is { } cutoff)
                MaterialPropertyDrawer.DrawSlider(paper, $"{id}_cutoff", "Threshold", material, cutoff, onChanged,
                    MaterialPropertyRows.Indent);
        }

        if (Has(material, Material.CastShadowsProperty))
            Toggle(paper, $"{id}_shadows", "Cast Shadows", material.CastShadows,
                on => Edit(material, onChanged, "Cast Shadows", m => m.SetFloat(Material.CastShadowsProperty, on ? 1f : 0f), CastShadowsFields),
                0f, "Whether objects using this material cast shadows.",
                mixed: MaterialPropertyDrawer.MixedValue(material, m => m.CastShadows != material.CastShadows));
    }

    /// <summary>The range property that holds the alpha clip threshold: Unity's <c>_Cutoff</c>, or the
    /// <c>_AlphaCutoff</c> the engine's own shaders have always used.</summary>
    private static ShaderProperty? CutoffProperty(Material material)
    {
        var support = For(material.Shader!);
        return support.Cutoff ?? support.LegacyCutoff;
    }

    /// <summary>True for the property the Threshold row edits. Unity does not draw in the property list a
    /// property its Surface Options fetched, so a project shader's threshold under the engine's own name is
    /// the row's alone. A shader without the alpha clip switch has no row and keeps its property.</summary>
    internal static bool IsThreshold(Material material, ShaderProperty property)
        => (property.Name == Cutoff || property.Name == LegacyCutoff) && Has(material, AlphaClip) && CutoffProperty(material) == property;

    // Unity's DrawDepthOptions: one switch that reveals the depth write and depth test rows.
    private static void DrawDepthOptions(Paper paper, string id, Material material, bool transparent, Action onChanged)
    {
        float control = Float(material, ZWriteControl);
        float depthTest = Has(material, ZTest) ? Float(material, ZTest) : DefaultDepthTest;
        bool active = control != DepthAuto || depthTest != DefaultDepthTest;

        Toggle(paper, $"{id}_depth", "Override Depth", active, on =>
            Edit(material, onChanged, "Override Depth", m =>
            {
                if (on)
                {
                    if (control == DepthAuto)
                        m.SetFloat(ZWriteControl, transparent ? DepthForcedOff : DepthForcedOn);
                }
                else
                {
                    m.SetFloat(ZWriteControl, DepthAuto);
                    if (Has(material, ZTest)) m.SetFloat(ZTest, DefaultDepthTest);
                }
                ApplySurfaceState(m);
            }, DepthOverrideFields),
            0f, "Per-material depth write and depth test. Off keeps what the surface type implies.",
            mixed: MaterialPropertyDrawer.MixedValue(material, m => DepthOverridden(m) != active));

        if (!active) return;

        float indent = MaterialPropertyRows.Indent;
        bool writeDepth = control == DepthAuto ? !transparent : control == DepthForcedOn;
        Toggle(paper, $"{id}_write", "Write Depth", writeDepth, on =>
            Edit(material, onChanged, "Write Depth", m => { m.SetFloat(ZWriteControl, on ? DepthForcedOn : DepthForcedOff); ApplySurfaceState(m); },
                WriteDepthFields),
            indent, "Whether the surface writes to the depth buffer.",
            mixed: MaterialPropertyDrawer.MixedValue(material, m => WritesDepth(m, transparent) != writeDepth));
        if (Has(material, ZTest))
        {
            int test = (int)Math.Clamp(MathF.Round(depthTest), 1f, DepthTestNames.Length);
            Popup(paper, $"{id}_ztest", "Depth Test", test - 1, DepthTestNames,
                index => Edit(material, onChanged, "Depth Test", m => m.SetFloat(ZTest, index + 1), DepthTestFields),
                indent, "The comparison that decides whether a pixel passes the depth buffer.");
        }
    }

    /// <summary>Unity's shaders start with alpha clipping off. A shader of the engine's own may default it
    /// on to keep clipping what it always clipped; a transparent surface of such a shader does not clip
    /// unless the user turned clipping on, so a switch that is only the shader's default goes off with
    /// the surface type, in the same undo step.</summary>
    private static void TransparentStopsDefaultClipping(Material material, int surfaceType)
    {
        if (surfaceType != Transparent || !Has(material, AlphaClip) || material.IsOverridden(AlphaClip)
            || For(material.Shader!).Defaults[AlphaClip] < .5f)
            return;
        material.SetFloat(AlphaClip, 0f);
    }

    private static bool DepthOverridden(Material material)
        => Float(material, ZWriteControl) != DepthAuto
            || (Has(material, ZTest) ? Float(material, ZTest) : DefaultDepthTest) != DefaultDepthTest;

    private static bool WritesDepth(Material material, bool transparent)
    {
        float control = Float(material, ZWriteControl);
        return control == DepthAuto ? !transparent : control == DepthForcedOn;
    }

    /// <summary>Unity's MaterialEditor.RenderQueuePopup. Any queue other than the shader's own moves the
    /// shader's opaque and transparent passes into the bucket the queue names.</summary>
    internal static void DrawAdvancedOptions(Paper paper, string id, Material material, Action onChanged)
    {
        int queue = material.RenderQueue;
        int named = Array.IndexOf(QueueValues, queue);
        int selected = named < 0 ? QueueNames.Length - 1 : named;
        MaterialPropertyRows.LabelField(paper, $"{id}_queue", "Render Queue", () =>
        {
            using (paper.Row($"{id}_queue_row").Height(MaterialPropertyRows.RowHeight).RowBetween(2).Enter())
            {
                Origami.Dropdown(paper, $"{id}_queue_v", selected, index =>
                {
                    int value = index < QueueValues.Length ? QueueValues[index] : Math.Max(0, queue);
                    Edit(material, onChanged, "Render Queue", m => m.RenderQueue = value, RenderQueueFields);
                }, QueueNames).Width(UnitValue.Stretch()).Show();
                if (selected == QueueNames.Length - 1)
                {
                    using var queueField = MaterialFieldsEdit.Fields(paper, material, "Render Queue", QueueField, titled: true);
                    Origami.NumericField<int>(paper, $"{id}_queue_n", queue,
                        MaterialPropertyDrawer.InScope<int>(value => EditField(material, onChanged, "Render Queue", m => m.RenderQueue = value))).Width(64).Show();
                }
            }
        }, 0f, "The bucket the material is drawn in: 0 to 2499 with the opaque geometry, 2500 and up with the transparent geometry.");
    }

    /// <summary>Unity's SetupMaterialBlendModeInternal, for the properties XEngine's passes consume: the
    /// blend factors and depth write that follow from the surface type, blending mode and depth control.</summary>
    internal static void ApplySurfaceState(Material material)
    {
        var defaults = For(material.Shader!).Defaults;
        bool transparent = IsTransparent(material);
        BlendFactor source = BlendFactor.One, destination = BlendFactor.Zero;
        if (transparent)
        {
            switch ((int)Math.Clamp(Float(material, BlendMode), 0f, BlendModeNames.Length - 1f))
            {
                case 0: // Alpha
                    source = BlendFactor.SrcAlpha; destination = BlendFactor.OneMinusSrcAlpha;
                    break;
                case 1: // Premultiply
                    source = BlendFactor.One; destination = BlendFactor.OneMinusSrcAlpha;
                    break;
                case 2: // Additive
                    source = BlendFactor.SrcAlpha; destination = BlendFactor.One;
                    break;
                default: // Multiply
                    source = BlendFactor.DstColor; destination = BlendFactor.Zero;
                    break;
            }
            // Preserved specular lighting arrives premultiplied, so the source is no longer scaled by alpha.
            if (source == BlendFactor.SrcAlpha && defaults.ContainsKey(PreserveSpecular) && Float(material, PreserveSpecular) > 0f)
                source = BlendFactor.One;
        }
        if (defaults.ContainsKey(SrcBlend)) material.SetFloat(SrcBlend, (float)source);
        if (defaults.ContainsKey(DstBlend)) material.SetFloat(DstBlend, (float)destination);

        float control = defaults.ContainsKey(ZWriteControl) ? Float(material, ZWriteControl) : DepthAuto;
        bool writeDepth = !transparent;
        if (control == DepthForcedOn) writeDepth = true;
        else if (control == DepthForcedOff) writeDepth = false;
        if (defaults.ContainsKey(ZWrite)) material.SetFloat(ZWrite, writeDepth ? 1f : 0f);
    }

    private static void Popup(Paper paper, string id, string label, int selected, string[] names, Action<int> set,
        float indent, string tooltip)
        => MaterialPropertyRows.LabelField(paper, id, label, () =>
            Origami.Dropdown(paper, id + "_v", Math.Clamp(selected, 0, names.Length - 1), MaterialPropertyDrawer.InScope<int>(set), names)
                .Width(UnitValue.Stretch()).Show(), indent, tooltip);

    private static void Toggle(Paper paper, string id, string label, bool on, Action<bool> set, float indent, string tooltip, bool mixed = false)
        => MaterialPropertyRows.LabelField(paper, id, label, () =>
            Origami.Checkbox(paper, id + "_v", on, MaterialPropertyDrawer.InScope<bool>(set)).Indeterminate(mixed).NoLabel().Show(), indent, tooltip);
}
