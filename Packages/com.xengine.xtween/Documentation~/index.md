# XTween Documentation

`com.xengine.xtween` provides the `XEngine.XTween` runtime library for animating scene objects, materials, and arbitrary gameplay values without depending on any UI package.

## Core Types

- `XTween` — static entry point for `To`, `Sequence`, `DelayedCall`, `ManualUpdate`, `SetAutoUpdate`, and global/target/id queries and controls (`PauseAll`, `PlayAll`, `Kill`, `Complete`, etc.).
- `XTweenBase` — shared fluent configuration, callbacks, playback control, link management, and `XTask` awaiters.
- `XTweener<TValue>` — typed pooled tweener supporting `float`, `double`, `int`, `long`, `uint`, `Float2`, `Float3`, `Float4`, `Quaternion`, `Color`, and `string`.
- `XSequence` — timeline composition (`Append`, `Join`, `Insert`, `Prepend`, `AppendInterval`, `PrependInterval`, `AppendCallback`, `PrependCallback`, `InsertCallback`).
- `XEase` / `XEaseEvaluator` — 30+ standard easing curves plus custom easing delegates.
- `XLoopType`, `XUpdateType`, `XLinkBehaviour`, `XRotateMode`.

## Update Model

By default (`XTween.AutoUpdate == true`), `XTween` launches lightweight `XTaskVoid` frame pumps on demand when the first tween for a given `XUpdateType` (`Normal`, `Fixed`, `Late`) is added, and stops each pump when no active tweens remain for that phase.

For deterministic tests or custom loops, call `XTween.SetAutoUpdate(false)` and step manually with `XTween.ManualUpdate(deltaTime, unscaledDeltaTime, updateType)`.
