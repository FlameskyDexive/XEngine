# Changelog

All notable changes to `com.xengine.xtween` will be documented in this file.

## [0.1.0] - 2027-01-01

### Added
- Clean-room MIT-licensed tween engine (`XEngine.XTween`) with zero dependency on any UI package.
- 30+ easing functions (`XEase`) plus custom easing delegate support (`Func<float, float>`).
- Generic pooled `XTweener<TValue>` for `float`, `double`, `int`, `long`, `uint`, `Float2`, `Float3`, `Float4`, `Quaternion`, `Color`, and `string`.
- Composable `XSequence` timeline supporting `Append`, `Join`, `Insert`, `Prepend`, intervals, callbacks, nested sequences, delays, loops (`Restart`, `Yoyo`, `Incremental`), reverse/rewind, and `Goto`.
- Playback controls and callbacks (`Play`, `Pause`, `TogglePause`, `Restart`, `Rewind`, `SmoothRewind`, `Complete`, `Kill`, `Flip`, `Goto`, `OnStart`, `OnPlay`, `OnPause`, `OnUpdate`, `OnStepComplete`, `OnRewind`, `OnComplete`, `OnKill`).
- Automatic `XTask`-driven update loops (`Normal` / `Fixed` / `Late`, scaled or unscaled time) plus deterministic `XTween.ManualUpdate` for headless testing.
- `XTask` awaiters (`AwaitForCompletion`, `AwaitForKill`, `AwaitForRewind`, `AwaitForStepComplete`).
- Shortcuts for `Transform` / `GameObject` (`XMove`, `XLocalMove`, `XRotate`, `XLocalRotate`, `XScale`, `XLookAt`, `XPunch*`, `XShake*`), `Material` (`XColor`, `XFade`, `XFloat`, `XInt`, `XVector2/3/4`, `XTiling`, `XOffset`), and built-in runtime components (`Camera`, `Light`, `AudioSource`, `CanvasGroup`, `RectTransform`).
- Automatic `SetLink` disposal safety so destroyed `GameObject` or `Material` targets stop receiving writes and cancel cleanly without invoking `OnComplete`.
