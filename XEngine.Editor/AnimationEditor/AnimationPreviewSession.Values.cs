using System;
using System.Collections.Generic;
using System.Reflection;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.AnimationEditor;

public sealed partial class AnimationPreviewSession
{
    private readonly record struct ValueSnap(MonoBehaviour Target, MemberInfo Member, object Value);
    private readonly record struct ShapeSnap(SkinnedMeshRenderer Target, Mesh Mesh, int Index, float Value);
    private readonly List<ValueSnap> _values = new();
    private readonly List<ShapeSnap> _shapes = new();

    private void CaptureValues(GameObject target, AnimationClip clip)
    {
        var bindingRoot = target.GetComponent<Animator>()?.SkeletonRoot?.GameObject ?? target;
        if (bindingRoot.IsDisposed) throw new InvalidOperationException("Preview skeleton root was destroyed.");
        if (!GameObject.IsChildOrSameTransform(bindingRoot, target)) CaptureRecursive(bindingRoot);
        CaptureShapes(target);
        if (!GameObject.IsChildOrSameTransform(bindingRoot, target)) CaptureShapes(bindingRoot);
        var curves = clip.GenericCurves;
        for (int i = 0; i < curves.Count; i++)
        {
            var curve = curves[i];
            var node = curve.Path.Length == 0 ? bindingRoot.Transform : bindingRoot.Transform.Find(curve.Path);
            if (node == null) continue;
            foreach (var component in node.GameObject.GetComponents())
            {
                var type = component.GetType();
                if (type.Name != curve.TypeName && type.FullName != curve.TypeName) continue;
                // Match GenericCurveBinder's first component and property-before-field resolution.
                var property = type.GetProperty(curve.Property, BindingFlags.Instance | BindingFlags.Public);
                if (property is { SetMethod: not null } && IsScalar(property.PropertyType))
                {
                    if (property.GetMethod == null || property.GetIndexParameters().Length != 0)
                        throw new NotSupportedException("Animation preview requires a readable scalar property: " + curve.Property);
                    _values.Add(new(component, property, property.GetValue(component)!));
                }
                else
                {
                    var field = type.GetField(curve.Property, BindingFlags.Instance | BindingFlags.Public);
                    if (field != null && IsScalar(field.FieldType))
                        _values.Add(new(component, field, field.GetValue(component)!));
                }
                break;
            }
        }
    }

    private static bool IsScalar(Type type) => type == typeof(float) || type == typeof(bool);

    private void CaptureShapes(GameObject target)
    {
        var renderer = target.GetComponent<SkinnedMeshRenderer>();
        if (renderer?.SharedMesh.Res is { IsDisposed: false } mesh)
            for (int i = 0; i < mesh.BlendShapeCount; i++)
                _shapes.Add(new(renderer, mesh, i, renderer.GetBlendShapeWeight(i)));
        for (int i = 0; i < target.Children.Count; i++) CaptureShapes(target.Children[i]);
    }

    private void RestoreValues()
    {
        for (int i = 0; i < _shapes.Count; i++)
        {
            var snap = _shapes[i];
            try
            {
                if (StillRegistered(snap.Target) && ReferenceEquals(snap.Mesh, snap.Target.SharedMesh.Res)
                    && !snap.Mesh.IsDisposed && snap.Index < snap.Mesh.BlendShapeCount)
                    snap.Target.SetBlendShapeWeight(snap.Index, snap.Value);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("Animation preview could not restore blend shape: " + ex.GetBaseException().Message);
            }
        }
        for (int i = _values.Count - 1; i >= 0; i--)
        {
            var snap = _values[i];
            if (!StillRegistered(snap.Target)) continue;
            try
            {
                if (snap.Member is PropertyInfo property)
                {
                    if (!Equals(property.GetValue(snap.Target), snap.Value)) property.SetValue(snap.Target, snap.Value);
                }
                else if (snap.Member is FieldInfo field)
                {
                    if (!Equals(field.GetValue(snap.Target), snap.Value)) field.SetValue(snap.Target, snap.Value);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("Animation preview could not restore " + snap.Member.Name + ": " + ex.GetBaseException().Message);
            }
        }
    }

    private static bool StillRegistered(MonoBehaviour target) => !target.IsDisposed && !target.GameObject.IsDisposed
        && ReferenceEquals(target.GameObject.GetComponentByIdentifier(target.Identifier), target);

    private void ClearValues() { _values.Clear(); _shapes.Clear(); }
}
