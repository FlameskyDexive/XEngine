// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Runtime.Audio;

namespace XEngine.Runtime.Platforms.Browser;

/// <summary>
/// Process-wide web audio. Browser uses Web Audio; WeChat/Douyin use InnerAudio pending buffers
/// that the JS adapter drains (no miniaudio, no runtime-wasm fetch).
/// </summary>
public static class BrowserAudioRuntime
{
    private static readonly object Gate = new();
    private static string? s_pendingInnerCommand;
    private static float? s_pendingVolume;
    private static int s_maxAudioChannels = 10;
    private static bool s_obeyMuteSwitch = true;
    private static bool s_ensured;

    public static int MaxAudioChannels => s_maxAudioChannels;

    public static bool ObeyMuteSwitch => s_obeyMuteSwitch;

    public static WebAudioBackend Web { get; } = new();

    public static InnerAudioBackend Inner { get; } = new(
        play: src =>
        {
            string cmd = "play|" + src;
            s_pendingInnerCommand = cmd;
            MiniGameHostBridge.DispatchCommand("audio", cmd);
            return true;
        },
        pause: () =>
        {
            s_pendingInnerCommand = "pause";
            MiniGameHostBridge.DispatchCommand("audio", "pause");
            return true;
        },
        stop: () =>
        {
            s_pendingInnerCommand = "stop";
            MiniGameHostBridge.DispatchCommand("audio", "stop");
            return true;
        },
        setVolume: value =>
        {
            s_pendingVolume = value;
            MiniGameHostBridge.DispatchCommand(
                "audio",
                "volume|" + Math.Clamp(value, 0f, 1f).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
        });

    public static BrowserAudioHandler Handler { get; } = new(AudioContext.SetPlaybackActive);

    public static void Ensure(string kind = "webaudio")
    {
        lock (Gate)
        {
            if (!s_ensured)
            {
                IAudioBackend backend = IsInner(kind) ? Inner : Web;
                AudioContext.Configure(backend);
                if (!AudioContext.IsInitialized)
                    AudioContext.Initialize(44100, 2, 2048);
                s_ensured = true;
            }

            Handler.SetBackendReady(true);
            Handler.Resume();
        }
    }

    public static bool PlayInner(string src, bool loop, float volume)
    {
        if (string.IsNullOrWhiteSpace(src))
            return false;
        SetInnerVolume(volume);
        SetInnerLoop(loop);
        if (AudioContext.Backend is InnerAudioBackend inner && inner.IsInitialized)
            return inner.Play(src);
        string cmd = "play|" + src;
        s_pendingInnerCommand = cmd;
        return MiniGameHostBridge.DispatchCommand("audio", cmd);
    }

    public static bool PlayInnerOneShot(string src, float volume)
    {
        if (string.IsNullOrWhiteSpace(src))
            return false;
        SetInnerVolume(volume);
        string cmd = "oneshot|" + src;
        s_pendingInnerCommand = cmd;
        return MiniGameHostBridge.DispatchCommand("audio", cmd);
    }

    public static bool StopInner()
    {
        if (AudioContext.Backend is InnerAudioBackend inner && inner.IsInitialized)
            return inner.Stop();
        s_pendingInnerCommand = "stop";
        return MiniGameHostBridge.DispatchCommand("audio", "stop");
    }

    public static void SetInnerVolume(float volume)
    {
        float clamped = Math.Clamp(volume, 0f, 1f);
        s_pendingVolume = clamped;
        MiniGameHostBridge.DispatchCommand(
            "audio",
            "volume|" + clamped.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
    }

    public static void SetInnerLoop(bool loop)
    {
        MiniGameHostBridge.DispatchCommand("audio", loop ? "loop|1" : "loop|0");
    }

    /// <summary>Configures the mini-game SFX voice pool cap (with LRU voice stealing when saturated).</summary>
    public static void SetMaxAudioChannels(int maxChannels)
    {
        int clamped = Math.Clamp(maxChannels, 1, 32);
        s_maxAudioChannels = clamped;
        MiniGameHostBridge.DispatchCommand(
            "audio",
            "maxChannels|" + clamped.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>Configures whether mini-game audio honors the device hardware mute switch (iOS).</summary>
    public static void SetObeyMuteSwitch(bool obey)
    {
        s_obeyMuteSwitch = obey;
        MiniGameHostBridge.DispatchCommand("audio", obey ? "obeyMuteSwitch|1" : "obeyMuteSwitch|0");
    }

    public static void Pump(uint frameCount)
    {
        if (AudioContext.Backend is WebAudioBackend web)
            web.Pump(frameCount);
    }

    public static string? TakePendingInnerAudio()
    {
        string? command = s_pendingInnerCommand;
        s_pendingInnerCommand = null;
        return command;
    }

    public static float TakePendingMasterVolume(float fallback)
    {
        if (s_pendingVolume is not float volume)
            return fallback;
        s_pendingVolume = null;
        return volume;
    }

    public static void ResetForTests()
    {
        lock (Gate)
        {
            Handler.Suspend();
            Handler.SetBackendReady(false);
            s_pendingInnerCommand = null;
            s_pendingVolume = null;
            s_maxAudioChannels = 10;
            s_obeyMuteSwitch = true;
            s_ensured = false;
            AudioContext.ResetBackendForTests();
        }
    }

    private static bool IsInner(string kind) =>
        kind.Equals("inner", StringComparison.OrdinalIgnoreCase)
        || kind.Equals("inneraudio", StringComparison.OrdinalIgnoreCase);
}
