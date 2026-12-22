// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Echo;
using XEngine.Runtime.Resources;

namespace XEngine.Runtime.Audio;

/// <summary>
/// Commercial SFX cue asset (Wwise/FMOD event analog): bundles randomized clip variations,
/// pitch/volume jitter, anti-spam cooldown gating, and max concurrent voice limiting.
/// </summary>
[Serializable]
public sealed class AudioEventAsset : ScriptableObject
{
    public List<AssetRef<AudioClip>> Clips = new();
    public float VolumeMin = 0.85f;
    public float VolumeMax = 1.0f;
    public float PitchMin = 0.94f;
    public float PitchMax = 1.06f;
    /// <summary>Minimum seconds between consecutive triggers (prevents crowd SFX clipping).</summary>
    public float CooldownSeconds = 0.04f;
    /// <summary>Maximum concurrent one-shot voices allowed on the target AudioSource (0 = unlimited).</summary>
    public int MaxConcurrentVoices = 6;
    public string MixerGroup = AudioMixer.MasterGroupName;

    [NonSerialized] private float _lastTriggerTime = float.NegativeInfinity;
    [NonSerialized] private int _lastClipIndex = -1;

    public void ResetRuntimeState()
    {
        _lastTriggerTime = float.NegativeInfinity;
        _lastClipIndex = -1;
    }

    /// <summary>
    /// Evaluates cooldown, picks a non-repeating clip variation, and rolls randomized volume/pitch.
    /// </summary>
    public bool TryResolveTrigger(
        Random rng,
        float currentTime,
        int currentActiveVoices,
        out AudioClip? clip,
        out float volume,
        out float pitch)
    {
        clip = null;
        volume = 1f;
        pitch = 1f;

        if (Clips == null || Clips.Count == 0)
            return false;

        if (CooldownSeconds > 0f && (currentTime - _lastTriggerTime) < CooldownSeconds)
            return false;

        if (MaxConcurrentVoices > 0 && currentActiveVoices >= MaxConcurrentVoices)
            return false;

        int chosenIndex = 0;
        if (Clips.Count == 1)
        {
            chosenIndex = 0;
        }
        else
        {
            chosenIndex = rng.Next(Clips.Count);
            if (chosenIndex == _lastClipIndex)
                chosenIndex = (chosenIndex + 1 + rng.Next(Clips.Count - 1)) % Clips.Count;
        }

        clip = Clips[chosenIndex].Res;
        if (clip == null)
            return false;

        _lastClipIndex = chosenIndex;
        _lastTriggerTime = currentTime;

        float vMin = MathF.Min(VolumeMin, VolumeMax);
        float vMax = MathF.Max(VolumeMin, VolumeMax);
        float pMin = MathF.Min(PitchMin, PitchMax);
        float pMax = MathF.Max(PitchMin, PitchMax);

        volume = vMin + (float)rng.NextDouble() * (vMax - vMin);
        pitch = MathF.Max(0.05f, pMin + (float)rng.NextDouble() * (pMax - pMin));
        return true;
    }
}

/// <summary>
/// Component helper that triggers <see cref="AudioEventAsset"/> cues through a sibling
/// <see cref="AudioSource"/> using overlapping pooled one-shot voices.
/// </summary>
[AddComponentMenu("Audio/Audio Event Player")]
public sealed class AudioEventPlayer : MonoBehaviour
{
    public AssetRef<AudioEventAsset> DefaultEvent;
    private readonly Random _rng = new();
    private AudioSource? _source;

    public bool Play() => DefaultEvent.Res != null && Play(DefaultEvent.Res);

    public bool Play(AudioEventAsset? audioEvent)
    {
        if (audioEvent == null) return false;
        _source ??= GetComponent<AudioSource>() ?? GameObject?.AddComponent<AudioSource>();
        if (_source == null) return false;

        float now = (float)Time.TimeSinceStartup;
        if (!audioEvent.TryResolveTrigger(_rng, now, _source.ActiveOneShotCount, out AudioClip? clip, out float vol, out float pitch) || clip == null)
            return false;

        _source.PlayOneShot(clip, vol, pitch);
        return true;
    }
}
