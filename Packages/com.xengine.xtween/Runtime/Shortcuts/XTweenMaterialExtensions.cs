// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.XTween;

/// <summary>
/// Convenience tween shortcuts for <see cref="Material"/> shader properties.
/// Auto-links the <see cref="Material"/> instance so disposed materials stop receiving writes cleanly.
/// </summary>
public static class XTweenMaterialExtensions
{
    private static T AttachMaterialLink<T>(T tween, Material material) where T : XTweenBase
        => tween.SetTarget(material).SetLink(material);

    public static XTweener<Color> XColor(this Material material, string propertyName, Color endValue, float duration)
        => AttachMaterialLink(
            XTween.To(
                () => material._properties.GetColor(propertyName),
                v => material.SetColor(propertyName, v),
                endValue,
                duration),
            material);

    public static XTweener<float> XFade(this Material material, string propertyName, float endAlpha, float duration)
        => AttachMaterialLink(
            XTween.To(
                () => material._properties.GetColor(propertyName).A,
                a =>
                {
                    Color c = material._properties.GetColor(propertyName);
                    c.A = a;
                    material.SetColor(propertyName, c);
                },
                endAlpha,
                duration),
            material);

    public static XTweener<float> XFloat(this Material material, string propertyName, float endValue, float duration)
        => AttachMaterialLink(
            XTween.To(
                () => material._properties.GetFloat(propertyName),
                v => material.SetFloat(propertyName, v),
                endValue,
                duration),
            material);

    public static XTweener<int> XInt(this Material material, string propertyName, int endValue, float duration)
        => AttachMaterialLink(
            XTween.To(
                () => material._properties.GetInt(propertyName),
                v => material.SetInt(propertyName, v),
                endValue,
                duration),
            material);

    public static XTweener<Float2> XVector2(this Material material, string propertyName, Float2 endValue, float duration)
        => AttachMaterialLink(
            XTween.To(
                () => material._properties.GetVector2(propertyName),
                v => material.SetVector(propertyName, v),
                endValue,
                duration),
            material);

    public static XTweener<Float3> XVector3(this Material material, string propertyName, Float3 endValue, float duration)
        => AttachMaterialLink(
            XTween.To(
                () => material._properties.GetVector3(propertyName),
                v => material.SetVector(propertyName, v),
                endValue,
                duration),
            material);

    public static XTweener<Float4> XVector4(this Material material, string propertyName, Float4 endValue, float duration)
        => AttachMaterialLink(
            XTween.To(
                () => material._properties.GetVector4(propertyName),
                v => material.SetVector(propertyName, v),
                endValue,
                duration),
            material);

    public static XTweener<Float2> XTiling(this Material material, string textureName, Float2 endValue, float duration)
        => AttachMaterialLink(
            XTween.To(
                () => material.GetTextureScale(textureName),
                v => material.SetTextureScale(textureName, v),
                endValue,
                duration),
            material);

    public static XTweener<Float2> XOffset(this Material material, string textureName, Float2 endValue, float duration)
        => AttachMaterialLink(
            XTween.To(
                () => material.GetTextureOffset(textureName),
                v => material.SetTextureOffset(textureName, v),
                endValue,
                duration),
            material);

    public static int XKill(this Material material, bool complete = false) => XTween.Kill(material, complete);
    public static int XComplete(this Material material) => XTween.Complete(material);
}
