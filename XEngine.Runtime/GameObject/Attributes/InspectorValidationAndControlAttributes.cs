// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

namespace XEngine.Runtime;

/// <summary>
/// Displays an error or warning banner when a reference field is null, a string is null/whitespace,
/// an <see cref="IAssetRef"/> is unassigned, or a collection is empty.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class RequiredAttribute : Attribute
{
    public string? ErrorMessage { get; set; }
    public InfoMessageType MessageType { get; set; }

    public RequiredAttribute() => MessageType = InfoMessageType.Error;

    public RequiredAttribute(string errorMessage, InfoMessageType messageType = InfoMessageType.Error)
    {
        ErrorMessage = errorMessage;
        MessageType = messageType;
    }

    public RequiredAttribute(InfoMessageType messageType) => MessageType = messageType;
}

/// <summary>
/// Validates a field or property using a named predicate method (<c>bool Validate(T value)</c>,
/// <c>bool Validate(T value, ref string message)</c>, or parameterless <c>bool Validate()</c>)
/// or an <c>@</c> expression (with <c>$value</c> bound to the member's current value).
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = true)]
public sealed class ValidateInputAttribute : Attribute
{
    public string Condition { get; }
    public string? DefaultMessage { get; set; }
    public InfoMessageType MessageType { get; set; }

    public ValidateInputAttribute(
        string condition,
        string? defaultMessage = null,
        InfoMessageType messageType = InfoMessageType.Error)
    {
        Condition = condition;
        DefaultMessage = defaultMessage;
        MessageType = messageType;
    }
}

/// <summary>Greys out (makes read-only) the annotated member while the engine is in Play Mode.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Method)]
public sealed class DisableInPlayModeAttribute : Attribute { }

/// <summary>Greys out (makes read-only) the annotated member while the engine is in Edit Mode.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Method)]
public sealed class DisableInEditorModeAttribute : Attribute { }

/// <summary>Hides the annotated member while the engine is in Play Mode.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Method)]
public sealed class HideInPlayModeAttribute : Attribute { }

/// <summary>Hides the annotated member while the engine is in Edit Mode.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Method)]
public sealed class HideInEditorModeAttribute : Attribute { }

/// <summary>
/// Invokes a named callback method (<c>void OnChanged()</c> or <c>void OnChanged(T newValue)</c>)
/// on the target object whenever the annotated field or property is modified in the inspector.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = true)]
public sealed class OnValueChangedAttribute : Attribute
{
    public string Action { get; }
    public bool IncludeChildren { get; set; }

    public OnValueChangedAttribute(string action, bool includeChildren = false)
    {
        Action = action;
        IncludeChildren = includeChildren;
    }
}

/// <summary>Draws an enum (or <see cref="FlagsAttribute"/> enum) as a row of toggle buttons instead of a dropdown.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class EnumToggleButtonsAttribute : Attribute { }

/// <summary>Non-generic display/value pair returned by <see cref="ValueDropdownAttribute"/> value getters.</summary>
public interface IValueDropdownItem
{
    string GetText();
    object? GetValue();
}

/// <summary>Display/value pair for <see cref="ValueDropdownAttribute"/>.</summary>
public readonly struct ValueDropdownItem : IValueDropdownItem
{
    public string Text { get; }
    public object? Value { get; }

    public ValueDropdownItem(string text, object? value)
    {
        Text = text;
        Value = value;
    }

    public string GetText() => Text;
    public object? GetValue() => Value;
    public override string ToString() => Text;
}

/// <summary>Strongly-typed display/value pair for <see cref="ValueDropdownAttribute"/>.</summary>
public readonly struct ValueDropdownItem<T> : IValueDropdownItem
{
    public string Text { get; }
    public T Value { get; }

    public ValueDropdownItem(string text, T value)
    {
        Text = text;
        Value = value;
    }

    public string GetText() => Text;
    public object? GetValue() => Value;
    public override string ToString() => Text;
}

/// <summary>
/// Populates a dropdown selector from a named field, property, or parameterless method returning
/// <c>IEnumerable&lt;T&gt;</c> or <c>IEnumerable&lt;ValueDropdownItem&lt;T&gt;&gt;</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class ValueDropdownAttribute : Attribute
{
    public string ValuesGetter { get; }
    public string? DropdownTitle { get; set; }

    public ValueDropdownAttribute(string valuesGetter) => ValuesGetter = valuesGetter;
}

/// <summary>
/// Draws a <c>Float2</c> or <c>Int2</c> field as a two-thumb range slider (X = min, Y = max).
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class MinMaxSliderAttribute : Attribute
{
    public float MinValue { get; }
    public float MaxValue { get; }
    public string? MinValueGetter { get; set; }
    public string? MaxValueGetter { get; set; }
    public bool ShowFields { get; set; }

    public MinMaxSliderAttribute(float minValue, float maxValue, bool showFields = true)
    {
        MinValue = minValue;
        MaxValue = maxValue;
        ShowFields = showFields;
    }

    public MinMaxSliderAttribute(string minValueGetter, string maxValueGetter, bool showFields = true)
    {
        MinValueGetter = minValueGetter;
        MaxValueGetter = maxValueGetter;
        ShowFields = showFields;
    }
}

/// <summary>
/// Draws a numeric field or property as a horizontal progress bar. Supports constant or dynamic
/// min/max bounds, custom fill color, and interactive drag editing when not read-only.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class ProgressBarAttribute : Attribute
{
    public double Min { get; }
    public double Max { get; }
    public string? MinGetter { get; set; }
    public string? MaxGetter { get; set; }
    public float R { get; set; }
    public float G { get; set; }
    public float B { get; set; }
    public bool HasCustomColor { get; }
    public float Height { get; set; } = 18f;
    public bool DrawValueLabel { get; set; } = true;
    public bool Segmented { get; set; }
    public string? ColorMember { get; set; }

    public ProgressBarAttribute(double min, double max)
    {
        Min = min;
        Max = max;
    }

    public ProgressBarAttribute(double min, double max, float r, float g, float b)
    {
        Min = min;
        Max = max;
        R = r;
        G = g;
        B = b;
        HasCustomColor = true;
    }

    public ProgressBarAttribute(double min, string maxGetter)
    {
        Min = min;
        Max = 100.0;
        MaxGetter = maxGetter;
    }

    public ProgressBarAttribute(double min, string maxGetter, float r, float g, float b)
    {
        Min = min;
        Max = 100.0;
        MaxGetter = maxGetter;
        R = r;
        G = g;
        B = b;
        HasCustomColor = true;
    }

    public ProgressBarAttribute(string minGetter, string maxGetter)
    {
        Min = 0.0;
        Max = 100.0;
        MinGetter = minGetter;
        MaxGetter = maxGetter;
    }

    public ProgressBarAttribute(string minGetter, string maxGetter, float r, float g, float b)
    {
        Min = 0.0;
        Max = 100.0;
        MinGetter = minGetter;
        MaxGetter = maxGetter;
        R = r;
        G = g;
        B = b;
        HasCustomColor = true;
    }
}

/// <summary>Configures how a list or array collection is presented and edited in the inspector.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class ListDrawerSettingsAttribute : Attribute
{
    private bool _showFoldout = true;
    private bool _defaultExpanded;

    public bool HasShowFoldout { get; private set; }
    public bool HasDefaultExpanded { get; private set; }

    public bool ShowFoldout
    {
        get => _showFoldout;
        set { _showFoldout = value; HasShowFoldout = true; }
    }

    public bool DefaultExpanded
    {
        get => _defaultExpanded;
        set { _defaultExpanded = value; HasDefaultExpanded = true; }
    }

    public bool HideAddButton { get; set; }
    public bool HideRemoveButton { get; set; }
    public bool IsReadOnly { get; set; }
    public bool DraggableItems { get; set; } = true;
    public bool ShowIndexLabels { get; set; } = true;
    public bool ShowItemCount { get; set; } = true;

    /// <summary>Field/property name (or <c>@expr</c>) on each element used as its nested card title.</summary>
    public string? ListElementLabelName { get; set; }

    /// <summary>Optional parameterless method on the declaring object that creates a custom new element.</summary>
    public string? CustomAddFunction { get; set; }

    /// <summary>Optional method <c>void RemoveAt(int index)</c> on the declaring object.</summary>
    public string? CustomRemoveIndexFunction { get; set; }
}

/// <summary>Draws a string field with a folder browse button.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class FolderPathAttribute : Attribute
{
    public string? ParentFolder { get; set; }
    public bool AbsolutePath { get; set; }
    public bool RequireExistingPath { get; set; }
}

/// <summary>Draws a string field with a file browse button.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class FilePathAttribute : Attribute
{
    public string? ParentFolder { get; set; }
    public bool AbsolutePath { get; set; }
    public string? Extensions { get; set; }
    public bool RequireExistingPath { get; set; }
}

/// <summary>Display mode for <see cref="DatePickerAttribute"/>.</summary>
public enum DatePickerModeOption
{
    Date,
    Time,
    DateTime,
}

/// <summary>
/// Draws a <see cref="DateTime"/>, <see cref="DateOnly"/>, formatted <see cref="string"/>, or Unix
/// timestamp <see cref="long"/> field/property with an interactive calendar/time picker.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class DatePickerAttribute : Attribute
{
    public DatePickerModeOption Mode { get; set; }
    public string? Format { get; set; }
    public bool Use24Hour { get; set; }

    /// <summary>When applied to a <see cref="long"/> field, interprets the value as Unix milliseconds instead of seconds.</summary>
    public bool UnixMilliseconds { get; set; }

    public DatePickerAttribute(
        DatePickerModeOption mode = DatePickerModeOption.Date,
        string? format = null,
        bool use24Hour = true)
    {
        Mode = mode;
        Format = format;
        Use24Hour = use24Hour;
    }
}
