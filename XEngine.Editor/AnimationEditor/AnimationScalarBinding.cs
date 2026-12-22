using System;
using System.Reflection;
using XEngine.Runtime;

namespace XEngine.Editor.AnimationEditor;

internal static class AnimationScalarBinding
{
    internal static bool IsBoolean(GameObject? target, string typeName, string property)
    {
        if (target == null || target.IsDisposed) return false;
        foreach (var component in target.GetComponents())
        {
            var type = component.GetType();
            if (type.FullName != typeName && type.Name != typeName) continue;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public;
            var field = type.GetField(property, flags);
            if (field != null) return !field.IsInitOnly && !field.IsLiteral && field.FieldType == typeof(bool);
            var member = type.GetProperty(property, flags);
            return member?.PropertyType == typeof(bool) && member.GetIndexParameters().Length == 0
                && member.GetMethod?.IsPublic == true && member.SetMethod?.IsPublic == true;
        }
        // A rootless old scalar clip has no type metadata. Never guess from 0/1 values.
        return false;
    }

    internal static bool TryRead(GameObject? target, string typeName, string property, out float value)
    {
        value = 0;
        if (target == null || target.IsDisposed) return false;
        foreach (var component in target.GetComponents())
        {
            var type = component.GetType();
            if (type.FullName != typeName && type.Name != typeName) continue;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public;
            var field = type.GetField(property, flags);
            object? sampled;
            try
            {
                if (field != null)
                {
                    if (field.IsInitOnly || field.IsLiteral) return false;
                    sampled = field.GetValue(component);
                }
                else
                {
                    var member = type.GetProperty(property, flags);
                    if (member == null || member.GetIndexParameters().Length != 0
                        || member.GetMethod?.IsPublic != true || member.SetMethod?.IsPublic != true) return false;
                    sampled = member.GetValue(component);
                }
            }
            catch (TargetInvocationException) { return false; }
            if (sampled is bool boolean) { value = boolean ? 1 : 0; return true; }
            if (sampled is float scalar && float.IsFinite(scalar)) { value = scalar; return true; }
            return false;
        }
        return false;
    }

    internal static float KeyValue(float value) => value > .5f ? 1 : 0;
    internal static float DisplayValue(float value) => value != 0 ? 1 : 0;

    internal static KeyFrame NewBooleanKey(float time, float value) => new(time, KeyValue(value))
    {
        InTangentMode = AnimationTangentMode.Constant, OutTangentMode = AnimationTangentMode.Constant,
        Continuity = CurveContinuity.Step,
    };
}
