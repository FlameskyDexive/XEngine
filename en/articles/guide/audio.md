# Audio System

The audio runtime lives in
[API Reference · XEngine.Runtime.Audio](xref:XEngine.Runtime.Audio) and consists of three
parts: device abstraction (`AudioContext` + backends), the component layer
([AudioSource](xref:XEngine.Runtime.AudioSource) /
[AudioListener](xref:XEngine.Runtime.AudioListener)), and the mixing/effect chain
(`AudioMixer` + `IAudioEffect`).

## Devices and Backends

[AudioContext](xref:XEngine.Runtime.Audio.AudioContext) is the global entry point:
`Initialize` specifies the sample rate, channel count, and buffer frame count (typically
44100/48000 Hz, stereo, 2048 frames). Actual output is carried by a replaceable
`IAudioBackend`:

- **Desktop and mobile** use the miniaudio backend by default (a native audio library,
  registered in the third-party notices).
- **Web (WASM)** uses the Web Audio backend; hosts without native audio capability (such
  as mini-game containers) can inject an InnerAudio adapter (the host provides
  play/pause/stop/volume callbacks) with no native P/Invoke at all.
- Backend capabilities (sample rate, channels, feature bits) are queried via
  `AudioBackendCapabilities`; after an output device change (headphones plugged or
  unplugged), the native mixing buses are rebuilt automatically for the new device.

Multiple `AudioClip`s of the same data share one native allocation (managed by reference
counting); retired buffers are released after a grace period on the main thread, preventing
the audio thread from touching freed memory.

## AudioSource and AudioListener

`AudioSource` attaches to a GameObject; core properties:

- Basics: `Clip`, `PlayOnStart`, `Loop`, `Volume`, `Pitch`, `Pan` (with `PanMode`).
- Spatialization: with `Spatial` enabled, distance attenuation relative to the listener
  (`MinDistance` / `MaxDistance`, `AttenuationModel`: inverse / linear / exponential);
  `DopplerFactor` provides Doppler shift.
- Playback control: `Play` / `Stop`, `PlayOneShot(clip, volumeScale, pitchScale)` (with a
  built-in one-shot pool capped at 16 concurrent instances), `PlayProcedural`
  (procedurally generated PCM).
- Events: `End` (finished playing), `Process` (per-block processing, can rewrite output
  frames), `Read` (reading decoded frames)—all work with audio-thread semantics.

`AudioListener` defines the listener position and orientation; keep one active listener in
the scene.

## Mixer and Snapshots

[AudioMixer](xref:XEngine.Runtime.Audio.AudioMixer) describes the mixing topology as a
resource asset:

- Grouped buses: `Master` is the root; `AddGroup(name, parent)` creates child buses. Each
  group's gain applies in real time to the `AudioSource`s attached to that group
  (`EffectiveVolume = Volume × group gain`).
- Snapshots: a named combination of bus volumes; `ApplySnapshot(name)` smoothly switches
  scene ambience (e.g. ducking the high-frequency buses when going underwater).
  `ActiveSnapshot` records the current state.
- The bus graph (`AudioMixerBusGraph`) is lazily rebuilt in the native layer; combined
  with the automation component (`AudioMixerAutomation`) it enables progressive mixing
  (music switching with combat state).

## Effects

Implement `IAudioEffect` and attach with `AudioSource.AddEffect(effect)`, chained per bus:

- `ReverbEffect`: reverb (parameterized spaces).
- `DelayEffect`: delay/echo (`DelayLine`).
- `FilterEffect`: filters (low-pass/high-pass, etc.).
- `DistortionEffect`: distortion.
- `PhaserEffect`: phaser.

Effect parameters are serializable (`AudioEffectSerialization`); `Envelope` provides
envelope control—well suited to one-shots that need dynamic shaping, such as footsteps and
gunshots.

## Audio Event Assets

[AudioEventAsset](xref:XEngine.Runtime.Audio.AudioEventAsset) packages "one game event"
into a tunable asset: a candidate `AudioClip` list + random volume/pitch ranges
(`VolumeMin/Max`, `PitchMin/Max`) + trigger cooldown (`CooldownSeconds`, preventing crowd
sound pile-ups) + concurrency cap (`MaxConcurrentVoices`) + target mixer group. Triggering
is done by `AudioEventPlayer`; logic code only "plays the event" without picking specific
clips—the same event varies automatically across different surfaces.

## Platform Differences at a Glance

| Platform | Backend | Notes |
|---|---|---|
| Windows / Linux / macOS | miniaudio | WASAPI/ALSA/CoreAudio abstracted by miniaudio |
| Android / iOS / HarmonyOS | miniaudio | Soft keyboard and audio focus coordinated by the player layer |
| Web (WASM) | Web Audio or InnerAudio | No native P/Invoke; note that browser autoplay policies require a user-gesture unlock |

When debugging, first confirm the `AudioContext` initialization logs and device info, then
troubleshoot bus gains and effect chain order; mixing topology changes only affect sources
attached to the corresponding group.
