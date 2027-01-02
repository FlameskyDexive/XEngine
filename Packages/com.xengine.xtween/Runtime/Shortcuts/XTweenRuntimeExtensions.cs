// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Runtime;
using XEngine.Runtime.UI;
using XEngine.Vector;

namespace XEngine.XTween;

/// <summary>
/// Convenience tween shortcuts for built-in <c>XEngine.Runtime</c> components
/// (<see cref="Camera"/>, <see cref="Light"/>, <see cref="AudioSource"/>,
/// <see cref="CanvasGroup"/>, <see cref="RectTransform"/>).
/// Zero dependency on any optional UI package.
/// </summary>
public static class XTweenRuntimeExtensions
{
    private static T LinkComponent<T>(T tween, MonoBehaviour component) where T : XTweenBase
    {
        tween.SetTarget(component);
        if (component.GameObject is not null)
            tween.SetLink(component.GameObject);
        return tween;
    }

    // ───────────────────────── Camera ─────────────────────────

    public static XTweener<float> XFov(this Camera camera, float endValue, float duration)
        => LinkComponent(XTween.To(() => camera.FieldOfView, v => camera.FieldOfView = v, endValue, duration), camera);

    public static XTweener<float> XOrthoSize(this Camera camera, float endValue, float duration)
        => LinkComponent(XTween.To(() => camera.OrthographicSize, v => camera.OrthographicSize = v, endValue, duration), camera);

    // ───────────────────────── Light ─────────────────────────

    public static XTweener<float> XIntensity(this Light light, float endValue, float duration)
        => LinkComponent(XTween.To(() => light.Intensity, v => light.Intensity = v, endValue, duration), light);

    public static XTweener<Color> XColor(this Light light, Color endValue, float duration)
        => LinkComponent(XTween.To(() => light.Color, v => light.Color = v, endValue, duration), light);

    // ───────────────────────── AudioSource ─────────────────────────

    public static XTweener<float> XVolume(this AudioSource source, float endValue, float duration)
        => LinkComponent(XTween.To(() => source.Volume, v => source.Volume = v, endValue, duration), source);

    public static XTweener<float> XPitch(this AudioSource source, float endValue, float duration)
        => LinkComponent(XTween.To(() => source.Pitch, v => source.Pitch = v, endValue, duration), source);

    // ───────────────────────── Built-in Runtime RectTransform & CanvasGroup ─────────────────────────

    public static XTweener<float> XFade(this CanvasGroup group, float endAlpha, float duration)
        => LinkComponent(XTween.To(() => group.Alpha, v => group.Alpha = v, endAlpha, duration), group);

    public static XTweener<Float2> XAnchorPos(this RectTransform rect, Float2 endValue, float duration)
        => LinkComponent(XTween.To(() => rect.AnchoredPosition, v => rect.AnchoredPosition = v, endValue, duration), rect);

    public static XTweener<Float2> XSizeDelta(this RectTransform rect, Float2 endValue, float duration)
        => LinkComponent(XTween.To(() => rect.SizeDelta, v => rect.SizeDelta = v, endValue, duration), rect);
}
