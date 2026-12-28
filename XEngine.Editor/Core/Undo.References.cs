using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;

using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Core;

public static partial class Undo
{
    private const int MaxReferenceDepth = 8;

    private static readonly Dictionary<Type, FieldInfo[]> s_referenceFields = [];

    /// <summary>
    /// Recreating or copying an object leaves dead references: the new object refers to detached copies of
    /// the scene objects it used, and the scene still refers to the disposed original. All of them keep
    /// their identifiers, so use those to point every such field at the object that is in the scene.
    /// </summary>
    internal static void RelinkSceneReferences(Scene scene)
    {
        var live = new Dictionary<Guid, object>();
        var components = new List<MonoBehaviour>();
        foreach (GameObject go in scene.AllObjects)
        {
            live[go.Identifier] = go;
            foreach (MonoBehaviour component in go.GetComponents())
            {
                live[component.Identifier] = component;
                components.Add(component);
            }
        }

        foreach (MonoBehaviour component in components)
        {
            bool changed = false;
            foreach (FieldInfo field in ReferenceFields(component.GetType()))
            {
                object? value = field.GetValue(component);
                if (Relink(ref value, live, 0, ref changed)) field.SetValue(component, value);
            }
            if (changed) component.OnValidate();
        }
    }

    /// <summary>Returns true when the caller has to store <paramref name="value"/> again.</summary>
    private static bool Relink(ref object? value, Dictionary<Guid, object> live, int depth, ref bool changed)
    {
        if (value is GameObject or MonoBehaviour)
        {
            Guid id = value is GameObject go ? go.Identifier : ((MonoBehaviour)value).Identifier;
            if (!live.TryGetValue(id, out object? current) || ReferenceEquals(current, value) || current.GetType() != value.GetType())
                return false;
            value = current;
            changed = true;
            return true;
        }
        if (value == null || depth == MaxReferenceDepth) return false;

        Type type = value.GetType();
        if (value is IList list)
        {
            if (SceneValueConverter.ElementType(type) is not { } element || !MayHoldReferences(element)) return false;
            for (int i = 0; i < list.Count; i++)
            {
                object? item = list[i];
                if (Relink(ref item, live, depth + 1, ref changed)) list[i] = item;
            }
            return false;
        }

        if (!SceneValueConverter.IsPlainObject(type)) return false;
        bool stored = false;
        foreach (FieldInfo field in ReferenceFields(type))
        {
            object? item = field.GetValue(value);
            if (!Relink(ref item, live, depth + 1, ref changed)) continue;
            field.SetValue(value, item);
            stored = true;
        }
        return stored && type.IsValueType;
    }

    private static FieldInfo[] ReferenceFields(Type type)
    {
        if (!s_referenceFields.TryGetValue(type, out FieldInfo[]? fields))
            s_referenceFields[type] = fields = Array.FindAll(SceneValueConverter.Fields(type), field => MayHoldReferences(field.FieldType));
        return fields;
    }

    private static bool MayHoldReferences(Type type)
        => !type.IsPrimitive && !type.IsEnum && type != typeof(string) && type != typeof(Guid)
            && !typeof(IAssetRef).IsAssignableFrom(type) && SceneValueConverter.VectorFields(type) == null;
}
