// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;

using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;

using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI;

/// <summary>
/// Connects <see cref="XEngine.Runtime"/> declarative inspector attributes (<c>[LabelText]</c>,
/// <c>[HideLabel]</c>, <c>[LabelWidth]</c>, <c>[SuffixLabel]</c>, <c>[GUIColor]</c>, <c>[Indent]</c>,
/// <c>[InlineProperty]</c>, <c>[HideReferenceObjectPicker]</c>, <c>[HideMonoScript]</c>,
/// <c>[PropertyOrder]</c>, <c>[BoxGroup]</c>/<c>[FoldoutGroup]</c>/<c>[TitleGroup]</c>/<c>[TabGroup]</c>/
/// <c>[HorizontalGroup]</c>/<c>[VerticalGroup]</c>, <c>[ListDrawerSettings]</c>, <c>[OnValueChanged]</c>,
/// <c>[Button]</c>, and class-level <c>[InfoBox]</c>) to <see cref="PropertyGridConfig"/>.
///
/// <para>All static reflection metadata is cached weakly via <see cref="ConditionalWeakTable{TKey, TValue}"/>
/// so hot-reloaded user assemblies unload cleanly without leaking.</para>
/// </summary>
public static class InspectorMetadataBridge
{
    private sealed class MemberMetaCache
    {
        public LabelTextAttribute? LabelText;
        public InspectorNameAttribute? InspectorName;
        public HideLabelAttribute? HideLabel;
        public LabelWidthAttribute? LabelWidth;
        public SuffixLabelAttribute? SuffixLabel;
        public GUIColorAttribute? GuiColor;
        public IndentAttribute? Indent;
        public InlinePropertyAttribute? InlineProperty;
        public HideReferenceObjectPickerAttribute? HideRefPicker;
        public ListDrawerSettingsAttribute? ListSettings;
        public PropertyOrderAttribute? PropertyOrder;
        public PropertyGridGroupDescriptor[]? Groups;
        public OnValueChangedAttribute[]? OnValueChanged;
        public ButtonAttribute? Button;
    }

    private sealed class TypeMetaCache
    {
        public string? TypeLabel;
        public bool HideMonoScript;
        public InfoBoxAttribute[]? ClassInfoBoxes;
    }

    private static readonly ConditionalWeakTable<MemberInfo, MemberMetaCache> s_memberMeta = new();
    private static readonly ConditionalWeakTable<Type, TypeMetaCache> s_typeMeta = new();

    /// <summary>Configures all metadata hooks on a <see cref="PropertyGridConfig"/> instance.</summary>
    public static void Configure(PropertyGridConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        config.ResolveMemberLabel = ResolveMemberLabel;
        config.ResolveTypeLabel = ResolveTypeLabel;
        config.ResolveEnumItemLabel = ResolveEnumItemLabel;
        config.ResolveMemberOrder = ResolveMemberOrder;
        config.ResolveMemberGroups = ResolveMemberGroups;
        config.ResolveRowOptions = ResolveRowOptions;
        config.ResolveButtonOptions = ResolveButtonOptions;
        config.ResolveHeaderHidden = ResolveHeaderHidden;
        config.OnMemberValueChanged = HandleMemberValueChanged;
        config.OnBeforeRootDraw = DrawClassInfoBoxes;
        config.ClearPlanCache();
    }

    /// <summary>Resolves the display label for a class or struct (honoring <c>[LabelText]</c>).</summary>
    public static string? ResolveTypeLabel(Type type) => GetTypeMeta(type).TypeLabel;

    /// <summary>Returns true when a class carries <see cref="HideMonoScriptAttribute"/>.</summary>
    public static bool ResolveHeaderHidden(Type type) => GetTypeMeta(type).HideMonoScript;

    /// <summary>Resolves an enum field's display name (<c>[LabelText]</c>, then <c>[InspectorName]</c>).</summary>
    public static string? ResolveEnumItemLabel(FieldInfo field)
    {
        var meta = GetMemberMeta(field);
        if (meta.LabelText != null && meta.LabelText.Text != null)
            return meta.LabelText.NicifyText
                ? PropertyGridRenderer.FormatFieldName(meta.LabelText.Text)
                : meta.LabelText.Text;

        if (meta.InspectorName != null && !string.IsNullOrEmpty(meta.InspectorName.DisplayName))
            return meta.InspectorName.DisplayName;

        return null;
    }

    /// <summary>Resolves a member's display label, evaluating dynamic <c>$Member</c> / <c>@Expr</c> specs.</summary>
    public static string? ResolveMemberLabel(MemberInfo member, object target)
    {
        var meta = GetMemberMeta(member);
        if (meta.LabelText != null)
        {
            if (meta.LabelText.Text == null)
                return null; // fall back to nicified default

            string resolved = InspectorExpressionResolver.IsDynamicString(meta.LabelText.Text)
                ? InspectorExpressionResolver.ResolveString(meta.LabelText.Text, target)
                : meta.LabelText.Text;

            return meta.LabelText.NicifyText
                ? PropertyGridRenderer.FormatFieldName(resolved)
                : resolved;
        }

        if (meta.InspectorName != null && !string.IsNullOrEmpty(meta.InspectorName.DisplayName))
            return meta.InspectorName.DisplayName;

        return null;
    }

    /// <summary>Resolves <see cref="PropertyOrderAttribute.Order"/> (0 when absent).</summary>
    public static float ResolveMemberOrder(MemberInfo member)
        => GetMemberMeta(member).PropertyOrder?.Order ?? 0f;

    /// <summary>Resolves cached layout group descriptors for a member.</summary>
    public static PropertyGridGroupDescriptor[]? ResolveMemberGroups(MemberInfo member)
        => GetMemberMeta(member).Groups;

    /// <summary>Populates <see cref="PropertyGridRowOptions"/> for a field, property, method, or type.</summary>
    public static void ResolveRowOptions(MemberInfo member, object target, ref PropertyGridRowOptions options)
    {
        var meta = GetMemberMeta(member);

        if (meta.HideLabel != null)
            options.HideLabel = true;
        else if (meta.LabelText != null && meta.LabelText.Text != null && meta.LabelText.Text.Length == 0)
            options.HideLabel = true;

        if (meta.LabelWidth != null && meta.LabelWidth.Width > 0f)
            options.LabelWidthOverride = meta.LabelWidth.Width;

        if (meta.SuffixLabel != null && !string.IsNullOrEmpty(meta.SuffixLabel.Label))
        {
            options.SuffixLabel = InspectorExpressionResolver.IsDynamicString(meta.SuffixLabel.Label)
                ? InspectorExpressionResolver.ResolveString(meta.SuffixLabel.Label, target)
                : meta.SuffixLabel.Label;
            options.SuffixOverlay = meta.SuffixLabel.Overlay;
        }

        if (meta.GuiColor != null)
        {
            Color? c = InspectorExpressionResolver.ResolveColor(meta.GuiColor, target);
            if (c.HasValue) options.TintColor = c.Value;
        }

        if (meta.Indent != null && meta.Indent.IndentLevel > 0)
            options.IndentLevel += meta.Indent.IndentLevel;

        if (meta.InlineProperty != null)
        {
            options.InlineProperty = true;
            if (meta.InlineProperty.LabelWidth > 0f)
                options.InlineLabelWidth = meta.InlineProperty.LabelWidth;
        }

        if (meta.HideRefPicker != null)
            options.HideReferenceObjectPicker = true;

        // Also check type-level [InlineProperty] / [HideReferenceObjectPicker] on a field's or property's value type.
        Type? valueType = member switch
        {
            FieldInfo f => f.FieldType,
            PropertyInfo p => p.PropertyType,
            _ => null,
        };
        if (valueType != null && !valueType.IsPrimitive && valueType != typeof(string) && !valueType.IsEnum)
        {
            var vtMeta = GetMemberMeta(valueType);
            if (vtMeta.InlineProperty != null)
            {
                options.InlineProperty = true;
                if (vtMeta.InlineProperty.LabelWidth > 0f && options.InlineLabelWidth <= 0f)
                    options.InlineLabelWidth = vtMeta.InlineProperty.LabelWidth;
            }
            if (vtMeta.HideRefPicker != null)
                options.HideReferenceObjectPicker = true;
        }

        if (meta.ListSettings != null)
            options.ListOptions = BuildListOptions(meta.ListSettings);
    }

    /// <summary>Resolves button presentation options from <c>[Button]</c>, <c>[LabelText]</c>, and <c>[GUIColor]</c>.</summary>
    public static PropertyGridButtonOptions? ResolveButtonOptions(MethodInfo method, object target)
    {
        var meta = GetMemberMeta(method);
        if (meta.Button == null) return null;

        string? label = null;
        if (!string.IsNullOrEmpty(meta.Button.Label))
        {
            label = InspectorExpressionResolver.IsDynamicString(meta.Button.Label)
                ? InspectorExpressionResolver.ResolveString(meta.Button.Label, target)
                : meta.Button.Label;
        }
        else
        {
            label = ResolveMemberLabel(method, target);
        }

        Color? tint = meta.GuiColor != null
            ? InspectorExpressionResolver.ResolveColor(meta.GuiColor, target)
            : null;

        return new PropertyGridButtonOptions
        {
            Label = label,
            Height = meta.Button.ButtonHeight > 0 ? meta.Button.ButtonHeight : 0f,
            TintColor = tint,
        };
    }

    private static void HandleMemberValueChanged(MemberInfo member, object target, object? newValue)
    {
        var callbacks = GetMemberMeta(member).OnValueChanged;
        if (callbacks == null || callbacks.Length == 0) return;

        Type valueType = member switch
        {
            FieldInfo f => f.FieldType,
            PropertyInfo p => p.PropertyType,
            _ => newValue?.GetType() ?? typeof(object),
        };

        for (int i = 0; i < callbacks.Length; i++)
            InspectorExpressionResolver.InvokeValueChanged(callbacks[i].Action, target, newValue, valueType);
    }

    private static void DrawClassInfoBoxes(Paper paper, string id, object target, int depth)
    {
        var boxes = GetTypeMeta(target.GetType()).ClassInfoBoxes;
        if (boxes == null || boxes.Length == 0) return;

        for (int i = 0; i < boxes.Length; i++)
        {
            var box = boxes[i];
            if (!string.IsNullOrEmpty(box.VisibleIf)
                && !InspectorExpressionResolver.EvaluateCondition(box.VisibleIf, false, null, target, defaultIfMissing: true))
                continue;

            string msg = InspectorExpressionResolver.ResolveString(box.Message, target);
            DrawInfoBox(paper, PropertyGridRenderer.InternFieldId(id, "cib_" + i), msg, box.InfoMessageType);
        }
    }

    /// <summary>Draws a semantic callout banner (Info / Warning / Error / None) with word-wrapped text.</summary>
    public static void DrawInfoBox(Paper paper, string id, string message, InfoMessageType severity)
    {
        var theme = Origami.Current;
        var m = theme.Metrics;
        var font = theme.Font;
        if (font == null) return;

        Color accent;
        IOrigamiIcon? icon;
        switch (severity)
        {
            case InfoMessageType.Warning:
                accent = theme.Amber.C500;
                icon = OrigamiIconSet.Warning;
                break;
            case InfoMessageType.Error:
                accent = theme.Red.C500;
                icon = OrigamiIconSet.Danger;
                break;
            case InfoMessageType.Info:
                accent = theme.Blue.C500;
                icon = OrigamiIconSet.Info;
                break;
            default:
                accent = theme.Ink.C300;
                icon = null;
                break;
        }

        Color bg = severity == InfoMessageType.None
            ? Color.FromArgb(20, 255, 255, 255)
            : Color.FromArgb(26, accent.R, accent.G, accent.B);
        Color border = severity == InfoMessageType.None
            ? theme.BorderSoft
            : Color.FromArgb(95, accent.R, accent.G, accent.B);

        float padX = PropertyGridRenderer.InHorizontalGroup ? 0f : m.PaddingLarge;
        float indent = PropertyGridRenderer.CurrentRowOptions.IndentLevel > 0
            ? PropertyGridRenderer.CurrentRowOptions.IndentLevel * 14f
            : 0f;

        using (paper.Box(PropertyGridRenderer.InternFieldId(id, "w"))
            .Width(UnitValue.Stretch()).Height(UnitValue.Auto)
            .Padding(padX + indent, padX, 2f, 2f).Enter())
        using (paper.Row(id)
            .Width(UnitValue.Stretch()).Height(UnitValue.Auto).MinHeight(26f)
            .Rounded(6f).BackgroundColor(bg)
            .BorderColor(border).BorderWidth(1f)
            .Padding(8f, 8f, 5f, 5f).RowBetween(7f).Enter())
        {
            if (icon != null)
            {
                paper.Box(PropertyGridRenderer.InternFieldId(id, "ic"))
                    .Width(15f).Height(16f)
                    .Margin(0f, 0f, 1f, 0f)
                    .IsNotInteractable()
                    .Icon(paper, icon, accent, size: 14f);
            }

            paper.Box(PropertyGridRenderer.InternFieldId(id, "txt"))
                .Width(UnitValue.Stretch()).Height(UnitValue.Auto)
                .IsNotInteractable()
                .Text(message ?? string.Empty, font)
                .TextColor(theme.Ink.C500)
                .FontSize(MathF.Max(10.5f, (m.Fields?.FontSize ?? m.FontSize) - 0.5f))
                .Alignment(XEngine.PaperUI.TextAlignment.Left)
                .Wrap(XEngine.Scribe.TextWrapMode.Wrap);
        }
    }

    private static PropertyGridListOptions BuildListOptions(ListDrawerSettingsAttribute attr)
    {
        var opts = new PropertyGridListOptions
        {
            ShowFoldout = attr.HasShowFoldout ? attr.ShowFoldout : true,
            DefaultExpanded = attr.HasDefaultExpanded ? attr.DefaultExpanded : null,
            HideAddButton = attr.HideAddButton,
            HideRemoveButton = attr.HideRemoveButton,
            IsReadOnly = attr.IsReadOnly,
            DraggableItems = attr.DraggableItems,
            ShowIndexLabels = attr.ShowIndexLabels,
            ShowItemCount = attr.ShowItemCount,
        };

        if (!string.IsNullOrWhiteSpace(attr.ListElementLabelName))
        {
            string labelSpec = attr.ListElementLabelName;
            opts.ResolveElementLabel = elem => InspectorExpressionResolver.ResolveElementLabel(labelSpec, elem);
        }

        if (!string.IsNullOrWhiteSpace(attr.CustomAddFunction))
        {
            string addFn = attr.CustomAddFunction;
            opts.CustomAdd = owner => InspectorExpressionResolver.TryInvokeCustomAdd(addFn, owner, out object? created) ? created : null;
        }

        if (!string.IsNullOrWhiteSpace(attr.CustomRemoveIndexFunction))
        {
            string rmFn = attr.CustomRemoveIndexFunction;
            opts.CustomRemoveAt = (owner, idx) => InspectorExpressionResolver.TryInvokeCustomRemoveIndex(rmFn, owner, idx);
        }

        return opts;
    }

    // ── Reflection Cache Builders ────────────────────────────────────────

    private static MemberMetaCache GetMemberMeta(MemberInfo member)
        => s_memberMeta.GetValue(member, static m =>
        {
            var cache = new MemberMetaCache();
            object[] raw = m.GetCustomAttributes(inherit: true);
            List<PropertyGridGroupDescriptor>? groups = null;
            List<OnValueChangedAttribute>? onChanged = null;

            for (int i = 0; i < raw.Length; i++)
            {
                switch (raw[i])
                {
                    case LabelTextAttribute lt: cache.LabelText = lt; break;
                    case InspectorNameAttribute ins: cache.InspectorName = ins; break;
                    case HideLabelAttribute hl: cache.HideLabel = hl; break;
                    case LabelWidthAttribute lw: cache.LabelWidth = lw; break;
                    case SuffixLabelAttribute sl: cache.SuffixLabel = sl; break;
                    case GUIColorAttribute gc: cache.GuiColor = gc; break;
                    case IndentAttribute ind: cache.Indent = ind; break;
                    case InlinePropertyAttribute inl: cache.InlineProperty = inl; break;
                    case HideReferenceObjectPickerAttribute hrp: cache.HideRefPicker = hrp; break;
                    case ListDrawerSettingsAttribute lds: cache.ListSettings = lds; break;
                    case PropertyOrderAttribute po: cache.PropertyOrder = po; break;
                    case ButtonAttribute btn: cache.Button = btn; break;
                    case OnValueChangedAttribute ovc:
                        onChanged ??= new List<OnValueChangedAttribute>();
                        onChanged.Add(ovc);
                        break;
                    case PropertyGroupAttribute grp:
                        groups ??= new List<PropertyGridGroupDescriptor>();
                        groups.Add(ConvertGroupAttribute(grp));
                        break;
                }
            }

            if (groups != null) cache.Groups = groups.ToArray();
            if (onChanged != null) cache.OnValueChanged = onChanged.ToArray();
            return cache;
        });

    private static TypeMetaCache GetTypeMeta(Type type)
        => s_typeMeta.GetValue(type, static t =>
        {
            var cache = new TypeMetaCache();
            object[] raw = t.GetCustomAttributes(inherit: true);
            List<InfoBoxAttribute>? infoBoxes = null;

            for (int i = 0; i < raw.Length; i++)
            {
                switch (raw[i])
                {
                    case LabelTextAttribute lt when lt.Text != null && lt.Text.Length > 0:
                        cache.TypeLabel = lt.NicifyText ? PropertyGridRenderer.FormatFieldName(lt.Text) : lt.Text;
                        break;
                    case HideMonoScriptAttribute:
                        cache.HideMonoScript = true;
                        break;
                    case InfoBoxAttribute ib:
                        infoBoxes ??= new List<InfoBoxAttribute>();
                        infoBoxes.Add(ib);
                        break;
                }
            }

            if (infoBoxes != null) cache.ClassInfoBoxes = infoBoxes.ToArray();
            return cache;
        });

    private static PropertyGridGroupDescriptor ConvertGroupAttribute(PropertyGroupAttribute attr)
    {
        switch (attr)
        {
            case BoxGroupAttribute box:
                return new PropertyGridGroupDescriptor
                {
                    Kind = PropertyGridGroupKind.Box,
                    GroupPath = box.GroupID,
                    GroupName = box.GroupName,
                    Order = box.Order,
                    ShowLabel = box.ShowLabel,
                    CenterLabel = box.CenterLabel,
                };
            case FoldoutGroupAttribute fold:
                return new PropertyGridGroupDescriptor
                {
                    Kind = PropertyGridGroupKind.Foldout,
                    GroupPath = fold.GroupID,
                    GroupName = fold.GroupName,
                    Order = fold.Order,
                    DefaultExpanded = fold.Expanded,
                    HasDefinedExpanded = fold.HasDefinedExpanded,
                };
            case TitleGroupAttribute title:
                return new PropertyGridGroupDescriptor
                {
                    Kind = PropertyGridGroupKind.Title,
                    GroupPath = title.GroupID,
                    GroupName = title.GroupName,
                    Order = title.Order,
                    Subtitle = title.Subtitle,
                    TitleAlignment = MapTitleAlignment(title.Alignment),
                    HorizontalLine = title.HorizontalLine,
                    BoldTitle = title.BoldTitle,
                    Indent = title.Indent,
                };
            case TabGroupAttribute tab:
                return new PropertyGridGroupDescriptor
                {
                    Kind = PropertyGridGroupKind.Tab,
                    GroupPath = tab.GroupID,
                    GroupName = tab.GroupName,
                    TabName = tab.TabName,
                    Order = tab.Order,
                };
            case HorizontalGroupAttribute horiz:
                return new PropertyGridGroupDescriptor
                {
                    Kind = PropertyGridGroupKind.Horizontal,
                    GroupPath = horiz.GroupID,
                    GroupName = horiz.GroupName,
                    Order = horiz.Order,
                    Width = horiz.Width,
                    MarginLeft = horiz.MarginLeft,
                    MarginRight = horiz.MarginRight,
                    LabelWidth = horiz.LabelWidth,
                    Gap = horiz.Gap,
                };
            case VerticalGroupAttribute vert:
                return new PropertyGridGroupDescriptor
                {
                    Kind = PropertyGridGroupKind.Vertical,
                    GroupPath = vert.GroupID,
                    GroupName = vert.GroupName,
                    Order = vert.Order,
                    PaddingTop = vert.PaddingTop,
                    PaddingBottom = vert.PaddingBottom,
                };
            default:
                return new PropertyGridGroupDescriptor
                {
                    Kind = PropertyGridGroupKind.Vertical,
                    GroupPath = attr.GroupID,
                    GroupName = attr.GroupName,
                    Order = attr.Order,
                };
        }
    }

    internal static PropertyGridTitleAlignment MapTitleAlignment(TitleAlignments alignment) => alignment switch
    {
        TitleAlignments.Centered => PropertyGridTitleAlignment.Centered,
        TitleAlignments.Right => PropertyGridTitleAlignment.Right,
        TitleAlignments.Split => PropertyGridTitleAlignment.Split,
        _ => PropertyGridTitleAlignment.Left,
    };
}
