// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Globalization;

namespace XEngine.Runtime.Rendering.Shaders;

/// <summary>A parsed bracket attribute: its name and raw arguments
/// (<see cref="Arguments"/> is empty for <c>[HDR]</c>-style flags).</summary>
public readonly struct ShaderAttribute
{
    public readonly string Name;
    public readonly string[] Arguments;

    public ShaderAttribute(string name, string[] arguments)
    {
        Name = name;
        Arguments = arguments;
    }

    /// <summary>Argument <paramref name="index"/> as a float; Unity's drawer arguments are
    /// "a float when parseable, otherwise a string".</summary>
    public bool TryGetFloat(int index, out float value)
    {
        if (Arguments.Length > index
            && float.TryParse(Arguments[index], NumberStyles.Float, CultureInfo.InvariantCulture, out value))
        {
            return true;
        }
        value = 0f;
        return false;
    }

    public string? GetString(int index) => Arguments.Length > index ? Arguments[index] : null;
}

/// <summary>One entry of an enum popup.</summary>
public readonly record struct ShaderEnumOption(string Label, float Value);

/// <summary>The property drawer a bracket attribute selects for a material property. Decorators
/// (header, space) are reported separately.</summary>
public enum ShaderPropertyDrawerKind
{
    None,
    /// <summary>Checkbox that enables a keyword while on (default keyword <c>_NAME_ON</c>).</summary>
    Toggle,
    /// <summary>Checkbox that enables a keyword while off (default keyword <c>_NAME_OFF</c>).</summary>
    ToggleOff,
    /// <summary>Checkbox that only writes 1/0.</summary>
    ToggleUI,
    PowerSlider,
    IntRange,
    /// <summary>Popup whose options each enable <c>_NAME_OPTION</c>.</summary>
    KeywordEnum,
    Enum,
}

/// <summary>
/// Unity-compatible reading of the bracket attributes stored in <see cref="ShaderProperty.Attributes"/>.
/// The shader parser keeps the raw text; this class resolves names, arguments and the drawer they
/// select. Used by the material inspector and by shader authoring tools, never by the frame loop.
/// </summary>
public static class ShaderPropertyAttributes
{
    /// <summary>Resolves an enum type name written as <c>[Enum(SomeEnumType)]</c>. The editor
    /// installs a scan over loaded types; the runtime alone only knows its own assembly.</summary>
    public static Func<string, Type?>? EnumTypeResolver { get; set; }

    public static bool TryParse(string raw, out ShaderAttribute attribute)
    {
        attribute = default;
        raw = raw.Trim();
        if (raw.Length == 0) return false;

        int open = raw.IndexOf('(');
        string name;
        string[] arguments = [];
        if (open < 0)
        {
            name = raw;
        }
        else
        {
            if (raw[^1] != ')') return false;
            name = raw[..open].Trim();
            arguments = SplitArguments(raw[(open + 1)..^1]);
        }

        if (name.Length == 0 || !IsIdentifier(name)) return false;
        attribute = new ShaderAttribute(name, arguments);
        return true;
    }

    /// <summary>Splits <c>A, 0, Name With Spaces, 1</c> on top-level commas, honouring nested
    /// parentheses and quotes, and removes surrounding quotes.</summary>
    public static string[] SplitArguments(string text)
    {
        List<string> parts = [];
        int depth = 0;
        char quote = '\0';
        int start = 0;
        for (int i = 0; i <= text.Length; i++)
        {
            char c = i < text.Length ? text[i] : ',';
            if (quote != '\0')
            {
                if (c == quote) quote = '\0';
                continue;
            }
            if (c is '"' or '\'') quote = c;
            else if (c == '(') depth++;
            else if (c == ')') depth--;
            else if (c == ',' && depth == 0)
            {
                string part = text[start..i].Trim();
                if (part.Length >= 2 && (part[0] == '"' || part[0] == '\'') && part[^1] == part[0])
                    part = part[1..^1];
                if (part.Length > 0) parts.Add(part);
                start = i + 1;
            }
        }
        return parts.ToArray();
    }

    private static bool IsIdentifier(string text)
    {
        foreach (char c in text)
            if (!(char.IsLetterOrDigit(c) || c == '_' || c == '.'))
                return false;
        return true;
    }

    internal static ShaderAttribute[] ParseAll(List<string> rawAttributes)
    {
        ShaderAttribute[] parsed = new ShaderAttribute[rawAttributes.Count];
        for (int i = 0; i < parsed.Length; i++)
        {
            if (!TryParse(rawAttributes[i], out parsed[i]))
                throw new FormatException($"Invalid shader property attribute '{rawAttributes[i]}'.");
        }
        return parsed;
    }

    /// <summary>The first attribute with this name (ordinal, ignoring case).</summary>
    public static bool TryFind(ShaderProperty property, string name, out ShaderAttribute attribute)
    {
        foreach (ShaderAttribute candidate in property.ParsedAttributes)
        {
            if (candidate.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                attribute = candidate;
                return true;
            }
        }
        attribute = default;
        return false;
    }

    public static ShaderPropertyDrawerKind GetDrawerKind(ShaderProperty property)
    {
        if (TryFind(property, "Toggle", out _)) return ShaderPropertyDrawerKind.Toggle;
        if (TryFind(property, "ToggleOff", out _)) return ShaderPropertyDrawerKind.ToggleOff;
        if (TryFind(property, "ToggleUI", out _)) return ShaderPropertyDrawerKind.ToggleUI;
        if (TryFind(property, "Power", out _)) return ShaderPropertyDrawerKind.PowerSlider;
        if (TryFind(property, "IntRange", out _)) return ShaderPropertyDrawerKind.IntRange;
        if (TryFind(property, "KeywordEnum", out _)) return ShaderPropertyDrawerKind.KeywordEnum;
        if (TryFind(property, "Enum", out _)) return ShaderPropertyDrawerKind.Enum;
        return ShaderPropertyDrawerKind.None;
    }

    /// <summary>Whether the drawer can be applied to this property at all. Unity shows a warning
    /// box for the other combinations; the inspector uses this to draw the plain field instead.</summary>
    public static bool IsDrawerApplicable(ShaderProperty property, ShaderPropertyDrawerKind kind)
    {
        switch (kind)
        {
            case ShaderPropertyDrawerKind.PowerSlider:
            case ShaderPropertyDrawerKind.IntRange:
                return property.PropertyType == ShaderPropertyType.Float && property.HasRange;
            case ShaderPropertyDrawerKind.Toggle:
            case ShaderPropertyDrawerKind.ToggleOff:
            case ShaderPropertyDrawerKind.ToggleUI:
            case ShaderPropertyDrawerKind.KeywordEnum:
            case ShaderPropertyDrawerKind.Enum:
                return property.PropertyType is ShaderPropertyType.Float or ShaderPropertyType.Int;
            default:
                return false;
        }
    }

    /// <summary>The keyword a toggle writes. <paramref name="enabledWhenZero"/> is true for
    /// <c>[ToggleOff]</c>. Returns null for <c>[ToggleUI]</c>, which writes no keyword.</summary>
    public static string? GetToggleKeyword(ShaderProperty property, out bool enabledWhenZero)
    {
        ShaderPropertyDrawerKind kind = GetDrawerKind(property);
        enabledWhenZero = kind == ShaderPropertyDrawerKind.ToggleOff;
        if (kind is not (ShaderPropertyDrawerKind.Toggle or ShaderPropertyDrawerKind.ToggleOff))
            return null;
        string? keyword = TryFind(property, enabledWhenZero ? "ToggleOff" : "Toggle", out ShaderAttribute attribute)
            ? attribute.GetString(0)
            : null;
        return string.IsNullOrEmpty(keyword)
            ? property.Name.ToUpperInvariant() + (enabledWhenZero ? "_OFF" : "_ON")
            : keyword;
    }

    /// <summary>The keyword a <c>[KeywordEnum]</c> option owns. Unity's MaterialKeywordEnumDrawer names it
    /// "<c>property_option</c>", with spaces as underscores and everything upper-cased.</summary>
    public static string GetKeywordEnumKeyword(string propertyName, string option)
        => (propertyName + "_" + option).Replace(' ', '_').ToUpperInvariant();

    /// <summary>Popup labels for <c>[KeywordEnum(a,b)]</c>, <c>[Enum(name,value,...)]</c> or
    /// <c>[Enum(SomeEnumType)]</c>, with the float written for each. Returns false when the
    /// arguments do not form a valid list.</summary>
    public static bool TryGetEnumOptions(ShaderProperty property, out IReadOnlyList<ShaderEnumOption> options)
    {
        options = [];
        ShaderPropertyDrawerKind kind = GetDrawerKind(property);
        if (kind is not (ShaderPropertyDrawerKind.KeywordEnum or ShaderPropertyDrawerKind.Enum)) return false;
        if (!TryFind(property, kind == ShaderPropertyDrawerKind.KeywordEnum ? "KeywordEnum" : "Enum", out ShaderAttribute attribute))
            return false;

        List<ShaderEnumOption> result = [];
        if (kind == ShaderPropertyDrawerKind.KeywordEnum)
        {
            for (int i = 0; i < attribute.Arguments.Length; i++)
                result.Add(new ShaderEnumOption(attribute.Arguments[i], i));
        }
        else if (attribute.Arguments.Length == 1 && !attribute.TryGetFloat(0, out _))
        {
            Type? enumType = ResolveEnumType(attribute.Arguments[0]);
            if (enumType == null || !enumType.IsEnum) return false;
            foreach (string name in Enum.GetNames(enumType))
                result.Add(new ShaderEnumOption(name, Convert.ToSingle(Enum.Parse(enumType, name))));
        }
        else
        {
            if (attribute.Arguments.Length == 0 || attribute.Arguments.Length % 2 != 0) return false;
            for (int i = 0; i < attribute.Arguments.Length; i += 2)
            {
                if (!attribute.TryGetFloat(i + 1, out float value)) return false;
                result.Add(new ShaderEnumOption(attribute.Arguments[i], value));
            }
        }
        options = result;
        return result.Count != 0;
    }

    private static Type? ResolveEnumType(string name)
    {
        Type? type = Type.GetType(name);
        type ??= Type.GetType(name + ", XEngine.Runtime");
        type ??= EnumTypeResolver?.Invoke(name);
        return type;
    }

    /// <summary>Exponent of <c>[Power(n)]</c>; Unity ignores the drawer when the argument is missing.</summary>
    public static bool TryGetPower(ShaderProperty property, out float power)
    {
        if (TryFind(property, "Power", out ShaderAttribute attribute) && attribute.TryGetFloat(0, out power))
            return true;
        power = 0f;
        return false;
    }

    public static string? GetHeader(ShaderProperty property)
        => TryFind(property, "Header", out ShaderAttribute attribute) ? attribute.GetString(0) : null;

    /// <summary>Height of <c>[Space(n)]</c>; Unity's default is 6.</summary>
    public static float GetSpace(ShaderProperty property)
        => TryFind(property, "Space", out ShaderAttribute attribute) && attribute.TryGetFloat(0, out float height) ? height : 6f;

    /// <summary>Lines reserved by <c>[TextArea(n)]</c>; 0 keeps the single-line field.</summary>
    public static int GetTextAreaLines(ShaderProperty property)
        => TryFind(property, "TextArea", out ShaderAttribute attribute) && attribute.TryGetFloat(0, out float lines) ? (int)lines : 0;

    public static string? GetTooltip(ShaderProperty property)
        => TryFind(property, "Tooltip", out ShaderAttribute attribute) ? attribute.GetString(0) : null;

    /// <summary>Display text of XEngine's <c>[Foldout(name)]</c> group marker, or null.</summary>
    public static string? GetFoldout(ShaderProperty property)
        => TryFind(property, "Foldout", out ShaderAttribute attribute) ? attribute.GetString(0) : null;

    public static bool IsHidden(ShaderProperty property) => TryFind(property, "HideInInspector", out _);
    public static bool IsNormalMap(ShaderProperty property) => TryFind(property, "Normal", out _);
    public static bool IsMainTexture(ShaderProperty property) => TryFind(property, "MainTexture", out _);
    public static bool IsMainColor(ShaderProperty property) => TryFind(property, "MainColor", out _);
    public static bool IsPerRendererData(ShaderProperty property) => TryFind(property, "PerRendererData", out _);

    /// <summary>True for texture properties that expose Tiling/Offset rows: every texture unless
    /// <c>[NoScaleOffset]</c> or <c>[Normal(NoScaleOffset)]</c> is present.</summary>
    public static bool HasScaleOffset(ShaderProperty property)
    {
        if (property.PropertyType is not (ShaderPropertyType.Texture2D or ShaderPropertyType.Texture3D or ShaderPropertyType.Texture2DArray))
            return false;
        if (TryFind(property, "NoScaleOffset", out _)) return false;
        return !TryFind(property, "Normal", out ShaderAttribute normal)
            || !string.Equals(normal.GetString(0), "NoScaleOffset", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>One foldout of a material inspector. <see cref="Title"/> is null for the properties
/// that precede the first <c>[Foldout]</c> marker.</summary>
public sealed class ShaderPropertyGroup
{
    public string? Title { get; }
    public List<ShaderProperty> Properties { get; } = new();

    internal ShaderPropertyGroup(string? title) => Title = title;
}

/// <summary>
/// Splits a shader's properties into foldout groups the way a Shader Graph category list does:
/// a <c>[Foldout(name)]</c> marker opens a group that runs until the next marker.
/// </summary>
public static class ShaderPropertyGroups
{
    public static List<ShaderPropertyGroup> Resolve(IEnumerable<ShaderProperty> properties)
    {
        List<ShaderPropertyGroup> groups = [];
        ShaderPropertyGroup? current = null;
        foreach (ShaderProperty property in properties)
        {
            // A property without a marker belongs to the group that is already open; only a
            // marker that names a different group opens the next one.
            string? marker = ShaderPropertyAttributes.GetFoldout(property);
            if (current == null || (marker != null && !string.Equals(current.Title, marker, StringComparison.Ordinal)))
                groups.Add(current = new ShaderPropertyGroup(marker));
            current.Properties.Add(property);
        }
        return groups;
    }
}
