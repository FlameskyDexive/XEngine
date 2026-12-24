// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Reflection;

using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Runtime.UI;
using XEngine.Vector;
using AnimationCurve = XEngine.Runtime.AnimationCurve;

namespace XEngine.Animation;

/// <summary>
/// Bind-time resolution of <see cref="AnimationClip.GenericCurve"/> and
/// <see cref="AnimationClip.SpriteTrack"/> tracks. String and reflection work happens here (cold);
/// <see cref="Apply"/> and <see cref="ApplySprites"/> are indexed loops over prebuilt slots (zero GC).
/// </summary>
internal static class GenericCurveBinder
{
    // Reflection field writes accept object. Reuse these boxes for Boolean fields on AOT too;
    // no emitted IL, expression compilation or per-frame boxing is required.
    private static readonly object BoxedTrue = true;
    private static readonly object BoxedFalse = false;

    public struct Slot
    {
        public AnimationCurve Curve;
        public Action<float>? SetFloat;
        public Transform? Transform;
        public byte TransformChannel; // 0=none, 1-3 pos, 4-7 rot, 8-10 scale, 11-13 euler
    }

    public struct SpriteSlot
    {
        public AnimationClip.SpriteTrack Track;
        public SpriteRenderer? SpriteRenderer;
        public UIImage? UIImage;
        public Action<AssetRef<Sprite>>? SetSprite;
    }

    public static Slot[] Bind(AnimationClip clip, Transform root)
    {
        var curves = clip.GenericCurves;
        int n = curves.Count;
        if (n == 0)
            return Array.Empty<Slot>();

        var slots = new Slot[n];
        for (int i = 0; i < n; i++)
        {
            AnimationClip.GenericCurve g = curves[i];
            slots[i].Curve = g.Curve;
            Transform? node = string.IsNullOrEmpty(g.Path) ? root : root.Find(g.Path);
            if (node == null)
                continue;

            if (IsGameObjectType(g.TypeName))
            {
                if (g.Property == "m_IsActive" || g.Property == "ActiveSelf" || g.Property == "Enabled")
                {
                    GameObject go = node.GameObject;
                    slots[i].SetFloat = v => go.Enabled = MathF.Abs(v) > 0.001f;
                }
                continue;
            }

            if (IsTransformType(g.TypeName))
            {
                byte ch = TransformChannelId(g.Property);
                if (ch != 0)
                {
                    slots[i].Transform = node;
                    slots[i].TransformChannel = ch;
                    continue;
                }
            }

            MonoBehaviour? mb = FindComponent(node.GameObject, g.TypeName);
            if (mb == null)
                continue;
            slots[i].SetFloat = BindFloatSetter(mb, g.Property);
        }
        return slots;
    }

    public static SpriteSlot[] BindSprites(AnimationClip clip, Transform root)
    {
        var tracks = clip.SpriteTracks;
        int n = tracks.Count;
        if (n == 0)
            return Array.Empty<SpriteSlot>();

        var slots = new SpriteSlot[n];
        for (int i = 0; i < n; i++)
        {
            AnimationClip.SpriteTrack track = tracks[i];
            slots[i].Track = track;
            Transform? node = string.IsNullOrEmpty(track.Path) ? root : root.Find(track.Path);
            if (node == null)
                continue;

            GameObject go = node.GameObject;
            if (string.IsNullOrEmpty(track.TypeName) || MatchesTypeName(typeof(SpriteRenderer), track.TypeName))
            {
                SpriteRenderer? sr = go.GetComponent<SpriteRenderer>();
                if (sr != null)
                {
                    slots[i].SpriteRenderer = sr;
                    continue;
                }
            }

            if (MatchesTypeName(typeof(UIImage), track.TypeName) || track.TypeName == "Image")
            {
                UIImage? img = go.GetComponent<UIImage>();
                if (img != null)
                {
                    slots[i].UIImage = img;
                    continue;
                }
            }

            // Fallback: find matching component and bind a Sprite property setter if present.
            MonoBehaviour? comp = FindComponent(go, track.TypeName);
            if (comp is SpriteRenderer srFallback)
            {
                slots[i].SpriteRenderer = srFallback;
            }
            else if (comp is UIImage imgFallback)
            {
                slots[i].UIImage = imgFallback;
            }
            else if (comp != null)
            {
                PropertyInfo? prop = comp.GetType().GetProperty("Sprite", BindingFlags.Instance | BindingFlags.Public);
                if (prop != null && prop.PropertyType == typeof(AssetRef<Sprite>) && prop.SetMethod != null)
                    slots[i].SetSprite = (Action<AssetRef<Sprite>>)Delegate.CreateDelegate(typeof(Action<AssetRef<Sprite>>), comp, prop.SetMethod);
            }
        }

        return slots;
    }

    [HotPath]
    public static void Apply(Slot[] slots, float time)
    {
        int n = slots.Length;
        for (int i = 0; i < n; i++)
        {
            AnimationCurve curve = slots[i].Curve;
            if (curve == null)
                continue;
            float v = curve.Evaluate(time);
            Action<float>? set = slots[i].SetFloat;
            if (set != null)
            {
                set(v);
                continue;
            }
            Transform? t = slots[i].Transform;
            if (t == null)
                continue;
            ApplyTransform(t, slots[i].TransformChannel, v);
        }
    }

    [HotPath]
    public static void ApplySprites(SpriteSlot[] slots, float time)
    {
        int n = slots.Length;
        for (int i = 0; i < n; i++)
        {
            AnimationClip.SpriteTrack track = slots[i].Track;
            if (track == null || !track.TryEvaluateAt(time, out AssetRef<Sprite> sprite))
                continue;

            SpriteRenderer? sr = slots[i].SpriteRenderer;
            if (sr != null)
            {
                sr.Sprite = sprite;
                continue;
            }

            UIImage? img = slots[i].UIImage;
            if (img != null)
            {
                img.Sprite = sprite;
                continue;
            }

            slots[i].SetSprite?.Invoke(sprite);
        }
    }

    private static void ApplyTransform(Transform t, byte channel, float v)
    {
        switch (channel)
        {
            case 1:
            {
                Float3 p = t.LocalPosition;
                t.LocalPosition = new Float3(v, p.Y, p.Z);
                break;
            }
            case 2:
            {
                Float3 p = t.LocalPosition;
                t.LocalPosition = new Float3(p.X, v, p.Z);
                break;
            }
            case 3:
            {
                Float3 p = t.LocalPosition;
                t.LocalPosition = new Float3(p.X, p.Y, v);
                break;
            }
            case 4:
            {
                Quaternion q = t.LocalRotation;
                t.LocalRotation = new Quaternion(v, q.Y, q.Z, q.W);
                break;
            }
            case 5:
            {
                Quaternion q = t.LocalRotation;
                t.LocalRotation = new Quaternion(q.X, v, q.Z, q.W);
                break;
            }
            case 6:
            {
                Quaternion q = t.LocalRotation;
                t.LocalRotation = new Quaternion(q.X, q.Y, v, q.W);
                break;
            }
            case 7:
            {
                Quaternion q = t.LocalRotation;
                t.LocalRotation = new Quaternion(q.X, q.Y, q.Z, v);
                break;
            }
            case 8:
            {
                Float3 s = t.LocalScale;
                t.LocalScale = new Float3(v, s.Y, s.Z);
                break;
            }
            case 9:
            {
                Float3 s = t.LocalScale;
                t.LocalScale = new Float3(s.X, v, s.Z);
                break;
            }
            case 10:
            {
                Float3 s = t.LocalScale;
                t.LocalScale = new Float3(s.X, s.Y, v);
                break;
            }
            case 11:
            {
                Float3 e = t.LocalEulerAngles;
                t.LocalEulerAngles = new Float3(v, e.Y, e.Z);
                break;
            }
            case 12:
            {
                Float3 e = t.LocalEulerAngles;
                t.LocalEulerAngles = new Float3(e.X, v, e.Z);
                break;
            }
            case 13:
            {
                Float3 e = t.LocalEulerAngles;
                t.LocalEulerAngles = new Float3(e.X, e.Y, v);
                break;
            }
        }
    }

    private static bool IsGameObjectType(string typeName)
        => typeName == "GameObject"
           || typeName.EndsWith(".GameObject", StringComparison.Ordinal);

    private static bool IsTransformType(string typeName)
        => typeName == "Transform"
           || typeName.EndsWith(".Transform", StringComparison.Ordinal)
           || typeName == "XEngine.Runtime.Transform"
           || typeName == "RectTransform"
           || typeName.EndsWith(".RectTransform", StringComparison.Ordinal);

    private static bool MatchesTypeName(Type type, string typeName)
        => type.Name == typeName || type.FullName == typeName;

    private static byte TransformChannelId(string property)
    {
        if (property == "localPosition.x" || property == "m_LocalPosition.x" || property == "PosX") return 1;
        if (property == "localPosition.y" || property == "m_LocalPosition.y" || property == "PosY") return 2;
        if (property == "localPosition.z" || property == "m_LocalPosition.z" || property == "PosZ") return 3;
        if (property == "localRotation.x" || property == "m_LocalRotation.x" || property == "RotX") return 4;
        if (property == "localRotation.y" || property == "m_LocalRotation.y" || property == "RotY") return 5;
        if (property == "localRotation.z" || property == "m_LocalRotation.z" || property == "RotZ") return 6;
        if (property == "localRotation.w" || property == "m_LocalRotation.w" || property == "RotW") return 7;
        if (property == "localScale.x" || property == "m_LocalScale.x" || property == "ScaleX") return 8;
        if (property == "localScale.y" || property == "m_LocalScale.y" || property == "ScaleY") return 9;
        if (property == "localScale.z" || property == "m_LocalScale.z" || property == "ScaleZ") return 10;
        if (property == "localEulerAnglesRaw.x" || property == "localEulerAngles.x" || property == "m_LocalEulerAngles.x") return 11;
        if (property == "localEulerAnglesRaw.y" || property == "localEulerAngles.y" || property == "m_LocalEulerAngles.y") return 12;
        if (property == "localEulerAnglesRaw.z" || property == "localEulerAngles.z" || property == "m_LocalEulerAngles.z") return 13;
        return 0;
    }

    private static MonoBehaviour? FindComponent(GameObject go, string typeName)
    {
        if (string.IsNullOrEmpty(typeName))
            return null;

        foreach (MonoBehaviour comp in go.GetComponents())
        {
            Type t = comp.GetType();
            if (t.Name == typeName || t.FullName == typeName)
                return comp;
        }

        // Common UI component aliases (bare and namespaced legacy type names).
        if (typeName == "Image" || typeName == "UnityEngine.UI.Image")
            return go.GetComponent<UIImage>();
        if (typeName == "Text" || typeName == "UnityEngine.UI.Text")
            return go.GetComponent<TextComponent>();

        return null;
    }

    private static Action<float>? BindFloatSetter(MonoBehaviour target, string property)
    {
        if (string.IsNullOrEmpty(property))
            return null;

        // Component enabled flag (legacy m_Enabled / XEngine Enabled).
        if (property == "m_Enabled" || property == "Enabled")
            return v => target.Enabled = MathF.Abs(v) > 0.001f;

        // MaterialPropertyBlock curves ("material._Color.a", "material._Cutoff", etc.) — zero alloc per frame.
        if (property.StartsWith("material.", StringComparison.Ordinal))
        {
            Action<float>? matSetter = BindMaterialPropertySetter(target, property.Substring("material.".Length));
            if (matSetter != null)
                return matSetter;
        }

        // Fast typed binders for core 2D / UI / Lighting / Physics2D components (avoid reflection & boxing).
        Action<float>? typed = target switch
        {
            SpriteRenderer sr => BindSpriteRenderer(sr, property),
            RectTransform rt => BindRectTransform(rt, property),
            UIImage img => BindUIImage(img, property),
            TextComponent txt => BindTextComponent(txt, property),
            CanvasGroup cg => BindCanvasGroup(cg, property),
            Light light => BindLight(light, property),
            Light2D light2d => BindLight2D(light2d, property),
            BoxCollider2D box => BindBoxCollider2D(box, property),
            CircleCollider2D circle => BindCircleCollider2D(circle, property),
            CapsuleCollider2D capsule => BindCapsuleCollider2D(capsule, property),
            Collider2D col => BindCollider2DBase(col, property),
            _ => null
        };
        if (typed != null)
            return typed;

        // Dotted nested-struct property/field fallback (e.g. "MyColor.a", "MyOffset.x") on any MonoBehaviour.
        int dot = property.IndexOf('.');
        if (dot > 0 && dot < property.Length - 1)
        {
            string outerName = property.Substring(0, dot);
            string subName = property.Substring(dot + 1);
            Action<float>? nested = BindNestedStructReflection(target, outerName, subName);
            if (nested != null)
                return nested;
        }

        Type t = target.GetType();
        PropertyInfo? p = t.GetProperty(property, BindingFlags.Instance | BindingFlags.Public);
        if (p != null && p.PropertyType == typeof(float) && p.SetMethod != null)
            return (Action<float>)Delegate.CreateDelegate(typeof(Action<float>), target, p.SetMethod);
        if (p != null && p.PropertyType == typeof(bool) && p.SetMethod != null)
        {
            var set = (Action<bool>)Delegate.CreateDelegate(typeof(Action<bool>), target, p.SetMethod);
            return v => set(MathF.Abs(v) > 0.001f);
        }
        if (p != null && p.PropertyType == typeof(int) && p.SetMethod != null)
        {
            var set = (Action<int>)Delegate.CreateDelegate(typeof(Action<int>), target, p.SetMethod);
            return v => set((int)MathF.Round(v));
        }

        FieldInfo? f = t.GetField(property, BindingFlags.Instance | BindingFlags.Public);
        if (f != null && f.FieldType == typeof(float))
        {
            object boxed = target;
            return v => f.SetValue(boxed, v);
        }
        if (f != null && f.FieldType == typeof(bool) && !f.IsInitOnly)
            return v => f.SetValue(target, MathF.Abs(v) > 0.001f ? BoxedTrue : BoxedFalse);
        return null;
    }

    private static Action<float>? BindSpriteRenderer(SpriteRenderer sr, string property) => property switch
    {
        "Color.r" or "Color.R" or "m_Color.r" => v => { Color c = sr.Color; sr.Color = new Color(v, c.G, c.B, c.A); },
        "Color.g" or "Color.G" or "m_Color.g" => v => { Color c = sr.Color; sr.Color = new Color(c.R, v, c.B, c.A); },
        "Color.b" or "Color.B" or "m_Color.b" => v => { Color c = sr.Color; sr.Color = new Color(c.R, c.G, v, c.A); },
        "Color.a" or "Color.A" or "m_Color.a" => v => { Color c = sr.Color; sr.Color = new Color(c.R, c.G, c.B, v); },
        "FlipX" or "m_FlipX" => v => sr.FlipX = MathF.Abs(v) > 0.001f,
        "FlipY" or "m_FlipY" => v => sr.FlipY = MathF.Abs(v) > 0.001f,
        "SortingOrder" or "m_SortingOrder" => v => sr.SortingOrder = (int)MathF.Round(v),
        "Size.x" or "Size.X" or "m_Size.x" => v => { Float2 s = sr.Size; sr.Size = new Float2(v, s.Y); },
        "Size.y" or "Size.Y" or "m_Size.y" => v => { Float2 s = sr.Size; sr.Size = new Float2(s.X, v); },
        _ => null
    };

    private static Action<float>? BindRectTransform(RectTransform rt, string property) => property switch
    {
        "AnchoredPosition.x" or "AnchoredPosition.X" or "m_AnchoredPosition.x" => v => { Float2 p = rt.AnchoredPosition; rt.AnchoredPosition = new Float2(v, p.Y); },
        "AnchoredPosition.y" or "AnchoredPosition.Y" or "m_AnchoredPosition.y" => v => { Float2 p = rt.AnchoredPosition; rt.AnchoredPosition = new Float2(p.X, v); },
        "SizeDelta.x" or "SizeDelta.X" or "m_SizeDelta.x" => v => { Float2 s = rt.SizeDelta; rt.SizeDelta = new Float2(v, s.Y); },
        "SizeDelta.y" or "SizeDelta.Y" or "m_SizeDelta.y" => v => { Float2 s = rt.SizeDelta; rt.SizeDelta = new Float2(s.X, v); },
        "AnchorMin.x" or "AnchorMin.X" or "m_AnchorMin.x" => v => { Float2 a = rt.AnchorMin; rt.AnchorMin = new Float2(v, a.Y); },
        "AnchorMin.y" or "AnchorMin.Y" or "m_AnchorMin.y" => v => { Float2 a = rt.AnchorMin; rt.AnchorMin = new Float2(a.X, v); },
        "AnchorMax.x" or "AnchorMax.X" or "m_AnchorMax.x" => v => { Float2 a = rt.AnchorMax; rt.AnchorMax = new Float2(v, a.Y); },
        "AnchorMax.y" or "AnchorMax.Y" or "m_AnchorMax.y" => v => { Float2 a = rt.AnchorMax; rt.AnchorMax = new Float2(a.X, v); },
        "Pivot.x" or "Pivot.X" or "m_Pivot.x" => v => { Float2 p = rt.Pivot; rt.Pivot = new Float2(v, p.Y); },
        "Pivot.y" or "Pivot.Y" or "m_Pivot.y" => v => { Float2 p = rt.Pivot; rt.Pivot = new Float2(p.X, v); },
        _ => null
    };

    private static Action<float>? BindUIImage(UIImage img, string property) => property switch
    {
        "Color.r" or "Color.R" or "m_Color.r" => v => { Color c = img.Color; img.Color = new Color(v, c.G, c.B, c.A); },
        "Color.g" or "Color.G" or "m_Color.g" => v => { Color c = img.Color; img.Color = new Color(c.R, v, c.B, c.A); },
        "Color.b" or "Color.B" or "m_Color.b" => v => { Color c = img.Color; img.Color = new Color(c.R, c.G, v, c.A); },
        "Color.a" or "Color.A" or "m_Color.a" => v => { Color c = img.Color; img.Color = new Color(c.R, c.G, c.B, v); },
        "FillAmount" or "m_FillAmount" => v => img.FillAmount = v,
        _ => null
    };

    private static Action<float>? BindTextComponent(TextComponent txt, string property) => property switch
    {
        "Color.r" or "Color.R" or "TextColor.r" or "TextColor.R" or "m_Color.r" => v => { Color c = txt.TextColor; txt.TextColor = new Color(v, c.G, c.B, c.A); },
        "Color.g" or "Color.G" or "TextColor.g" or "TextColor.G" or "m_Color.g" => v => { Color c = txt.TextColor; txt.TextColor = new Color(c.R, v, c.B, c.A); },
        "Color.b" or "Color.B" or "TextColor.b" or "TextColor.B" or "m_Color.b" => v => { Color c = txt.TextColor; txt.TextColor = new Color(c.R, c.G, v, c.A); },
        "Color.a" or "Color.A" or "TextColor.a" or "TextColor.A" or "m_Color.a" => v => { Color c = txt.TextColor; txt.TextColor = new Color(c.R, c.G, c.B, v); },
        "Size" or "FontSize" or "m_FontData.m_FontSize" => v => txt.Size = (int)MathF.Round(v),
        _ => null
    };

    private static Action<float>? BindCanvasGroup(CanvasGroup cg, string property) => property switch
    {
        "Alpha" or "m_Alpha" => v => cg.Alpha = v,
        "Interactable" or "m_Interactable" => v => cg.Interactable = MathF.Abs(v) > 0.001f,
        "BlocksRaycasts" or "m_BlocksRaycasts" => v => cg.BlocksRaycasts = MathF.Abs(v) > 0.001f,
        _ => null
    };

    private static Action<float>? BindLight(Light light, string property) => property switch
    {
        "Intensity" or "m_Intensity" => v => light.Intensity = v,
        "ShadowStrength" or "m_Shadows.m_Strength" => v => light.ShadowStrength = v,
        "Color.r" or "Color.R" or "m_Color.r" => v => { Color c = light.Color; light.Color = new Color(v, c.G, c.B, c.A); },
        "Color.g" or "Color.G" or "m_Color.g" => v => { Color c = light.Color; light.Color = new Color(c.R, v, c.B, c.A); },
        "Color.b" or "Color.B" or "m_Color.b" => v => { Color c = light.Color; light.Color = new Color(c.R, c.G, v, c.A); },
        "Color.a" or "Color.A" or "m_Color.a" => v => { Color c = light.Color; light.Color = new Color(c.R, c.G, c.B, v); },
        _ => null
    };

    private static Action<float>? BindLight2D(Light2D light, string property) => property switch
    {
        "Intensity" or "m_Intensity" => v => light.Intensity = v,
        "InnerRadius" or "m_PointLightInnerRadius" => v => light.InnerRadius = v,
        "OuterRadius" or "m_PointLightOuterRadius" => v => light.OuterRadius = v,
        "Falloff" or "m_FalloffIntensity" => v => light.Falloff = v,
        "ShadowIntensity" => v => light.ShadowIntensity = v,
        "Color.r" or "Color.R" or "m_Color.r" => v => { Color c = light.Color; light.Color = new Color(v, c.G, c.B, c.A); },
        "Color.g" or "Color.G" or "m_Color.g" => v => { Color c = light.Color; light.Color = new Color(c.R, v, c.B, c.A); },
        "Color.b" or "Color.B" or "m_Color.b" => v => { Color c = light.Color; light.Color = new Color(c.R, c.G, v, c.A); },
        "Color.a" or "Color.A" or "m_Color.a" => v => { Color c = light.Color; light.Color = new Color(c.R, c.G, c.B, v); },
        _ => null
    };

    private static Action<float>? BindCollider2DBase(Collider2D col, string property) => property switch
    {
        "Offset.x" or "Offset.X" or "m_Offset.x" => v => { Float2 o = col.Offset; col.Offset = new Float2(v, o.Y); },
        "Offset.y" or "Offset.Y" or "m_Offset.y" => v => { Float2 o = col.Offset; col.Offset = new Float2(o.X, v); },
        "IsTrigger" or "m_IsTrigger" => v => col.IsTrigger = MathF.Abs(v) > 0.001f,
        _ => null
    };

    private static Action<float>? BindBoxCollider2D(BoxCollider2D box, string property) => property switch
    {
        "Size.x" or "Size.X" or "m_Size.x" => v => { Float2 s = box.Size; box.Size = new Float2(v, s.Y); },
        "Size.y" or "Size.Y" or "m_Size.y" => v => { Float2 s = box.Size; box.Size = new Float2(s.X, v); },
        _ => BindCollider2DBase(box, property)
    };

    private static Action<float>? BindCircleCollider2D(CircleCollider2D circle, string property) => property switch
    {
        "Radius" or "m_Radius" => v => circle.Radius = v,
        _ => BindCollider2DBase(circle, property)
    };

    private static Action<float>? BindCapsuleCollider2D(CapsuleCollider2D capsule, string property) => property switch
    {
        "Radius" or "m_Radius" => v => capsule.Radius = v,
        "Height" or "m_Size.y" => v => capsule.Height = v,
        _ => BindCollider2DBase(capsule, property)
    };

    private static Action<float>? BindMaterialPropertySetter(MonoBehaviour target, string matProp)
    {
        Func<PropertyState>? getState = null;
        Func<Material?>? getBaseMaterial = null;

        if (target is SpriteRenderer sr)
        {
            getState = sr.GetOrCreatePropertyBlockState;
            getBaseMaterial = () => sr.Material.Res ?? SpriteRenderer.ResolveDefaultMaterial();
        }
        else if (target is MeshRenderer mr)
        {
            getState = mr.GetOrCreatePropertyBlockState;
            getBaseMaterial = () => mr.Material.Res;
        }
        else if (target is SkinnedMeshRenderer smr)
        {
            getState = smr.GetOrCreatePropertyBlockState;
            getBaseMaterial = () => smr.Materials.Count > 0 ? smr.Materials[0].Res : null;
        }

        if (getState == null)
            return null;

        int dot = matProp.IndexOf('.');
        if (dot < 0)
        {
            string propName = matProp;
            return v => getState().SetFloat(propName, v);
        }

        string name = matProp.Substring(0, dot);
        string channel = matProp.Substring(dot + 1);

        if (channel is "r" or "R" or "g" or "G" or "b" or "B" or "a" or "A")
        {
            int idx = channel switch
            {
                "r" or "R" => 0,
                "g" or "G" => 1,
                "b" or "B" => 2,
                _ => 3
            };
            return v =>
            {
                PropertyState state = getState();
                Color cur;
                if (!state._colors.TryGetValue(name, out cur))
                {
                    Material? baseMat = getBaseMaterial!();
                    cur = baseMat != null && baseMat._properties._colors.TryGetValue(name, out Color matColor)
                        ? matColor
                        : Color.White;
                }
                cur = idx switch
                {
                    0 => new Color(v, cur.G, cur.B, cur.A),
                    1 => new Color(cur.R, v, cur.B, cur.A),
                    2 => new Color(cur.R, cur.G, v, cur.A),
                    _ => new Color(cur.R, cur.G, cur.B, v)
                };
                state.SetColor(name, cur);
            };
        }

        if (channel is "x" or "X" or "y" or "Y" or "z" or "Z" or "w" or "W")
        {
            int idx = channel switch
            {
                "x" or "X" => 0,
                "y" or "Y" => 1,
                "z" or "Z" => 2,
                _ => 3
            };
            return v =>
            {
                PropertyState state = getState();
                Float4 cur;
                if (!state._vectors4.TryGetValue(name, out cur))
                {
                    Material? baseMat = getBaseMaterial!();
                    cur = baseMat != null && baseMat._properties._vectors4.TryGetValue(name, out Float4 matVec)
                        ? matVec
                        : Float4.Zero;
                }
                cur = idx switch
                {
                    0 => new Float4(v, cur.Y, cur.Z, cur.W),
                    1 => new Float4(cur.X, v, cur.Z, cur.W),
                    2 => new Float4(cur.X, cur.Y, v, cur.W),
                    _ => new Float4(cur.X, cur.Y, cur.Z, v)
                };
                state.SetVector(name, cur);
            };
        }

        return null;
    }

    private static Action<float>? BindNestedStructReflection(MonoBehaviour target, string outerName, string subName)
    {
        Type t = target.GetType();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public;

        PropertyInfo? prop = t.GetProperty(outerName, flags);
        if (prop != null && prop.GetMethod != null && prop.SetMethod != null)
        {
            if (prop.PropertyType == typeof(Color))
            {
                var get = (Func<Color>)Delegate.CreateDelegate(typeof(Func<Color>), target, prop.GetMethod);
                var set = (Action<Color>)Delegate.CreateDelegate(typeof(Action<Color>), target, prop.SetMethod);
                return BindColorChannel(get, set, subName);
            }
            if (prop.PropertyType == typeof(Float2))
            {
                var get = (Func<Float2>)Delegate.CreateDelegate(typeof(Func<Float2>), target, prop.GetMethod);
                var set = (Action<Float2>)Delegate.CreateDelegate(typeof(Action<Float2>), target, prop.SetMethod);
                return BindFloat2Channel(get, set, subName);
            }
            if (prop.PropertyType == typeof(Float3))
            {
                var get = (Func<Float3>)Delegate.CreateDelegate(typeof(Func<Float3>), target, prop.GetMethod);
                var set = (Action<Float3>)Delegate.CreateDelegate(typeof(Action<Float3>), target, prop.SetMethod);
                return BindFloat3Channel(get, set, subName);
            }
            if (prop.PropertyType == typeof(Float4))
            {
                var get = (Func<Float4>)Delegate.CreateDelegate(typeof(Func<Float4>), target, prop.GetMethod);
                var set = (Action<Float4>)Delegate.CreateDelegate(typeof(Action<Float4>), target, prop.SetMethod);
                return BindFloat4Channel(get, set, subName);
            }
        }

        FieldInfo? field = t.GetField(outerName, flags);
        if (field != null && !field.IsInitOnly)
        {
            if (field.FieldType == typeof(Color))
                return BindColorChannel(() => (Color)field.GetValue(target)!, c => field.SetValue(target, c), subName);
            if (field.FieldType == typeof(Float2))
                return BindFloat2Channel(() => (Float2)field.GetValue(target)!, f2 => field.SetValue(target, f2), subName);
            if (field.FieldType == typeof(Float3))
                return BindFloat3Channel(() => (Float3)field.GetValue(target)!, f3 => field.SetValue(target, f3), subName);
            if (field.FieldType == typeof(Float4))
                return BindFloat4Channel(() => (Float4)field.GetValue(target)!, f4 => field.SetValue(target, f4), subName);
        }

        return null;
    }

    private static Action<float>? BindColorChannel(Func<Color> get, Action<Color> set, string sub) => sub switch
    {
        "r" or "R" => v => { Color c = get(); set(new Color(v, c.G, c.B, c.A)); },
        "g" or "G" => v => { Color c = get(); set(new Color(c.R, v, c.B, c.A)); },
        "b" or "B" => v => { Color c = get(); set(new Color(c.R, c.G, v, c.A)); },
        "a" or "A" => v => { Color c = get(); set(new Color(c.R, c.G, c.B, v)); },
        _ => null
    };

    private static Action<float>? BindFloat2Channel(Func<Float2> get, Action<Float2> set, string sub) => sub switch
    {
        "x" or "X" => v => { Float2 f = get(); set(new Float2(v, f.Y)); },
        "y" or "Y" => v => { Float2 f = get(); set(new Float2(f.X, v)); },
        _ => null
    };

    private static Action<float>? BindFloat3Channel(Func<Float3> get, Action<Float3> set, string sub) => sub switch
    {
        "x" or "X" => v => { Float3 f = get(); set(new Float3(v, f.Y, f.Z)); },
        "y" or "Y" => v => { Float3 f = get(); set(new Float3(f.X, v, f.Z)); },
        "z" or "Z" => v => { Float3 f = get(); set(new Float3(f.X, f.Y, v)); },
        _ => null
    };

    private static Action<float>? BindFloat4Channel(Func<Float4> get, Action<Float4> set, string sub) => sub switch
    {
        "x" or "X" or "r" or "R" => v => { Float4 f = get(); set(new Float4(v, f.Y, f.Z, f.W)); },
        "y" or "Y" or "g" or "G" => v => { Float4 f = get(); set(new Float4(f.X, v, f.Z, f.W)); },
        "z" or "Z" or "b" or "B" => v => { Float4 f = get(); set(new Float4(f.X, f.Y, v, f.W)); },
        "w" or "W" or "a" or "A" => v => { Float4 f = get(); set(new Float4(f.X, f.Y, f.Z, v)); },
        _ => null
    };
}
