// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Threading;
using XEngine.Async;
using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.GAS;

/// <summary>
/// Native <see cref="XTask"/>-powered latent AbilityTask helpers modeled after UE's <c>UAbilityTask</c>.
/// Every task automatically binds to <see cref="AbilitySpec.CancelToken"/> so ending or cancelling
/// the owning ability cleanly tears down all pending awaiters and subscriptions with zero leaks.
/// </summary>
public static class AbilityTask
{
    /// <summary>Suspends the ability coroutine for <paramref name="seconds"/> on the engine frame loop.</summary>
    public static XTask Delay(
        AbilitySpec spec,
        float seconds,
        DelayType delayType = DelayType.DeltaTime,
        FrameTiming timing = FrameTiming.Update)
    {
        if (spec == null) throw new ArgumentNullException(nameof(spec));
        if (seconds <= 0f) return XTask.CompletedTask;
        return XTask.Delay(TimeSpan.FromSeconds(seconds), delayType, timing, spec.CancelToken, cancelImmediately: true);
    }

    /// <summary>Suspends the ability coroutine for <paramref name="frames"/> simulation frames.</summary>
    public static XTask DelayFrame(AbilitySpec spec, int frames, FrameTiming timing = FrameTiming.Update)
    {
        if (spec == null) throw new ArgumentNullException(nameof(spec));
        return XTask.DelayFrame(frames, timing, spec.CancelToken, cancelImmediately: true);
    }

    /// <summary>Awaits the next <see cref="GameplayEventData"/> matching <paramref name="eventTag"/> on the owner ASC.</summary>
    public static XTask<GameplayEventData> WaitGameplayEvent(AbilitySpec spec, GameplayTag eventTag, bool exactMatch = false)
    {
        if (spec == null) throw new ArgumentNullException(nameof(spec));
        CancellationToken ct = spec.CancelToken;
        if (ct.IsCancellationRequested)
            return XTask.FromCanceled<GameplayEventData>(ct);

        var tcs = AutoResetXTaskCompletionSource<GameplayEventData>.Create();
        GameplayEventRouter router = spec.Owner.Events;
        CancellationTokenRegistration reg = default;
        GameplayEventRouter.GameplayEventHandler? handler = null;

        handler = (in GameplayEventData payload) =>
        {
            router.Unsubscribe(eventTag, handler!);
            reg.Dispose();
            tcs.TrySetResult(payload);
        };

        router.Subscribe(eventTag, handler, exactMatch);

        if (ct.CanBeCanceled)
        {
            reg = ct.Register(() =>
            {
                router.Unsubscribe(eventTag, handler);
                tcs.TrySetCanceled(ct);
            });
        }

        return tcs.Task;
    }

    /// <summary>Awaits until <paramref name="tag"/> is present on the owner ASC (completes immediately if already owned).</summary>
    public static XTask WaitTagAdded(AbilitySpec spec, GameplayTag tag)
    {
        if (spec == null) throw new ArgumentNullException(nameof(spec));
        if (spec.Owner.Tags.HasTag(tag))
            return XTask.CompletedTask;

        CancellationToken ct = spec.CancelToken;
        if (ct.IsCancellationRequested)
            return XTask.FromCanceled(ct);

        var tcs = AutoResetXTaskCompletionSource.Create();
        GameplayTagCountContainer tags = spec.Owner.Tags;
        CancellationTokenRegistration reg = default;
        Action<GameplayTag, int>? handler = null;

        handler = (_, count) =>
        {
            if (count > 0)
            {
                tags.UnregisterTagEvent(tag, handler!);
                reg.Dispose();
                tcs.TrySetResult();
            }
        };

        tags.RegisterTagEvent(tag, GameplayTagEventType.NewOrRemoved, handler);

        if (ct.CanBeCanceled)
        {
            reg = ct.Register(() =>
            {
                tags.UnregisterTagEvent(tag, handler);
                tcs.TrySetCanceled(ct);
            });
        }

        return tcs.Task;
    }

    /// <summary>Awaits until <paramref name="tag"/> is removed from the owner ASC (completes immediately if absent).</summary>
    public static XTask WaitTagRemoved(AbilitySpec spec, GameplayTag tag)
    {
        if (spec == null) throw new ArgumentNullException(nameof(spec));
        if (!spec.Owner.Tags.HasTag(tag))
            return XTask.CompletedTask;

        CancellationToken ct = spec.CancelToken;
        if (ct.IsCancellationRequested)
            return XTask.FromCanceled(ct);

        var tcs = AutoResetXTaskCompletionSource.Create();
        GameplayTagCountContainer tags = spec.Owner.Tags;
        CancellationTokenRegistration reg = default;
        Action<GameplayTag, int>? handler = null;

        handler = (_, count) =>
        {
            if (count == 0)
            {
                tags.UnregisterTagEvent(tag, handler!);
                reg.Dispose();
                tcs.TrySetResult();
            }
        };

        tags.RegisterTagEvent(tag, GameplayTagEventType.NewOrRemoved, handler);

        if (ct.CanBeCanceled)
        {
            reg = ct.Register(() =>
            {
                tags.UnregisterTagEvent(tag, handler);
                tcs.TrySetCanceled(ct);
            });
        }

        return tcs.Task;
    }

    /// <summary>Awaits the next input press routed to <paramref name="spec"/>.</summary>
    public static XTask WaitInputPress(AbilitySpec spec)
    {
        if (spec == null) throw new ArgumentNullException(nameof(spec));
        CancellationToken ct = spec.CancelToken;
        if (ct.IsCancellationRequested)
            return XTask.FromCanceled(ct);

        var tcs = AutoResetXTaskCompletionSource.Create();
        CancellationTokenRegistration reg = default;
        Action<AbilitySpec>? handler = null;

        handler = _ =>
        {
            spec.OnInputPressedEvent -= handler;
            reg.Dispose();
            tcs.TrySetResult();
        };

        spec.OnInputPressedEvent += handler;

        if (ct.CanBeCanceled)
        {
            reg = ct.Register(() =>
            {
                spec.OnInputPressedEvent -= handler;
                tcs.TrySetCanceled(ct);
            });
        }

        return tcs.Task;
    }

    /// <summary>
    /// Awaits input release routed to <paramref name="spec"/> and returns elapsed hold duration
    /// in seconds (ideal for charged attacks and channeled skills).
    /// </summary>
    public static XTask<float> WaitInputRelease(AbilitySpec spec)
    {
        if (spec == null) throw new ArgumentNullException(nameof(spec));
        CancellationToken ct = spec.CancelToken;
        if (ct.IsCancellationRequested)
            return XTask.FromCanceled<float>(ct);

        float startTime = GasWorld.Current.Clock.CurrentTime;
        var tcs = AutoResetXTaskCompletionSource<float>.Create();
        CancellationTokenRegistration reg = default;
        Action<AbilitySpec>? handler = null;

        handler = _ =>
        {
            spec.OnInputReleasedEvent -= handler;
            reg.Dispose();
            float held = GasWorld.Current.Clock.CurrentTime - startTime;
            tcs.TrySetResult(held < 0f ? 0f : held);
        };

        spec.OnInputReleasedEvent += handler;

        if (ct.CanBeCanceled)
        {
            reg = ct.Register(() =>
            {
                spec.OnInputReleasedEvent -= handler;
                tcs.TrySetCanceled(ct);
            });
        }

        return tcs.Task;
    }

    /// <summary>Smoothly interpolates the owner GameObject's Transform towards <paramref name="targetPosition"/>.</summary>
    public static async XTask MoveTowards(
        AbilitySpec spec,
        Float3 targetPosition,
        float duration,
        XEngine.Runtime.AnimationCurve? easeCurve = null,
        FrameTiming timing = FrameTiming.Update)
    {
        if (spec == null) throw new ArgumentNullException(nameof(spec));
        GameObject? go = spec.Owner.OwnerGameObject;
        if (go is null || go.IsDisposed)
            return;

        Float3 startPos = go.Transform.Position;
        if (duration <= 0f)
        {
            go.Transform.Position = targetPosition;
            return;
        }

        float elapsed = 0f;
        CancellationToken ct = spec.CancelToken;
        while (elapsed < duration)
        {
            await XTask.NextFrame(timing, ct, cancelImmediately: true);
            if (go.IsDisposed)
                return;

            float dt = GasWorld.Current.Clock.DeltaTime;
            if (dt <= 0f) dt = Time.DeltaTime;
            elapsed += dt;
            float t = Math.Clamp(elapsed / duration, 0f, 1f);
            float factor = easeCurve != null ? easeCurve.Evaluate(t) : t;
            go.Transform.Position = startPos + ((targetPosition - startPos) * factor);
        }

        if (!go.IsDisposed)
            go.Transform.Position = targetPosition;
    }
}
