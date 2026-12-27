// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

namespace XEngine.Runtime;

/// <summary>Alignment options for <see cref="TitleAttribute"/> and <see cref="TitleGroupAttribute"/>.</summary>
public enum TitleAlignments
{
    Left,
    Centered,
    Right,
    Split,
}

/// <summary>Semantic severity level for <see cref="InfoBoxAttribute"/>, <see cref="RequiredAttribute"/>, and <see cref="ValidateInputAttribute"/>.</summary>
public enum InfoMessageType
{
    None,
    Info,
    Warning,
    Error,
}

/// <summary>
/// Overrides the display label of a field, property, enum entry, button method, or type in the
/// inspector. Supports static text (including localized remarks/titles) as well as dynamic member
/// lookups (<c>"$MemberName"</c>) and safe inline expressions (<c>"@Name"</c>).
/// </summary>
[AttributeUsage(
    AttributeTargets.Field |
    AttributeTargets.Property |
    AttributeTargets.Method |
    AttributeTargets.Class |
    AttributeTargets.Struct |
    AttributeTargets.Enum,
    AllowMultiple = false)]
public sealed class LabelTextAttribute : Attribute
{
    public string? Text { get; }

    /// <summary>When true, nicifies the resolved text (camelCase to Title Case).</summary>
    public bool NicifyText { get; set; }

    public LabelTextAttribute(string? text) => Text = text;

    public LabelTextAttribute(string? text, bool nicifyText)
    {
        Text = text;
        NicifyText = nicifyText;
    }
}

/// <summary>Hides the left label column for a member (or all members of a type), letting the control use full width.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Class | AttributeTargets.Struct)]
public sealed class HideLabelAttribute : Attribute { }

/// <summary>Overrides the label column width (in logical pixels) for a member or all members inside a type.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Class | AttributeTargets.Struct)]
public sealed class LabelWidthAttribute : Attribute
{
    public float Width { get; }
    public LabelWidthAttribute(float width) => Width = width;
}

/// <summary>
/// Draws a compact unit or remark label to the right of (or overlaid inside the right side of)
/// the field control. Supports dynamic <c>"$Member"</c> / <c>"@Expr"</c> text.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class SuffixLabelAttribute : Attribute
{
    public string Label { get; }
    public bool Overlay { get; set; }

    public SuffixLabelAttribute(string label, bool overlay = false)
    {
        Label = label;
        Overlay = overlay;
    }
}

/// <summary>
/// Draws a rich section title (with optional subtitle, alignment, and horizontal divider line)
/// above the annotated member. Supports dynamic <c>"$Member"</c> / <c>"@Expr"</c> text.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Method, AllowMultiple = true)]
public sealed class TitleAttribute : Attribute
{
    public string Title { get; }
    public string? Subtitle { get; set; }
    public TitleAlignments TitleAlignment { get; set; }
    public bool HorizontalLine { get; set; }
    public bool Bold { get; set; }

    public TitleAttribute(
        string title,
        string? subtitle = null,
        TitleAlignments titleAlignment = TitleAlignments.Left,
        bool horizontalLine = true,
        bool bold = true)
    {
        Title = title;
        Subtitle = subtitle;
        TitleAlignment = titleAlignment;
        HorizontalLine = horizontalLine;
        Bold = bold;
    }
}

/// <summary>
/// Displays a semantic callout banner (Info / Warning / Error / None) above a member or at the top
/// of a class/struct in the inspector. Supports dynamic message text and optional <see cref="VisibleIf"/> condition.
/// </summary>
[AttributeUsage(
    AttributeTargets.Field |
    AttributeTargets.Property |
    AttributeTargets.Method |
    AttributeTargets.Class |
    AttributeTargets.Struct,
    AllowMultiple = true)]
public sealed class InfoBoxAttribute : Attribute
{
    public string Message { get; }
    public InfoMessageType InfoMessageType { get; set; }
    public string? VisibleIf { get; set; }

    public InfoBoxAttribute(
        string message,
        InfoMessageType infoMessageType = InfoMessageType.Info,
        string? visibleIf = null)
    {
        Message = message;
        InfoMessageType = infoMessageType;
        VisibleIf = visibleIf;
    }

    public InfoBoxAttribute(string message, string? visibleIf)
    {
        Message = message;
        InfoMessageType = InfoMessageType.Info;
        VisibleIf = visibleIf;
    }
}

/// <summary>Displays the field or property value as a read-only formatted string instead of an editable control.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class DisplayAsStringAttribute : Attribute
{
    public bool Overflow { get; set; }
    public float FontSize { get; set; }

    public DisplayAsStringAttribute(bool overflow = true) => Overflow = overflow;
}

/// <summary>
/// Tints the member's label or button in the inspector. Accepts normalized RGBA values (0..1),
/// a hex color string (<c>"#RRGGBB"</c> / <c>"#RRGGBBAA"</c>), a named color, or a dynamic
/// <c>"$Member"</c> / <c>"@Expr"</c> returning a color.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Method)]
public sealed class GUIColorAttribute : Attribute
{
    public float R { get; }
    public float G { get; }
    public float B { get; }
    public float A { get; }
    public string? ColorExpression { get; }

    public GUIColorAttribute(float r, float g, float b, float a = 1f)
    {
        R = r;
        G = g;
        B = b;
        A = a;
    }

    public GUIColorAttribute(string colorOrExpression)
    {
        ColorExpression = colorOrExpression;
        R = G = B = A = 1f;
    }
}

/// <summary>Draws a nested class/struct's fields inline directly without wrapping them in an outer foldout.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Class | AttributeTargets.Struct)]
public sealed class InlinePropertyAttribute : Attribute
{
    /// <summary>Optional label width override (in pixels) for the inline child fields (0 keeps default).</summary>
    public float LabelWidth { get; set; }

    public InlinePropertyAttribute(float labelWidth = 0f) => LabelWidth = labelWidth;
}

/// <summary>Hides the polymorphic reference/type picker dropdown when drawing a nested reference object.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Class | AttributeTargets.Struct)]
public sealed class HideReferenceObjectPickerAttribute : Attribute { }

/// <summary>
/// Hides the default script/asset metadata header block (Path / Type / Asset ID) when inspecting a
/// <see cref="ScriptableObject"/> asset, presenting its fields directly.
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class HideMonoScriptAttribute : Attribute { }
