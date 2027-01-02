# XTween (`com.xengine.xtween`)

Lightweight, MIT-licensed, zero-UI-dependency tweening engine for XEngine (`XEngine.XTween`).

## Features

- **No UI framework required**: works directly with `Transform`, `GameObject`, `Material`, `Camera`, `Light`, `AudioSource`, `CanvasGroup`, `RectTransform`, and arbitrary getters/setters.
- **Rich easing & composition**: 30+ `XEase` curves, custom easing delegates, delays, `Restart` / `Yoyo` / `Incremental` loops, `XSequence` (`Append`, `Join`, `Insert`, `Prepend`, intervals, callbacks, nesting).
- **Lifecycle safety**: `SetLink(gameObject)` (auto-applied by `Transform`, `GameObject`, `Component`, and `Material` shortcuts) stops writes and kills the tween on disposal without firing `OnComplete`.
- **Full playback control**: `Play`, `Pause`, `TogglePause`, `Restart`, `Rewind`, `SmoothRewind`, `Complete`, `Kill`, `Flip`, `Goto`.
- **XTask-native**: auto-pumped via `XEngine.Async.XTask` on `Update`, `FixedUpdate`, and `LateUpdate`, with `AwaitForCompletion` / `AwaitForKill` / `AwaitForRewind` / `AwaitForStepComplete`.
- **Deterministic manual ticking**: `XTween.SetAutoUpdate(false)` + `XTween.ManualUpdate(deltaTime)` for unit tests and custom simulation loops.

## Quick Example

```csharp
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;
using XEngine.XTween;

// Move and tint in parallel, then scale up on arrival
XSequence seq = XTween.Sequence()
    .Append(gameObject.Transform.XMove(new Float3(0f, 3f, 0f), 1.0f).SetEase(XEase.OutCubic))
    .Join(material.XColor("_Color", new Color(1f, 0.3f, 0.2f, 1f), 1.0f))
    .Append(gameObject.Transform.XScale(new Float3(1.5f, 1.5f, 1.5f), 0.35f).SetEase(XEase.OutBack))
    .SetLink(gameObject)
    .OnComplete(() => Debug.Log("Sequence complete!"));
```
