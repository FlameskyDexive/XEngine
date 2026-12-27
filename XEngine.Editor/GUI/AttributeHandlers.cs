// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.
//
// Built-in attribute handlers for the Origami PropertyGrid.
// Registered by the editor at startup via BuiltInAttributeHandlers.Register.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;

using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;

namespace XEngine.Editor.GUI;

/// <summary>[Header("text")] - draws a header label above the member.</summary>
public class HeaderAttributeHandler : OrigamiUI.AttributeHandler
{
    public override bool OnBeforeDrawMember(Paper paper, string id, Attribute attr, MemberInfo member, object target, int depth)
    {
        var header = (HeaderAttribute)attr;
        string text = InspectorExpressionResolver.IsDynamicString(header.Text)
            ? InspectorExpressionResolver.ResolveString(header.Text, target)
            : header.Text;
        Origami.Header(paper, $"{id}_header", text).Show();
        return true;
    }
}

/// <summary>[Space] or [Space(height)] - draws vertical spacing above the member.</summary>
public class SpaceAttributeHandler : OrigamiUI.AttributeHandler
{
    public override bool OnBeforeDrawMember(Paper paper, string id, Attribute attr, MemberInfo member, object target, int depth)
    {
        var space = (SpaceAttribute)attr;
        paper.Box($"{id}_space").Height(space.Height).IsNotInteractable();
        return true;
    }
}

/// <summary>
/// [ShowIf("memberOrExpr")] / [ShowIf("member", expectedValue)] - hides the member (and all of its
/// decorations) when the condition evaluates to false.
/// </summary>
public class ShowIfAttributeHandler : OrigamiUI.AttributeHandler
{
    public override bool ShouldDraw(Attribute attr, MemberInfo member, object target)
    {
        var showIf = (ShowIfAttribute)attr;
        return InspectorExpressionResolver.EvaluateCondition(
            showIf.ConditionMember, showIf.HasOptionalValue, showIf.OptionalValue, target, defaultIfMissing: true);
    }
}

/// <summary>[ReadOnly] - makes a field or property non-editable.</summary>
public class ReadOnlyAttributeHandler : OrigamiUI.AttributeHandler
{
    public override bool OnBeforeDrawMember(Paper paper, string id, Attribute attr, MemberInfo member, object target, int depth)
    {
        Origami.BeginReadOnly();
        return true;
    }

    public override void OnAfterDrawMember(Paper paper, string id, Attribute attr, MemberInfo member, object target, int depth)
    {
        Origami.EndReadOnly();
    }
}

/// <summary>
/// [EnableIf("memberOrExpr")] / [EnableIf("member", expectedValue)] - greys the member out
/// (visible, not editable) while the condition evaluates to false. Re-entrant for nested objects.
/// </summary>
public class EnableIfAttributeHandler : OrigamiUI.AttributeHandler
{
    [ThreadStatic] private static Stack<bool>? t_pushed;

    public override bool OnBeforeDrawMember(Paper paper, string id, Attribute attr, MemberInfo member, object target, int depth)
    {
        var enableIf = (EnableIfAttribute)attr;
        bool enabled = InspectorExpressionResolver.EvaluateCondition(
            enableIf.ConditionMember, enableIf.HasOptionalValue, enableIf.OptionalValue, target, defaultIfMissing: true);

        bool pushed = !enabled;
        (t_pushed ??= new Stack<bool>()).Push(pushed);
        if (pushed) Origami.BeginReadOnly();
        return true;
    }

    public override void OnAfterDrawMember(Paper paper, string id, Attribute attr, MemberInfo member, object target, int depth)
    {
        if (t_pushed is { Count: > 0 } && t_pushed.Pop())
            Origami.EndReadOnly();
    }
}

/// <summary>[Range(min, max)] - replaces numeric controls with a slider inside the standard grid row.</summary>
public class RangeAttributeHandler : OrigamiUI.AttributeHandler
{
    public override bool HandlesControlDraw => true;

    public override bool OnDrawControl(Paper paper, string id, Attribute attr,
        MemberInfo member, object target, object? value, Type valueType, Action<object?> onChange, int depth)
    {
        var range = (RangeAttribute)attr;
        if (valueType == typeof(float))
        {
            float f = (float)(value ?? 0f);
            Origami.Slider(paper, $"{id}_sl", f, v => onChange(v), range.Min, range.Max).Format("F2").Show();
            return true;
        }
        if (valueType == typeof(int))
        {
            int i = (int)(value ?? 0);
            Origami.Slider(paper, $"{id}_sl", (float)i, v => onChange((int)MathF.Round(v)), range.Min, range.Max)
                .Format("F0").Step(1f).Show();
            return true;
        }
        if (valueType == typeof(double))
        {
            double d = (double)(value ?? 0.0);
            Origami.Slider(paper, $"{id}_sl", (float)d, v => onChange((double)v), range.Min, range.Max)
                .Format("F2").Show();
            return true;
        }
        return false;
    }
}

/// <summary>[TextArea(min, max)] - replaces string control with a multiline text area inside the standard grid row.</summary>
public class TextAreaAttributeHandler : OrigamiUI.AttributeHandler
{
    public override bool HandlesControlDraw => true;

    public override bool OnDrawControl(Paper paper, string id, Attribute attr,
        MemberInfo member, object target, object? value, Type valueType, Action<object?> onChange, int depth)
    {
        if (valueType != typeof(string)) return false;
        var textArea = (TextAreaAttribute)attr;
        Origami.TextArea(paper, $"{id}_ta", (string?)value ?? "", v => onChange(v), textArea.MaxLines).Show();
        return true;
    }
}

/// <summary>[Min(min)] - numeric control clamped to a lower bound (also honors paired [Max]).</summary>
public class MinAttributeHandler : OrigamiUI.AttributeHandler
{
    public override bool HandlesControlDraw => true;

    public override bool OnDrawControl(Paper paper, string id, Attribute attr,
        MemberInfo member, object target, object? value, Type valueType, Action<object?> onChange, int depth)
    {
        var min = (MinAttribute)attr;
        var maxAttr = member.GetCustomAttribute<MaxAttribute>();

        if (valueType == typeof(float))
        {
            float f = (float)(value ?? 0f);
            var nf = Origami.NumericField<float>(paper, $"{id}_nf", f, v =>
            {
                if (v < min.Min) v = min.Min;
                if (maxAttr != null && v > maxAttr.Max) v = maxAttr.Max;
                onChange(v);
            }).Min(min.Min).MixedValue(PropertyGridRenderer.IsMixedField);
            if (maxAttr != null) nf.Max(maxAttr.Max);
            nf.Show();
            return true;
        }
        if (valueType == typeof(int))
        {
            int lo = (int)MathF.Ceiling(min.Min);
            int? hi = maxAttr != null ? (int)MathF.Floor(maxAttr.Max) : null;
            int i = (int)(value ?? 0);
            var nf = Origami.NumericField<int>(paper, $"{id}_nf", i, v =>
            {
                if (v < lo) v = lo;
                if (hi.HasValue && v > hi.Value) v = hi.Value;
                onChange(v);
            }).Min(lo).MixedValue(PropertyGridRenderer.IsMixedField);
            if (hi.HasValue) nf.Max(hi.Value);
            nf.Show();
            return true;
        }
        if (valueType == typeof(double))
        {
            double d = (double)(value ?? 0.0);
            var nf = Origami.NumericField<double>(paper, $"{id}_nf", d, v =>
            {
                if (v < min.Min) v = min.Min;
                if (maxAttr != null && v > maxAttr.Max) v = maxAttr.Max;
                onChange(v);
            }).Min(min.Min).MixedValue(PropertyGridRenderer.IsMixedField);
            if (maxAttr != null) nf.Max(maxAttr.Max);
            nf.Show();
            return true;
        }
        return false;
    }
}

/// <summary>[Multiline] or [Multiline(lines)] - string control as a fixed-height text area.</summary>
public class MultilineAttributeHandler : OrigamiUI.AttributeHandler
{
    public override bool HandlesControlDraw => true;

    public override bool OnDrawControl(Paper paper, string id, Attribute attr,
        MemberInfo member, object target, object? value, Type valueType, Action<object?> onChange, int depth)
    {
        if (valueType != typeof(string)) return false;
        var multiline = (MultilineAttribute)attr;
        Origami.TextArea(paper, $"{id}_ta", (string?)value ?? "", v => onChange(v), multiline.Lines).Show();
        return true;
    }
}

/// <summary>
/// [Delayed] - the control writes back only when the edit is committed with Enter; Escape reverts.
/// Supports string / float / int / double members.
/// </summary>
public class DelayedAttributeHandler : OrigamiUI.AttributeHandler
{
    private readonly Dictionary<string, string> _buffers = new();

    public override bool HandlesControlDraw => true;

    public override bool OnDrawControl(Paper paper, string id, Attribute attr,
        MemberInfo member, object target, object? value, Type valueType, Action<object?> onChange, int depth)
    {
        if (valueType != typeof(string) && valueType != typeof(float) && valueType != typeof(int) && valueType != typeof(double))
            return false;

        string current = value switch
        {
            null => "",
            float f => f.ToString("R", CultureInfo.InvariantCulture),
            double d => d.ToString("R", CultureInfo.InvariantCulture),
            int i => i.ToString(CultureInfo.InvariantCulture),
            _ => (string)value,
        };
        bool editing = _buffers.TryGetValue(id, out string? buffer);
        string shown = editing ? buffer! : current;

        Origami.TextField(paper, $"{id}_tf", shown, v => _buffers[id] = v ?? "").Show();

        if (editing)
        {
            if (paper.IsKeyPressed(PaperKey.Enter) || paper.IsKeyPressed(PaperKey.KeypadEnter))
            {
                Commit(valueType, buffer!, current, onChange);
                _buffers.Remove(id);
            }
            else if (paper.IsKeyPressed(PaperKey.Escape))
            {
                _buffers.Remove(id);
            }
        }

        return true;
    }

    private static void Commit(Type type, string text, string current, Action<object?> onChange)
    {
        if (type == typeof(string))
        {
            onChange(text);
            return;
        }
        if (text == current) return;
        if (type == typeof(float) && float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float f))
            onChange(f);
        else if (type == typeof(int) && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i))
            onChange(i);
        else if (type == typeof(double) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
            onChange(d);
    }
}

/// <summary>
/// Registers all built-in attribute handlers with the Origami AttributeHandlerRegistry.
/// Called once at editor startup.
/// </summary>
public static class BuiltInAttributeHandlers
{
    public static void Register(AttributeHandlerRegistry registry)
    {
        // Structural / Decoration
        registry.Register<HeaderAttribute>(new HeaderAttributeHandler());
        registry.Register<SpaceAttribute>(new SpaceAttributeHandler());
        registry.Register<TitleAttribute>(new TitleAttributeHandler());
        registry.Register<InfoBoxAttribute>(new InfoBoxAttributeHandler());
        registry.Register<PropertySpaceAttribute>(new PropertySpaceAttributeHandler());

        // Visibility & Editability
        registry.Register<ShowIfAttribute>(new ShowIfAttributeHandler());
        registry.Register<HideIfAttribute>(new HideIfAttributeHandler());
        registry.Register<EnableIfAttribute>(new EnableIfAttributeHandler());
        registry.Register<DisableIfAttribute>(new DisableIfAttributeHandler());
        registry.Register<ReadOnlyAttribute>(new ReadOnlyAttributeHandler());
        registry.Register<DisableInPlayModeAttribute>(new DisableInPlayModeAttributeHandler());
        registry.Register<DisableInEditorModeAttribute>(new DisableInEditorModeAttributeHandler());
        registry.Register<HideInPlayModeAttribute>(new HideInPlayModeAttributeHandler());
        registry.Register<HideInEditorModeAttribute>(new HideInEditorModeAttributeHandler());

        // Validation
        registry.Register<RequiredAttribute>(new RequiredAttributeHandler());
        registry.Register<ValidateInputAttribute>(new ValidateInputAttributeHandler());

        // Controls
        registry.Register<RangeAttribute>(new RangeAttributeHandler());
        registry.Register<TextAreaAttribute>(new TextAreaAttributeHandler());
        registry.Register<MinAttribute>(new MinAttributeHandler());
        registry.Register<MaxAttribute>(new MaxAttributeHandler());
        registry.Register<MultilineAttribute>(new MultilineAttributeHandler());
        registry.Register<DelayedAttribute>(new DelayedAttributeHandler());
        registry.Register<MinMaxSliderAttribute>(new MinMaxSliderAttributeHandler());
        registry.Register<ProgressBarAttribute>(new ProgressBarAttributeHandler());
        registry.Register<EnumToggleButtonsAttribute>(new EnumToggleButtonsAttributeHandler());
        registry.Register<ValueDropdownAttribute>(new ValueDropdownAttributeHandler());
        registry.Register<DisplayAsStringAttribute>(new DisplayAsStringAttributeHandler());
        registry.Register<FolderPathAttribute>(new FolderPathAttributeHandler());
        registry.Register<FilePathAttribute>(new FilePathAttributeHandler());
        registry.Register<DatePickerAttribute>(new DatePickerAttributeHandler());
    }
}
