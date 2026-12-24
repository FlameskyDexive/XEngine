# Video Playback

The video runtime lives in
[API Reference · XEngine.Runtime.Video](xref:XEngine.Runtime.Video): decoding is carried
by the FFmpeg native library (LGPL dynamic linking; version and ABI registered in
`THIRD_PARTY_NOTICES.md`), and the
[VideoPlayer](xref:XEngine.Runtime.Video.VideoPlayer) component wraps it into a
frame-loop-friendly playback surface.

## VideoClip Assets

`.mp4` / `.mov` / `.m4v` / `.webm` / `.mkv` source files import as
[VideoClip](xref:XEngine.Runtime.Video.VideoClip) assets (recording the source extension,
content hash, and container info); payloads are stored by GUID and packaged with
AssetBundles. Container and codec capability depends on the FFmpeg build shipped with the
player (H.264/H.265/VP9/AV1, etc.); stream info is probed and reported at import time.

## The VideoPlayer Component

The `VideoPlayer` component attached to a GameObject (the editor provides a custom
Inspector with preview) covers common playback needs:

- **Source**: `Source` selects a `VideoClip` asset (`Clip`) or a network address (`Url`);
  `PlayOnAwake`, `IsLooping`, `PlaybackSpeed`, `Volume`, `Mute` control behavior.
- **Render modes** (`VideoRenderMode`):
  - `TextureOnly`—frames upload to an engine-created `Texture2D`, readable via the
    `Texture` property (display directly in a UIRawImage; see [XGUI](ui-xgui.md));
  - `RenderTexture`—writes to `TargetRenderTexture` (consumed by post-processing chains or
    camera overlays);
  - `MaterialOverride`—writes to a specified property of the target `MeshRenderer`'s
    material (`MaterialPropertyName`, e.g. `_MainTex`), suited to in-world TV screens and
    billboards.
- **Audio output** (`VideoAudioOutputMode`): `None` (muted, no audio clock) or
  `AudioSource` (PCM routed to a specified or auto-created `TargetAudioSource`, reusing
  the audio system's 3D spatialization and mixer groups; see [Audio System](audio.md)).
- **State queries**: `State` / `IsPlaying` / `IsPreparing` / `IsReady`, `Time` / `Length`
  (seconds).
- **Events**: `StateChanged` (state machine transitions), `PlaybackFailed` (error code +
  description), `Ended` (played to the end naturally).

## Async API

Prepare and seek are asynchronous and return [XTask](../scripting/xtask.md), composable
with game logic:

```csharp
await player.PrepareAsync(cts.Token);   // open the stream, probe stream info, allocate decoders
player.Play();
await player.SeekAsync(12.5, cts.Token);
```

## Frame Pipeline

Control APIs (`PrepareAsync` / `Play` / `Pause` / `Stop` / `SeekAsync`) are all called on
the main thread; the decode worker thread (a thread-pool fiber) exclusively owns the
decoder and produces pooled `VideoFrame`s (zero-copy reuse); the main thread uploads per
the render mode in `Update`. Audio PCM is fed to the target `AudioSource` through a ring
buffer (`VideoPcmRing`). Decoders are abstracted behind `IVideoDecoder` and are
replaceable; `FFmpegAudioFilter` supports volume/format filtering on the decode side.

## Error Handling

Failures are reported via the `PlaybackFailed` event as an error code enum
(`VideoErrorCode`) plus a description (missing file, unsupported codec, device loss,
etc.), without throwing exceptions that break the game loop; `VideoException` is reserved
for immediate errors from synchronous APIs. Handling pattern:

```csharp
player.PlaybackFailed += (code, message) => {
    // fall back: swap in a placeholder image / retry the stream / notify the user
};
```

## Platform Notes

The FFmpeg native library ships with the player per RID (Windows, Linux, macOS,
HarmonyOS; each RID's license text accompanies the library). On device loss/recovery,
GPU-uploaded frame textures are rebuilt automatically, reflected in playback state via
`StateChanged`.
