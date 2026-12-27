// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;

using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;

namespace XEngine.Editor.GUI;

/// <summary>
/// Play-mode query hook used by Play/Editor mode visibility and editability attributes.
/// Tests may temporarily override <see cref="IsPlayingOverride"/> without mutating engine runtime state.
/// </summary>
internal static class InspectorPlayModeState
{
    [ThreadStatic] internal static bool? IsPlayingOverride;
    internal static bool IsPlaying => IsPlayingOverride ?? Application.IsPlaying;
}

/// <summary>[Title("...", "subtitle", ...)] - draws a rich section title above a member.</summary>
public sealed class TitleAttributeHandler : AttributeHandler
{
    public override bool OnBeforeDrawMember(Paper paper, string id, Attribute attr, MemberInfo member, object target, int depth)
    {
        var t = (TitleAttribute)attr;
        string title = InspectorExpressionResolver.IsDynamicString(t.Title)
            ? InspectorExpressionResolver.ResolveString(t.Title, target)
            : t.Title;
        string? subtitle = string.IsNullOrEmpty(t.Subtitle)
            ? null
            : (InspectorExpressionResolver.IsDynamicString(t.Subtitle)
                ? InspectorExpressionResolver.ResolveString(t.Subtitle, target)
                : t.Subtitle);

        PropertyGridRenderer.DrawSectionTitle(
            paper,
            PropertyGridRenderer.InternFieldId(id, "title"),
            title,
            subtitle,
            InspectorMetadataBridge.MapTitleAlignment(t.TitleAlignment),
            t.HorizontalLine,
            t.Bold);
        return true;
    }
}

/// <summary>[InfoBox("...", InfoMessageType, VisibleIf)] - draws a semantic callout banner above a member.</summary>
public sealed class InfoBoxAttributeHandler : AttributeHandler
{
    public override bool OnBeforeDrawMember(Paper paper, string id, Attribute attr, MemberInfo member, object target, int depth)
    {
        var box = (InfoBoxAttribute)attr;
        if (!string.IsNullOrEmpty(box.VisibleIf)
            && !InspectorExpressionResolver.EvaluateCondition(box.VisibleIf, false, null, target, defaultIfMissing: true))
            return true;

        string msg = InspectorExpressionResolver.IsDynamicString(box.Message)
            ? InspectorExpressionResolver.ResolveString(box.Message, target)
            : box.Message;

        InspectorMetadataBridge.DrawInfoBox(paper, PropertyGridRenderer.InternFieldId(id, "ib"), msg, box.InfoMessageType);
        return true;
    }
}

/// <summary>[PropertySpace(before, after)] - adds vertical spacing before and/or after a member.</summary>
public sealed class PropertySpaceAttributeHandler : AttributeHandler
{
    public override bool OnBeforeDrawMember(Paper paper, string id, Attribute attr, MemberInfo member, object target, int depth)
    {
        var sp = (PropertySpaceAttribute)attr;
        if (sp.SpaceBefore > 0f)
            paper.Box(PropertyGridRenderer.InternFieldId(id, "psb")).Height(sp.SpaceBefore).IsNotInteractable();
        return true;
    }

    public override void OnAfterDrawMember(Paper paper, string id, Attribute attr, MemberInfo member, object target, int depth)
    {
        var sp = (PropertySpaceAttribute)attr;
        if (sp.SpaceAfter > 0f)
            paper.Box(PropertyGridRenderer.InternFieldId(id, "psa")).Height(sp.SpaceAfter).IsNotInteractable();
    }
}

/// <summary>[HideIf("memberOrExpr")] / [HideIf("member", value)] - inverse of [ShowIf].</summary>
public sealed class HideIfAttributeHandler : AttributeHandler
{
    public override bool ShouldDraw(Attribute attr, MemberInfo member, object target)
    {
        var hideIf = (HideIfAttribute)attr;
        bool shouldHide = InspectorExpressionResolver.EvaluateCondition(
            hideIf.ConditionMember, hideIf.HasOptionalValue, hideIf.OptionalValue, target, defaultIfMissing: false);
        return !shouldHide;
    }
}

/// <summary>[DisableIf("memberOrExpr")] / [DisableIf("member", value)] - inverse of [EnableIf]. Re-entrant.</summary>
public sealed class DisableIfAttributeHandler : AttributeHandler
{
    [ThreadStatic] private static Stack<bool>? t_pushed;

    public override bool OnBeforeDrawMember(Paper paper, string id, Attribute attr, MemberInfo member, object target, int depth)
    {
        var disableIf = (DisableIfAttribute)attr;
        bool disabled = InspectorExpressionResolver.EvaluateCondition(
            disableIf.ConditionMember, disableIf.HasOptionalValue, disableIf.OptionalValue, target, defaultIfMissing: false);

        (t_pushed ??= new Stack<bool>()).Push(disabled);
        if (disabled) Origami.BeginReadOnly();
        return true;
    }

    public override void OnAfterDrawMember(Paper paper, string id, Attribute attr, MemberInfo member, object target, int depth)
    {
        if (t_pushed is { Count: > 0 } && t_pushed.Pop())
            Origami.EndReadOnly();
    }
}

/// <summary>[DisableInPlayMode] - greys out the member while playing.</summary>
public sealed class DisableInPlayModeAttributeHandler : AttributeHandler
{
    [ThreadStatic] private static Stack<bool>? t_pushed;

    public override bool OnBeforeDrawMember(Paper paper, string id, Attribute attr, MemberInfo member, object target, int depth)
    {
        bool pushed = InspectorPlayModeState.IsPlaying;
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

/// <summary>[DisableInEditorMode] - greys out the member while not playing.</summary>
public sealed class DisableInEditorModeAttributeHandler : AttributeHandler
{
    [ThreadStatic] private static Stack<bool>? t_pushed;

    public override bool OnBeforeDrawMember(Paper paper, string id, Attribute attr, MemberInfo member, object target, int depth)
    {
        bool pushed = !InspectorPlayModeState.IsPlaying;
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

/// <summary>[HideInPlayMode] - hides the member while playing.</summary>
public sealed class HideInPlayModeAttributeHandler : AttributeHandler
{
    public override bool ShouldDraw(Attribute attr, MemberInfo member, object target)
        => !InspectorPlayModeState.IsPlaying;
}

/// <summary>[HideInEditorMode] - hides the member while not playing.</summary>
public sealed class HideInEditorModeAttributeHandler : AttributeHandler
{
    public override bool ShouldDraw(Attribute attr, MemberInfo member, object target)
        => InspectorPlayModeState.IsPlaying;
}

/// <summary>[Required] - renders an error/warning banner when a reference, string, AssetRef, or list is missing/empty.</summary>
public sealed class RequiredAttributeHandler : AttributeHandler
{
    public override bool OnBeforeDrawMember(Paper paper, string id, Attribute attr, MemberInfo member, object target, int depth)
    {
        var req = (RequiredAttribute)attr;
        if (!TryReadMemberValue(member, target, out object? value, out _))
            return true;

        bool missing = value switch
        {
            null => true,
            string s => string.IsNullOrWhiteSpace(s),
            IAssetRef ar => ar.AssetID == Guid.Empty && ar.GetInstance() == null,
            ICollection col => col.Count == 0,
            _ => false,
        };

        if (!missing) return true;

        string label = InspectorMetadataBridge.ResolveMemberLabel(member, target)
            ?? PropertyGridRenderer.FormatFieldName(member.Name);
        string msg = !string.IsNullOrEmpty(req.ErrorMessage)
            ? InspectorExpressionResolver.ResolveString(req.ErrorMessage, target, value)
            : $"{label} is required.";

        InspectorMetadataBridge.DrawInfoBox(paper, PropertyGridRenderer.InternFieldId(id, "req"), msg, req.MessageType);
        return true;
    }

    internal static bool TryReadMemberValue(MemberInfo member, object target, out object? value, out Type valueType)
    {
        value = null;
        valueType = typeof(object);
        try
        {
            if (member is FieldInfo f)
            {
                value = f.GetValue(target);
                valueType = f.FieldType;
                return true;
            }
            if (member is PropertyInfo p && p.GetMethod != null)
            {
                value = p.GetValue(target);
                valueType = p.PropertyType;
                return true;
            }
        }
        catch { }
        return false;
    }
}

/// <summary>[ValidateInput] - invokes a validation predicate or @expr and renders a banner when invalid.</summary>
public sealed class ValidateInputAttributeHandler : AttributeHandler
{
    public override bool OnBeforeDrawMember(Paper paper, string id, Attribute attr, MemberInfo member, object target, int depth)
    {
        var valAttr = (ValidateInputAttribute)attr;
        if (!RequiredAttributeHandler.TryReadMemberValue(member, target, out object? value, out Type valueType))
            return true;

        string label = InspectorMetadataBridge.ResolveMemberLabel(member, target)
            ?? PropertyGridRenderer.FormatFieldName(member.Name);

        bool valid = InspectorExpressionResolver.EvaluateValidation(
            valAttr, target, value, valueType, label, out string msg, out InfoMessageType severity);

        if (!valid)
            InspectorMetadataBridge.DrawInfoBox(paper, PropertyGridRenderer.InternFieldId(id, "val"), msg, severity);

        return true;
    }
}
