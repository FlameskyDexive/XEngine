// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

namespace XEngine.Runtime;

/// <summary>
/// Base class for layout grouping attributes in the inspector. Group paths use <c>'/'</c> to nest
/// groups hierarchically (e.g. <c>"Combat/Damage"</c>).
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Method, AllowMultiple = true)]
public abstract class PropertyGroupAttribute : Attribute
{
    /// <summary>Full normalized group path (e.g. <c>"Combat/Damage"</c>).</summary>
    public string GroupID { get; }

    /// <summary>Display name of the leaf group segment (e.g. <c>"Damage"</c>).</summary>
    public string GroupName { get; }

    /// <summary>Optional explicit sort order for this group (default 0 uses the first member's order).</summary>
    public float Order { get; set; }

    protected PropertyGroupAttribute(string groupId, float order = 0f)
    {
        string normalized = string.IsNullOrWhiteSpace(groupId) ? "_DefaultGroup" : groupId.Trim().Trim('/');
        GroupID = normalized;
        int slash = normalized.LastIndexOf('/');
        GroupName = slash >= 0 ? normalized[(slash + 1)..] : normalized;
        Order = order;
    }
}

/// <summary>Groups annotated members inside a bordered box card with an optional header label.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Method, AllowMultiple = true)]
public sealed class BoxGroupAttribute : PropertyGroupAttribute
{
    public bool ShowLabel { get; set; }
    public bool CenterLabel { get; set; }

    public BoxGroupAttribute(string group = "_DefaultBox", bool showLabel = true, bool centerLabel = false, float order = 0f)
        : base(group, order)
    {
        ShowLabel = showLabel;
        CenterLabel = centerLabel;
    }
}

/// <summary>Groups annotated members inside a collapsible foldout section.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Method, AllowMultiple = true)]
public sealed class FoldoutGroupAttribute : PropertyGroupAttribute
{
    public bool Expanded { get; set; }
    public bool HasDefinedExpanded { get; }

    public FoldoutGroupAttribute(string groupName, float order = 0f)
        : base(groupName, order)
    {
    }

    public FoldoutGroupAttribute(string groupName, bool expanded, float order = 0f)
        : base(groupName, order)
    {
        Expanded = expanded;
        HasDefinedExpanded = true;
    }
}

/// <summary>Groups annotated members beneath a rich section title with optional subtitle and indentation.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Method, AllowMultiple = true)]
public sealed class TitleGroupAttribute : PropertyGroupAttribute
{
    public string? Subtitle { get; set; }
    public TitleAlignments Alignment { get; set; }
    public bool HorizontalLine { get; set; }
    public bool BoldTitle { get; set; }
    public bool Indent { get; set; }

    public TitleGroupAttribute(
        string title,
        string? subtitle = null,
        TitleAlignments alignment = TitleAlignments.Left,
        bool horizontalLine = true,
        bool boldTitle = true,
        bool indent = false,
        float order = 0f)
        : base(title, order)
    {
        Subtitle = subtitle;
        Alignment = alignment;
        HorizontalLine = horizontalLine;
        BoldTitle = boldTitle;
        Indent = indent;
    }
}

/// <summary>Groups annotated members into switchable tabs inside a tab strip container.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Method, AllowMultiple = true)]
public sealed class TabGroupAttribute : PropertyGroupAttribute
{
    public string TabName { get; }

    public TabGroupAttribute(string tab, float order = 0f)
        : base("_DefaultTabGroup", order)
    {
        TabName = string.IsNullOrWhiteSpace(tab) ? "Tab" : tab;
    }

    public TabGroupAttribute(string group, string tab, float order = 0f)
        : base(group, order)
    {
        TabName = string.IsNullOrWhiteSpace(tab) ? "Tab" : tab;
    }
}

/// <summary>Lays out annotated members side-by-side in a horizontal row.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Method, AllowMultiple = true)]
public sealed class HorizontalGroupAttribute : PropertyGroupAttribute
{
    /// <summary>
    /// Column width for this member: values in (0, 1] are treated as fractional weight, values &gt; 1
    /// are treated as logical pixels, and 0 stretches equally.
    /// </summary>
    public float Width { get; set; }

    public float MarginLeft { get; set; }
    public float MarginRight { get; set; }
    public float LabelWidth { get; set; }
    public float Gap { get; set; } = 6f;
    public string? Title { get; set; }

    public HorizontalGroupAttribute(
        string group = "_DefaultHorizontalGroup",
        float width = 0f,
        float marginLeft = 0f,
        float marginRight = 0f,
        float order = 0f)
        : base(group, order)
    {
        Width = width;
        MarginLeft = marginLeft;
        MarginRight = marginRight;
    }
}

/// <summary>Stacks annotated members vertically inside a column (useful for sub-columns inside a <see cref="HorizontalGroupAttribute"/>).</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Method, AllowMultiple = true)]
public sealed class VerticalGroupAttribute : PropertyGroupAttribute
{
    public float PaddingTop { get; set; }
    public float PaddingBottom { get; set; }

    public VerticalGroupAttribute(string group = "_DefaultVerticalGroup", float order = 0f)
        : base(group, order)
    {
    }
}

/// <summary>Controls the display order of fields, <see cref="ShowInInspectorAttribute"/> properties, and <see cref="ButtonAttribute"/> methods.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Method)]
public sealed class PropertyOrderAttribute : Attribute
{
    public float Order { get; }
    public PropertyOrderAttribute(float order = 0f) => Order = order;
}

/// <summary>Adds vertical spacing before and/or after the annotated member in the inspector.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Method, AllowMultiple = true)]
public sealed class PropertySpaceAttribute : Attribute
{
    public float SpaceBefore { get; set; }
    public float SpaceAfter { get; set; }

    public PropertySpaceAttribute(float spaceBefore = 8f, float spaceAfter = 0f)
    {
        SpaceBefore = spaceBefore;
        SpaceAfter = spaceAfter;
    }
}

/// <summary>Indents the annotated member horizontally in the inspector.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Method)]
public sealed class IndentAttribute : Attribute
{
    public int IndentLevel { get; }
    public IndentAttribute(int indentLevel = 1) => IndentLevel = indentLevel;
}
