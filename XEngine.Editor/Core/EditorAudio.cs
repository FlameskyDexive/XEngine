using System;

using XEngine.Editor.Projects.Settings;
using XEngine.Runtime;
using XEngine.Runtime.Audio;
using XEngine.Runtime.Audio.Native;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Core;

/// <summary>
/// Reconciles the two editor-side audio switches — the Scene view's speaker toggle (edit mode) and the
/// Game view's mute button (play mode) — into the single global master volume, so neither toggle can
/// silently undo the other.
/// </summary>
internal static class EditorAudio
{
    /// <summary>Scene view speaker toggle: whether scene audio is audible while not playing.</summary>
    public static bool SceneViewAudible { get; set; } = true;

    /// <summary>Game view mute button: silences everything while playing.</summary>
    public static bool GameViewMuted { get; set; }

    // The Inspector owns one exclusive preview source. Keeping this here, instead of creating an
    // AudioSource GameObject for every repaint, makes selection changes and editor shutdown cheap and
    // keeps the native source lifetime explicit. AudioSource.OnEnable cannot be used for an unscened
    // preview object, so the source is driven directly through the same miniaudio bridge as AudioSource.
    private static IntPtr _previewSource;
    private static AudioClip? _previewClip;
    private static bool _previewLoop;
    private static float _previewVolume = 1f;

    /// <summary>Whether Inspector preview playback loops continuously.</summary>
    public static bool PreviewLoop
    {
        get => _previewLoop;
        set
        {
            _previewLoop = value;
            if (_previewSource != IntPtr.Zero)
                try { MiniAudioExNative.ma_ex_audio_source_set_loop(_previewSource, value ? 1u : 0u); } catch { }
        }
    }

    /// <summary>Inspector preview playback volume (0–1).</summary>
    public static float PreviewVolume
    {
        get => _previewVolume;
        set
        {
            float clamped = Math.Clamp(float.IsFinite(value) ? value : 1f, 0f, 1f);
            _previewVolume = clamped;
            if (_previewSource != IntPtr.Zero)
                try { MiniAudioExNative.ma_ex_audio_source_set_volume(_previewSource, clamped); } catch { }
        }
    }

    /// <summary>Whether the native miniaudio bridge can service an Inspector clip preview.</summary>
    public static bool PreviewAvailable
        => AudioContext.IsInitialized
            && AudioContext.Backend is MiniAudioBackend
            && AudioContext.NativeContext != IntPtr.Zero;

    /// <summary>The clip currently owned by the Inspector preview source, if any.</summary>
    public static AudioClip? PreviewClip => _previewClip;

    /// <summary>Whether the native preview source is currently playing.</summary>
    public static bool PreviewPlaying
    {
        get
        {
            if (_previewSource == IntPtr.Zero) return false;
            try { return MiniAudioExNative.ma_ex_audio_source_get_is_playing(_previewSource) != 0; }
            catch (Exception) { return false; }
        }
    }

    /// <summary>Starts an exclusive Inspector preview, returning a stable empty-state message on
    /// headless, browser, or otherwise unavailable audio backends.</summary>
    public static bool TryPlayPreview(AudioClip clip, out string message)
    {
        message = string.Empty;
        if (clip == null)
        {
            message = "Audio clip is unavailable.";
            return false;
        }

        if (!PreviewAvailable)
        {
            message = "Audio preview is unavailable because the native audio backend is not initialized.";
            return false;
        }

        StopPreview();
        IntPtr source = IntPtr.Zero;
        try
        {
            source = MiniAudioExNative.ma_ex_audio_source_init(AudioContext.NativeContext);
            if (source == IntPtr.Zero)
            {
                message = "Audio preview source could not be created.";
                return false;
            }

            MiniAudioExNative.ma_ex_audio_source_set_loop(source, _previewLoop ? 1u : 0u);
            MiniAudioExNative.ma_ex_audio_source_set_volume(source, _previewVolume);

            ma_result result;
            if (clip.Handle != IntPtr.Zero && clip.DataSize > 0)
                result = MiniAudioExNative.ma_ex_audio_source_play_from_memory(source, clip.Handle, clip.DataSize);
            else if (!string.IsNullOrWhiteSpace(clip.FilePath))
                result = MiniAudioExNative.ma_ex_audio_source_play_from_file(source, clip.FilePath,
                    clip.StreamFromDisk ? 1u : 0u);
            else
            {
                message = "Audio clip has no decoded data or source file.";
                MiniAudioExNative.ma_ex_audio_source_uninit(source);
                return false;
            }

            if (result != ma_result.success)
            {
                message = $"Audio preview could not start ({result}).";
                MiniAudioExNative.ma_ex_audio_source_uninit(source);
                return false;
            }

            _previewSource = source;
            _previewClip = clip;
            message = "Playing";
            return true;
        }
        catch (Exception ex)
        {
            if (source != IntPtr.Zero)
            {
                try { MiniAudioExNative.ma_ex_audio_source_uninit(source); }
                catch (Exception) { }
            }
            message = $"Audio preview unavailable: {ex.Message}";
            return false;
        }
    }

    /// <summary>Stops and releases the exclusive Inspector preview source.</summary>
    public static void StopPreview()
    {
        IntPtr source = _previewSource;
        _previewSource = IntPtr.Zero;
        _previewClip = null;
        if (source == IntPtr.Zero) return;

        try { MiniAudioExNative.ma_ex_audio_source_stop(source); }
        catch (Exception) { }
        try { MiniAudioExNative.ma_ex_audio_source_uninit(source); }
        catch (Exception) { }
    }

    [OnAssemblyUnload]
    internal static void ClearPreviewForReload() => StopPreview();

    public static void Apply()
    {
        if (!AudioContext.IsInitialized) return;

        bool audible = Application.IsPlaying ? !GameViewMuted : SceneViewAudible;
        float volume = 1f;
        try { volume = EditorRegistries.GetSettings<AudioSettings>().GlobalVolume; }
        catch { /* settings not loaded yet — fall back to full volume */ }

        AudioContext.MasterVolume = audible ? volume : 0f;
    }
}
