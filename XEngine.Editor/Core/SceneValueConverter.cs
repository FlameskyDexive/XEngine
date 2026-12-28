using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

using XEngine.Echo;
using XEngine.OrigamiUI;
using XEngine.Runtime;

namespace XEngine.Editor.Core;

/// <summary>Invalid input to a scene tool. The message is returned to the caller as is.</summary>
internal sealed class SceneToolException(string message) : Exception(message);

/// <summary>
/// Converts component values between C# and the JSON used by the scene tools. What <see cref="ToJson"/>
/// writes can be passed back to <see cref="FromJson"/>: vectors and colors are arrays, enums are names,
/// assets are paths and scene references carry the object's identifier.
/// </summary>
internal static class SceneValueConverter
{
    private const int MaxDepth = 6;
    private const int MaxItems = 256;

    private static readonly MethodInfo s_memberwiseClone =
        typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!;

    // ================================================================
    //  Members
    // ================================================================

    /// <summary>The fields the Inspector shows for a type.</summary>
    public static FieldInfo[] Fields(Type type) => PropertyGridRenderer.GetSerializableFields(type, includePrivate: false);

    /// <summary>Field name without the private-field underscore or the auto-property decoration.</summary>
    public static string DisplayName(FieldInfo field)
        => field.Name[0] == '<' ? field.Name[1..field.Name.IndexOf('>')] : field.Name.TrimStart('_');

    public static FieldInfo? FindField(Type type, string name)
    {
        name = name.TrimStart('_');
        FieldInfo[] fields = Fields(type);
        return fields.FirstOrDefault(f => DisplayName(f).Equals(name, StringComparison.Ordinal))
            ?? fields.FirstOrDefault(f => DisplayName(f).Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    public static string FieldNames(Type type) => string.Join(", ", Fields(type).Select(DisplayName));

    /// <summary>The numeric components of a vector, color or quaternion; null for every other type.</summary>
    public static FieldInfo[]? VectorFields(Type type)
    {
        if (!type.IsValueType || type.Namespace != "XEngine.Vector") return null;
        FieldInfo[] fields = type.GetFields(BindingFlags.Instance | BindingFlags.Public);
        return fields.Length is >= 2 and <= 4 && fields.All(f => f.FieldType.IsPrimitive) ? fields : null;
    }

    /// <summary>A nested settings object whose fields can be read and written one by one.</summary>
    public static bool IsPlainObject(Type type)
        => type != typeof(string) && !type.IsPrimitive && !type.IsEnum && !type.IsPointer
            && VectorFields(type) == null
            && !typeof(ISerializable).IsAssignableFrom(type)
            && !typeof(EngineObject).IsAssignableFrom(type)
            && !typeof(IEnumerable).IsAssignableFrom(type)
            && !typeof(Delegate).IsAssignableFrom(type)
            && Fields(type).Length > 0;

    /// <summary>Item type of an array or List; null for every other type.</summary>
    public static Type? ElementType(Type type)
        => type.IsArray ? type.GetArrayRank() == 1 ? type.GetElementType() : null
            : type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>) ? type.GetGenericArguments()[0] : null;

    // ================================================================
    //  C# -> JSON
    // ================================================================

    public static JsonObject FieldsToJson(object owner, int depth = 0)
    {
        var result = new JsonObject();
        foreach (FieldInfo field in Fields(owner.GetType()))
            result[DisplayName(field)] = ToJson(field.GetValue(owner), depth);
        return result;
    }

    public static JsonNode? ToJson(object? value, int depth = 0)
    {
        switch (value)
        {
            case null: return null;
            case string text: return JsonValue.Create(text);
            case Guid id: return JsonValue.Create(id.ToString());
            case Enum name: return JsonValue.Create(name.ToString());
            case float number when !float.IsFinite(number): return JsonValue.Create(number.ToString(CultureInfo.InvariantCulture));
            case double number when !double.IsFinite(number): return JsonValue.Create(number.ToString(CultureInfo.InvariantCulture));
            case IAssetRef asset:
                return asset.IsExplicitNull ? null : asset.IsRuntimeResource ? Embedded(asset.Name) : JsonValue.Create(SceneAssets.Describe(asset.AssetID));
            case GameObject go:
                return go.IsDisposed ? null : new JsonObject { ["id"] = go.Identifier.ToString(), ["path"] = SceneLocator.PathOf(go) };
            case MonoBehaviour component:
                return component.IsDisposed ? null : new JsonObject
                {
                    ["id"] = component.Identifier.ToString(),
                    ["type"] = component.GetType().Name,
                    ["path"] = SceneLocator.PathOf(component.GameObject),
                };
            case EngineObject resource: return Embedded(resource.Name);
        }

        Type type = value.GetType();
        if (type.IsPrimitive || value is decimal) return JsonSerializer.SerializeToNode(value, type);
        if (VectorFields(type) is { } parts)
        {
            var vector = new JsonArray();
            foreach (FieldInfo part in parts) vector.Add(ToJson(part.GetValue(value)));
            return vector;
        }
        if (value is IList list && ElementType(type) != null)
        {
            if (list.Count > MaxItems) return JsonValue.Create($"({list.Count} items)");
            var items = new JsonArray();
            foreach (object? item in list) items.Add(ToJson(item, depth + 1));
            return items;
        }
        return depth < MaxDepth && IsPlainObject(type) ? FieldsToJson(value, depth + 1) : JsonValue.Create($"({type.Name})");
    }

    private static JsonObject Embedded(string name) => new() { ["embedded"] = name };

    // ================================================================
    //  JSON -> C#
    // ================================================================

    /// <summary>Convert JSON to <paramref name="type"/>. <paramref name="path"/> only labels errors.</summary>
    public static object? FromJson(JsonElement json, Type type, string path)
    {
        if (Nullable.GetUnderlyingType(type) is { } inner)
            return json.ValueKind == JsonValueKind.Null ? null : FromJson(json, inner, path);
        if (typeof(IAssetRef).IsAssignableFrom(type)) return AssetFromJson(json, type, path);
        if (json.ValueKind == JsonValueKind.Null)
            return type.IsValueType ? throw Expected(path, Describe(type), json) : null;

        string text = json.ValueKind == JsonValueKind.String ? json.GetString()! : json.GetRawText();
        if (type == typeof(string)) return text;
        if (type == typeof(bool)) return bool.TryParse(text, out bool flag) ? flag : throw Expected(path, "true or false", json);
        if (type == typeof(Guid)) return Guid.TryParse(text, out Guid id) ? id : throw Expected(path, "a GUID", json);
        if (type == typeof(char)) return text.Length == 1 ? text[0] : throw Expected(path, "one character", json);
        if (type.IsEnum)
            return json.ValueKind is JsonValueKind.String or JsonValueKind.Number && Enum.TryParse(type, text, ignoreCase: true, out object? name)
                ? name : throw Expected(path, "one of " + string.Join(", ", Enum.GetNames(type)), json);
        if (type.IsPrimitive || type == typeof(decimal)) return NumberFromText(text, type) ?? throw Expected(path, Describe(type), json);
        if (VectorFields(type) is { } parts) return VectorFromJson(json, type, parts, path);
        if (typeof(GameObject).IsAssignableFrom(type) || typeof(MonoBehaviour).IsAssignableFrom(type))
            return ReferenceFromJson(json, type, path);
        if (ElementType(type) is { } element)
        {
            if (json.ValueKind != JsonValueKind.Array) throw Expected(path, "an array", json);
            JsonElement[] items = [.. json.EnumerateArray()];
            return CreateList(type, element, items.Length, i => FromJson(items[i], element, $"{path}/{i}"));
        }
        if (IsPlainObject(type) && !type.IsAbstract)
        {
            if (json.ValueKind != JsonValueKind.Object) throw Expected(path, "an object with " + FieldNames(type), json);
            object result = Activator.CreateInstance(type, nonPublic: true)!;
            foreach (JsonProperty property in json.EnumerateObject())
            {
                FieldInfo field = FindField(type, property.Name)
                    ?? throw new SceneToolException($"'{path}' has no field '{property.Name}'. Available: {FieldNames(type)}.");
                field.SetValue(result, FromJson(property.Value, field.FieldType, $"{path}/{DisplayName(field)}"));
            }
            return result;
        }
        throw new SceneToolException($"'{path}' has type {type.Name}, which these tools cannot set.");
    }

    private static SceneToolException Expected(string path, string expected, JsonElement json)
    {
        string raw = json.GetRawText();
        return new SceneToolException($"'{path}' expects {expected}, got {(raw.Length > 80 ? raw[..80] + "..." : raw)}.");
    }

    private static string Describe(Type type)
        => type == typeof(float) || type == typeof(double) || type == typeof(decimal) ? "a number"
            : type == typeof(bool) ? "true or false"
            : type.IsPrimitive ? $"a whole number ({type.Name})"
            : type.Name;

    private static object? NumberFromText(string text, Type type)
    {
        try
        {
            object number = Convert.ChangeType(text, type, CultureInfo.InvariantCulture);
            return number is float.NaN or double.NaN ? null : number;
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or InvalidCastException) { return null; }
    }

    private static object VectorFromJson(JsonElement json, Type type, FieldInfo[] parts, string path)
    {
        bool isColor = type.Name is "Color" or "Color32";
        string expected = $"an array of {parts.Length} numbers ({string.Join(", ", parts.Select(p => p.Name))})"
            + (isColor ? " or \"#RRGGBB\"" : "");
        string[] values;
        if (json.ValueKind == JsonValueKind.Array)
            values = [.. json.EnumerateArray().Select(v => v.ToString())];
        else if (json.ValueKind == JsonValueKind.String && isColor && json.GetString() is ['#', .. string hex] && hex.Length is 6 or 8
            && uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
            values = [.. Enumerable.Range(0, hex.Length / 2)
                .Select(i => byte.Parse(hex.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture))
                .Select(b => parts[0].FieldType == typeof(byte) ? b.ToString() : (b / 255f).ToString(CultureInfo.InvariantCulture))];
        else if (json.ValueKind == JsonValueKind.String)
            values = json.GetString()!.Split(',', StringSplitOptions.TrimEntries);
        else throw Expected(path, expected, json);

        // Colors may omit alpha.
        if (isColor && values.Length == 3) values = [.. values, parts[3].FieldType == typeof(byte) ? "255" : "1"];
        if (values.Length != parts.Length) throw Expected(path, expected, json);

        object result = Activator.CreateInstance(type)!;
        for (int i = 0; i < parts.Length; i++)
            parts[i].SetValue(result, NumberFromText(values[i], parts[i].FieldType) ?? throw Expected(path, expected, json));
        return result;
    }

    private static object AssetFromJson(JsonElement json, Type type, string path)
    {
        var asset = (IAssetRef)Activator.CreateInstance(type)!;
        if (json.ValueKind == JsonValueKind.Null || json.ValueKind == JsonValueKind.String && json.GetString() == "") return asset;
        if (json.ValueKind != JsonValueKind.String) throw Expected(path, $"a {asset.InstanceType.Name} asset path, GUID or null", json);
        asset.AssetID = SceneAssets.Resolve(json.GetString()!, asset.InstanceType);
        return asset;
    }

    private static object ReferenceFromJson(JsonElement json, Type type, string path)
    {
        string? target = json.ValueKind switch
        {
            JsonValueKind.String => json.GetString(),
            JsonValueKind.Object when json.TryGetProperty("id", out JsonElement id) => id.GetString(),
            JsonValueKind.Object when json.TryGetProperty("path", out JsonElement hierarchy) => hierarchy.GetString(),
            _ => null,
        };
        if (string.IsNullOrEmpty(target)) throw Expected(path, "a scene object (identifier, path, unique name) or null", json);

        // A component identifier selects that exact component.
        if (Guid.TryParse(target, out Guid identifier) && Undo.FindComponent(identifier) is { } component)
            return type.IsInstanceOfType(component) ? component
                : type.IsInstanceOfType(component.GameObject) ? component.GameObject
                : throw new SceneToolException($"'{path}' expects a {type.Name}, but {target} is a {component.GetType().Name}.");

        GameObject go = SceneLocator.Find(target);
        if (type.IsInstanceOfType(go)) return go;
        return go.GetComponent(type) ?? throw new SceneToolException($"'{path}' expects a {type.Name}, but '{SceneLocator.PathOf(go)}' has none.");
    }

    private static object CreateList(Type type, Type element, int count, Func<int, object?> item)
    {
        if (type.IsArray)
        {
            Array array = Array.CreateInstance(element, count);
            for (int i = 0; i < count; i++) array.SetValue(item(i), i);
            return array;
        }
        var list = (IList)Activator.CreateInstance(type)!;
        for (int i = 0; i < count; i++) list.Add(item(i));
        return list;
    }

    // ================================================================
    //  Undo
    // ================================================================

    /// <summary>
    /// Keep a value for undo. The returned function builds a fresh copy on every call, so later edits
    /// inside a list cannot change history, and scene references are looked up by identifier because
    /// undo may have recreated the object.
    /// </summary>
    public static Func<object?> Capture(object? value)
    {
        switch (value)
        {
            case null or string or IAssetRef: return () => value;
            case GameObject go: { Guid id = go.Identifier; return () => Undo.FindGO(id); }
            case MonoBehaviour component: { Guid id = component.Identifier; return () => Undo.FindComponent(id); }
        }

        Type type = value.GetType();
        if (value is IList list && ElementType(type) is { } element)
        {
            var items = new Func<object?>[list.Count];
            for (int i = 0; i < items.Length; i++) items[i] = Capture(list[i]);
            return () => CreateList(type, element, items.Length, i => items[i]());
        }
        if (!IsPlainObject(type)) return () => value;

        FieldInfo[] fields = Fields(type);
        var values = new Func<object?>[fields.Length];
        for (int i = 0; i < fields.Length; i++) values[i] = Capture(fields[i].GetValue(value));
        // Start from a clone so state the Inspector hides is kept too.
        object template = s_memberwiseClone.Invoke(value, null)!;
        return () =>
        {
            object copy = s_memberwiseClone.Invoke(template, null)!;
            for (int i = 0; i < fields.Length; i++) fields[i].SetValue(copy, values[i]());
            return copy;
        };
    }

    /// <summary>True for a scene object or a list of them. Echo would store these as detached copies.</summary>
    public static bool HoldsSceneReferences(object? value)
        => value is GameObject or MonoBehaviour || value is IList list && list.Cast<object?>().Any(HoldsSceneReferences);
}

/// <summary>
/// One writable value of a component, addressed like <c>Material</c>, <c>color/a</c> or <c>Points[2]/x</c>.
/// Values with a matching public property are written through its setter, as a script would do.
/// </summary>
internal sealed class ComponentValue
{
    private readonly record struct Step(MemberInfo? Read, PropertyInfo? Setter, int Index);

    private readonly Step[] _steps;

    /// <summary>Normalized path, used in results and errors.</summary>
    public string Path { get; }
    public Type Type { get; }

    private ComponentValue(Step[] steps, string path, Type type) => (_steps, Path, Type) = (steps, path, type);

    public static ComponentValue Parse(MonoBehaviour component, string path)
    {
        string[] names = path.Split(['/', '.', '[', ']'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (names.Length == 0) throw new SceneToolException("A component value needs a name.");

        if (names.Length == 1 && names[0].Equals("enabled", StringComparison.OrdinalIgnoreCase))
        {
            PropertyInfo enabled = typeof(MonoBehaviour).GetProperty(nameof(MonoBehaviour.Enabled))!;
            return new ComponentValue([new Step(enabled, enabled, -1)], "Enabled", typeof(bool));
        }

        var steps = new Step[names.Length];
        object? owner = component;
        Type type = component.GetType();
        string current = "";
        for (int i = 0; i < names.Length; i++)
        {
            if (owner == null) throw new SceneToolException($"'{current}' is empty. Set it before setting '{path}'.");
            if (owner is IList list && SceneValueConverter.ElementType(owner.GetType()) is { } element)
            {
                if (!int.TryParse(names[i], NumberStyles.None, CultureInfo.InvariantCulture, out int index) || index >= list.Count)
                    throw new SceneToolException($"'{current}' has {list.Count} items; '{names[i]}' is not a valid index.");
                steps[i] = new Step(null, null, index);
                type = element;
                owner = list[index];
                current += "/" + index;
                continue;
            }

            Type ownerType = owner.GetType();
            bool readable = i == 0 || SceneValueConverter.VectorFields(ownerType) != null || SceneValueConverter.IsPlainObject(ownerType);
            FieldInfo field = (readable ? SceneValueConverter.FindField(ownerType, names[i]) : null)
                ?? throw new SceneToolException(readable
                    ? $"{(i == 0 ? ownerType.Name : $"'{current}'")} has no value '{names[i]}'. Available: {(i == 0 ? "Enabled, " : "")}{SceneValueConverter.FieldNames(ownerType)}."
                    : $"'{current}' is a {ownerType.Name}; its contents cannot be set through the component.");
            string name = SceneValueConverter.DisplayName(field);
            steps[i] = new Step(field, field.IsPublic ? null : FindSetter(ownerType, name, field.FieldType), -1);
            type = field.FieldType;
            owner = field.GetValue(owner);
            current = i == 0 ? name : $"{current}/{name}";
        }
        return new ComponentValue(steps, current, type);
    }

    private static PropertyInfo? FindSetter(Type owner, string name, Type type)
    {
        foreach (PropertyInfo property in owner.GetProperties(BindingFlags.Instance | BindingFlags.Public))
            if (property.PropertyType == type && property.GetSetMethod() != null && property.GetIndexParameters().Length == 0
                && property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                return property;
        return null;
    }

    public object? Get(MonoBehaviour component)
    {
        object? value = component;
        foreach (Step step in _steps) value = Read(value!, step);
        return value;
    }

    public void Set(MonoBehaviour component, object? value) => Write(component, 0, value);

    private void Write(object owner, int depth, object? value)
    {
        Step step = _steps[depth];
        if (depth < _steps.Length - 1)
        {
            object child = Read(owner, step) ?? throw new SceneToolException($"'{Path}' no longer exists.");
            Write(child, depth + 1, value);
            if (!child.GetType().IsValueType) return;
            value = child; // a changed struct has to be stored back in its owner
        }

        if (step.Index >= 0) ((IList)owner)[step.Index] = value;
        else if (step.Setter != null) step.Setter.SetValue(owner, value);
        else ((FieldInfo)step.Read!).SetValue(owner, value);
    }

    private static object? Read(object owner, Step step)
        => step.Index >= 0 ? ((IList)owner)[step.Index]
            : step.Read is FieldInfo field ? field.GetValue(owner)
            : ((PropertyInfo)step.Read!).GetValue(owner);
}
