// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

namespace XEngine.Runtime;

/// <summary>Preset heights (in logical pixels) for inspector <see cref="ButtonAttribute"/> controls.</summary>
public enum ButtonSizes
{
    Small = 20,
    Medium = 26,
    Large = 36,
    Gigantic = 52,
}

/// <summary>Hides a field from the inspector but keeps it serialized.</summary>
[AttributeUsage(AttributeTargets.Field)]
public class HideInInspectorAttribute : Attribute { }

/// <summary>Draws a float/int field or property as a slider with min/max range.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public class RangeAttribute : Attribute
{
    public float Min { get; }
    public float Max { get; }
    public RangeAttribute(float min, float max) { Min = min; Max = max; }
}

/// <summary>Draws a header label above the member in the inspector.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Method, AllowMultiple = true)]
public class HeaderAttribute : Attribute
{
    public string Text { get; }
    public HeaderAttribute(string text) => Text = text;
}

/// <summary>Adds vertical spacing before the member in the inspector.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Method, AllowMultiple = true)]
public class SpaceAttribute : Attribute
{
    public float Height { get; }
    public SpaceAttribute(float height = 8f) => Height = height;
}

/// <summary>Shows a tooltip when hovering the member label.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Method)]
public class TooltipAttribute : Attribute
{
    public string Text { get; }
    public TooltipAttribute(string text) => Text = text;
}

/// <summary>Makes the field or property read-only in the inspector.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public class ReadOnlyAttribute : Attribute { }

/// <summary>Draws a button in the inspector that calls this method when clicked.</summary>
[AttributeUsage(AttributeTargets.Method)]
public class ButtonAttribute : Attribute
{
    public string? Label { get; }

    /// <summary>Optional explicit height in logical pixels (0 uses the default control height).</summary>
    public int ButtonHeight { get; set; }

    public ButtonAttribute(string? label = null) => Label = label;
    public ButtonAttribute(ButtonSizes size) => ButtonHeight = (int)size;
    public ButtonAttribute(int buttonHeight) => ButtonHeight = buttonHeight;
    public ButtonAttribute(string label, ButtonSizes size) { Label = label; ButtonHeight = (int)size; }
    public ButtonAttribute(string label, int buttonHeight) { Label = label; ButtonHeight = buttonHeight; }
}

/// <summary>
/// Only shows the member when the named member/expression evaluates to true, or equals
/// <see cref="OptionalValue"/> when provided.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Method, AllowMultiple = true)]
public class ShowIfAttribute : Attribute
{
    public string ConditionMember { get; }
    public bool HasOptionalValue { get; }
    public object? OptionalValue { get; }

    public ShowIfAttribute(string conditionMember) => ConditionMember = conditionMember;

    public ShowIfAttribute(string conditionMember, object? optionalValue)
    {
        ConditionMember = conditionMember;
        HasOptionalValue = true;
        OptionalValue = optionalValue;
    }
}

/// <summary>
/// Hides the member when the named member/expression evaluates to true, or equals
/// <see cref="OptionalValue"/> when provided. Inverse of <see cref="ShowIfAttribute"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Method, AllowMultiple = true)]
public class HideIfAttribute : Attribute
{
    public string ConditionMember { get; }
    public bool HasOptionalValue { get; }
    public object? OptionalValue { get; }

    public HideIfAttribute(string conditionMember) => ConditionMember = conditionMember;

    public HideIfAttribute(string conditionMember, object? optionalValue)
    {
        ConditionMember = conditionMember;
        HasOptionalValue = true;
        OptionalValue = optionalValue;
    }
}

/// <summary>Draws a string field or property as a multi-line text area.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public class TextAreaAttribute : Attribute
{
    public int MinLines { get; }
    public int MaxLines { get; }
    public TextAreaAttribute(int minLines = 3, int maxLines = 5) { MinLines = minLines; MaxLines = maxLines; }
}

/// <summary>Clamps a numeric field or property to a minimum value in the inspector.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public class MinAttribute : Attribute
{
    public float Min { get; }
    public MinAttribute(float min) => Min = min;
}

/// <summary>Clamps a numeric field or property to a maximum value in the inspector.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public class MaxAttribute : Attribute
{
    public float Max { get; }
    public MaxAttribute(float max) => Max = max;
}

/// <summary>Draws a string field or property as a fixed-height multi-line text area.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public class MultilineAttribute : Attribute
{
    public int Lines { get; }
    public MultilineAttribute(int lines = 3) => Lines = lines;
}

/// <summary>
/// Defers writing the field until the edit is committed with Enter (Escape reverts),
/// instead of on every keystroke.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public class DelayedAttribute : Attribute { }

/// <summary>Overrides the display name of the field or enum entry in the inspector.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public class InspectorNameAttribute : Attribute
{
    public string DisplayName { get; }
    public InspectorNameAttribute(string displayName) => DisplayName = displayName;
}

/// <summary>
/// Greys the member out (visible but not editable) unless the named member/expression evaluates
/// to true, or equals <see cref="OptionalValue"/> when provided.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Method, AllowMultiple = true)]
public class EnableIfAttribute : Attribute
{
    public string ConditionMember { get; }
    public bool HasOptionalValue { get; }
    public object? OptionalValue { get; }

    public EnableIfAttribute(string conditionMember) => ConditionMember = conditionMember;

    public EnableIfAttribute(string conditionMember, object? optionalValue)
    {
        ConditionMember = conditionMember;
        HasOptionalValue = true;
        OptionalValue = optionalValue;
    }
}

/// <summary>
/// Greys the member out (visible but not editable) when the named member/expression evaluates
/// to true, or equals <see cref="OptionalValue"/> when provided. Inverse of <see cref="EnableIfAttribute"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Method, AllowMultiple = true)]
public class DisableIfAttribute : Attribute
{
    public string ConditionMember { get; }
    public bool HasOptionalValue { get; }
    public object? OptionalValue { get; }

    public DisableIfAttribute(string conditionMember) => ConditionMember = conditionMember;

    public DisableIfAttribute(string conditionMember, object? optionalValue)
    {
        ConditionMember = conditionMember;
        HasOptionalValue = true;
        OptionalValue = optionalValue;
    }
}

/// <summary>
/// Organizes a MonoBehaviour in the Add Component menu.
/// Path uses '/' for categories, e.g. "Physics/Rigidbody".
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public class AddComponentMenuAttribute : Attribute
{
    public string Path { get; }
    public string Icon { get; }
    public AddComponentMenuAttribute(string path, string icon = "") { Path = path; Icon = icon; }
}
