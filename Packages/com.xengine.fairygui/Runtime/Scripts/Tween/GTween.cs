// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

namespace FairyGUI
{
    public static class GTween
    {
        public static bool catchCallbackExceptions = false;

        public static GTweener To(float startValue, float endValue, float duration)
            => TweenManager.CreateTween()._To(startValue, endValue, duration);

        public static GTweener To(Vector2 startValue, Vector2 endValue, float duration)
            => TweenManager.CreateTween()._To(startValue, endValue, duration);

        public static GTweener To(Vector3 startValue, Vector3 endValue, float duration)
            => TweenManager.CreateTween()._To(startValue, endValue, duration);

        public static GTweener To(Vector4 startValue, Vector4 endValue, float duration)
            => TweenManager.CreateTween()._To(startValue, endValue, duration);

        public static GTweener To(Color startValue, Color endValue, float duration)
            => TweenManager.CreateTween()._To(startValue, endValue, duration);

        public static GTweener ToDouble(double startValue, double endValue, float duration)
            => TweenManager.CreateTween()._To(startValue, endValue, duration);

        public static GTweener DelayedCall(float delay)
            => TweenManager.CreateTween().SetDelay(delay);

        public static GTweener Shake(Vector3 startValue, float amplitude, float duration)
            => TweenManager.CreateTween()._Shake(startValue, amplitude, duration);

        public static bool IsTweening(object target)
            => TweenManager.IsTweening(target, TweenPropType.None);

        public static bool IsTweening(object target, TweenPropType propType)
            => TweenManager.IsTweening(target, propType);

        public static void Kill(object target)
            => TweenManager.KillTweens(target, TweenPropType.None, false);

        public static void Kill(object target, bool complete)
            => TweenManager.KillTweens(target, TweenPropType.None, complete);

        public static void Kill(object target, TweenPropType propType, bool complete)
            => TweenManager.KillTweens(target, propType, complete);

        public static GTweener? GetTween(object target)
            => TweenManager.GetTween(target, TweenPropType.None);

        public static GTweener? GetTween(object target, TweenPropType propType)
            => TweenManager.GetTween(target, propType);

        public static void Clean()
            => TweenManager.Clean();

        /// <summary>Advances active tweens by an explicit delta time (useful for deterministic headless stepping).</summary>
        public static void Step(float deltaTime)
            => TweenManager.Update(deltaTime);
    }
}
