using System;
using System.IO;
using System.Text;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Dots.VoxelWorld;

/// <summary>Dynamic Minecraft weather states with smooth atmospheric overcast &amp; precipitation transitions.</summary>
public enum VoxelWeatherKind : byte
{
    Clear = 0,
    Rain = 1,
    Thunderstorm = 2,
}

/// <summary>
/// Manages smooth Clear / Rain / Thunderstorm transitions, lightning flash impulses, and biome precipitation rules.
/// </summary>
public sealed class VoxelWeatherSystem
{
    public VoxelWeatherKind TargetWeather { get; private set; } = VoxelWeatherKind.Clear;
    public float RainStrength { get; private set; }        // 0 = Clear, 1 = Full Rain/Snow
    public float ThunderStrength { get; private set; }     // 0..1 storm darkness
    public float LightningFlash { get; private set; }      // 0..1 brief sky illumination spike
    public bool AutoWeatherCycle { get; set; }

    private float _cycleTimer = 180f;
    private float _lightningTimer = 7.5f;
    private uint _rng = 0x71E9A43Du;

    public void SetWeather(VoxelWeatherKind kind, bool immediate = false)
    {
        TargetWeather = kind;
        if (immediate)
        {
            RainStrength = kind == VoxelWeatherKind.Clear ? 0f : 1f;
            ThunderStrength = kind == VoxelWeatherKind.Thunderstorm ? 1f : 0f;
            LightningFlash = 0f;
        }
    }

    public VoxelWeatherKind CycleWeather(bool immediate = false)
    {
        VoxelWeatherKind next = TargetWeather switch
        {
            VoxelWeatherKind.Clear => VoxelWeatherKind.Rain,
            VoxelWeatherKind.Rain => VoxelWeatherKind.Thunderstorm,
            _ => VoxelWeatherKind.Clear,
        };
        SetWeather(next, immediate);
        return next;
    }

    public void TriggerLightningFlash() => LightningFlash = 1.0f;

    public bool Update(float dt)
    {
        bool thunderTriggered = false;
        if (AutoWeatherCycle)
        {
            _cycleTimer -= dt;
            if (_cycleTimer <= 0f)
            {
                _rng = _rng * 1664525u + 1013904223u;
                uint r = (_rng >> 16) & 7;
                TargetWeather = r < 5 ? VoxelWeatherKind.Clear : (r < 7 ? VoxelWeatherKind.Rain : VoxelWeatherKind.Thunderstorm);
                _cycleTimer = TargetWeather == VoxelWeatherKind.Clear ? 160f : 65f;
            }
        }

        float wantRain = TargetWeather == VoxelWeatherKind.Clear ? 0f : 1f;
        float wantThunder = TargetWeather == VoxelWeatherKind.Thunderstorm ? 1f : 0f;
        RainStrength += (wantRain - RainStrength) * Math.Clamp(dt * 1.4f, 0f, 1f);
        ThunderStrength += (wantThunder - ThunderStrength) * Math.Clamp(dt * 1.2f, 0f, 1f);

        if (LightningFlash > 0f)
            LightningFlash = MathF.Max(0f, LightningFlash - dt * 3.8f);

        if (TargetWeather == VoxelWeatherKind.Thunderstorm && ThunderStrength > 0.6f)
        {
            _lightningTimer -= dt;
            if (_lightningTimer <= 0f)
            {
                _rng = _rng * 1664525u + 1013904223u;
                _lightningTimer = 6.0f + ((_rng >> 8) & 255) / 255f * 10.0f;
                LightningFlash = 1.0f;
                thunderTriggered = true;
            }
        }
        return thunderTriggered;
    }

    public static bool IsSnowBiome(VoxelBiome biome)
        => biome is VoxelBiome.SnowTundra or VoxelBiome.IceSpikes or VoxelBiome.Alpine;

    public static bool IsDryBiome(VoxelBiome biome)
        => biome is VoxelBiome.Desert or VoxelBiome.RedMesa or VoxelBiome.SaltFlats or VoxelBiome.VolcanicCaldera or VoxelBiome.AshenWasteland;
}

public enum VoxelSfxKind : byte
{
    DigStone = 0,
    DigWood = 1,
    DigGrass = 2,
    PlaceBlock = 3,
    DoorToggle = 4,
    ItemPickup = 5,
    EatCrunch = 6,
    SwordSwing = 7,
    MobHurt = 8,
    PlayerHurt = 9,
    TntExplosion = 10,
    CraftSuccess = 11,
    ThunderClap = 12,
    Footstep = 13,
    Count = 14,
}

/// <summary>
/// 100% Clean-Room procedural PCM WAV synthesizer &amp; <see cref="AudioSource"/> one-shot player.
/// Generates authentic tactile voxel sound effects in memory (zero external copyrighted audio assets!).
/// Safe to construct &amp; call in headless test environments (silently no-ops when no audio backend is attached).
/// </summary>
public sealed class VoxelProceduralAudio : IDisposable
{
    private const int SampleRate = 22050;
    private readonly AudioClip?[] _clips = new AudioClip?[(int)VoxelSfxKind.Count];
    private AudioSource? _source;
    private bool _initialized;
    private bool _disposed;

    public void AttachToScene(Scene scene)
    {
        if (_initialized || _disposed) return;
        _initialized = true;
        try
        {
            var audioGo = new GameObject("DotsVoxelAudioEmitter");
            audioGo.AddComponent<AudioListener>();
            _source = audioGo.AddComponent<AudioSource>();
            _source.Spatial = false;
            _source.Volume = 0.55f;
            scene.Add(audioGo);

            for (int i = 0; i < (int)VoxelSfxKind.Count; i++)
            {
                byte[] wav = SynthesizeWav((VoxelSfxKind)i);
                _clips[i] = new AudioClip(wav);
            }
        }
        catch
        {
            // Headless / CI environments without an audio device stay cleanly silent.
            _source = null;
        }
    }

    public void Play(VoxelSfxKind kind, float volume = 0.7f, float pitch = 1.0f)
    {
        if (_disposed || _source is null) return;
        AudioClip? clip = _clips[(int)kind];
        if (clip is null) return;
        try
        {
            _source.PlayOneShot(clip, Math.Clamp(volume, 0f, 1f), Math.Clamp(pitch, 0.5f, 2.0f));
        }
        catch
        {
            // Ignore transient audio device errors in headless capture.
        }
    }

    public static VoxelSfxKind ResolveDigSfx(VoxelId block) => block switch
    {
        VoxelId.OakLog or VoxelId.BirchLog or VoxelId.OakPlanks or VoxelId.BirchPlanks or VoxelId.OakFence or VoxelId.OakStairs or VoxelId.OakDoorClosedNS or VoxelId.OakDoorOpenNS or VoxelId.CraftingTable or VoxelId.Chest => VoxelSfxKind.DigWood,
        VoxelId.Grass or VoxelId.Dirt or VoxelId.Sand or VoxelId.Snow or VoxelId.OakLeaves or VoxelId.BirchLeaves => VoxelSfxKind.DigGrass,
        _ => VoxelSfxKind.DigStone,
    };

    /// <summary>Synthesizes a valid 16-bit mono RIFF/WAVE PCM byte buffer for any voxel SFX kind.</summary>
    public static byte[] SynthesizeWav(VoxelSfxKind kind)
    {
        float duration = kind switch
        {
            VoxelSfxKind.TntExplosion => 0.72f,
            VoxelSfxKind.ThunderClap => 0.95f,
            VoxelSfxKind.CraftSuccess => 0.24f,
            VoxelSfxKind.ItemPickup => 0.14f,
            VoxelSfxKind.EatCrunch => 0.18f,
            VoxelSfxKind.DoorToggle => 0.16f,
            VoxelSfxKind.Footstep => 0.08f,
            _ => 0.12f,
        };

        int sampleCount = (int)(SampleRate * duration);
        short[] pcm = new short[sampleCount];
        uint rng = (uint)(0x9E3779B9u + (int)kind * 7919);

        float lp = 0f;
        for (int i = 0; i < sampleCount; i++)
        {
            float t = (float)i / SampleRate;
            float u = (float)i / sampleCount;
            rng = rng * 1664525u + 1013904223u;
            float noise = ((rng >> 16) / 32768f) - 1f;
            float env = MathF.Exp(-u * 6.5f);
            float sample = 0f;

            switch (kind)
            {
                case VoxelSfxKind.DigStone:
                    lp += (noise - lp) * 0.35f;
                    sample = (lp * 0.7f + MathF.Sin(t * 2f * MathF.PI * (240f - 110f * u)) * 0.45f) * MathF.Exp(-u * 9f);
                    break;
                case VoxelSfxKind.DigWood:
                    sample = (MathF.Sin(t * 2f * MathF.PI * (190f - 70f * u)) * 0.65f + noise * 0.25f) * MathF.Exp(-u * 10f);
                    break;
                case VoxelSfxKind.DigGrass:
                case VoxelSfxKind.Footstep:
                    lp += (noise - lp) * 0.22f;
                    sample = lp * MathF.Sin(u * MathF.PI) * 0.75f;
                    break;
                case VoxelSfxKind.PlaceBlock:
                    sample = (MathF.Sin(t * 2f * MathF.PI * (150f + 130f * (1f - u))) * 0.75f + noise * 0.18f) * MathF.Exp(-u * 12f);
                    break;
                case VoxelSfxKind.DoorToggle:
                    sample = (MathF.Sin(t * 2f * MathF.PI * (120f + 260f * u)) * 0.55f + noise * 0.15f) * MathF.Exp(-u * 8f);
                    break;
                case VoxelSfxKind.ItemPickup:
                    float freq = 580f + 640f * u;
                    sample = MathF.Sin(t * 2f * MathF.PI * freq) * MathF.Sin(u * MathF.PI) * 0.65f;
                    break;
                case VoxelSfxKind.EatCrunch:
                    float burst = MathF.Abs(MathF.Sin(u * MathF.PI * 3f));
                    sample = noise * burst * 0.65f;
                    break;
                case VoxelSfxKind.SwordSwing:
                    lp += (noise - lp) * (0.15f + 0.5f * (1f - u));
                    sample = lp * MathF.Sin(u * MathF.PI) * 0.85f;
                    break;
                case VoxelSfxKind.MobHurt:
                case VoxelSfxKind.PlayerHurt:
                    float fHurt = kind == VoxelSfxKind.PlayerHurt ? 140f : 220f;
                    sample = (MathF.Sin(t * 2f * MathF.PI * (fHurt - 70f * u)) * 0.7f + noise * 0.35f) * MathF.Exp(-u * 8f);
                    break;
                case VoxelSfxKind.TntExplosion:
                    lp += (noise - lp) * 0.09f;
                    sample = (lp * 1.4f + MathF.Sin(t * 2f * MathF.PI * (65f - 40f * u)) * 0.7f) * MathF.Exp(-u * 4.2f);
                    break;
                case VoxelSfxKind.CraftSuccess:
                    float chime = u < 0.5f ? 523.25f : 783.99f;
                    sample = MathF.Sin(t * 2f * MathF.PI * chime) * env * 0.6f;
                    break;
                case VoxelSfxKind.ThunderClap:
                    lp += (noise - lp) * 0.06f;
                    sample = lp * (0.7f + 0.3f * MathF.Sin(u * 24f)) * MathF.Exp(-u * 2.8f) * 1.4f;
                    break;
            }

            pcm[i] = (short)Math.Clamp(sample * 24000f, -32767f, 32767f);
        }

        using var ms = new MemoryStream(44 + sampleCount * 2);
        using var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);
        int dataBytes = sampleCount * 2;
        bw.Write(Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(36 + dataBytes);
        bw.Write(Encoding.ASCII.GetBytes("WAVE"));
        bw.Write(Encoding.ASCII.GetBytes("fmt "));
        bw.Write(16);               // PCM chunk size
        bw.Write((short)1);         // AudioFormat = PCM
        bw.Write((short)1);         // Channels = Mono
        bw.Write(SampleRate);       // SampleRate
        bw.Write(SampleRate * 2);   // ByteRate
        bw.Write((short)2);         // BlockAlign
        bw.Write((short)16);        // BitsPerSample
        bw.Write(Encoding.ASCII.GetBytes("data"));
        bw.Write(dataBytes);
        for (int i = 0; i < sampleCount; i++)
            bw.Write(pcm[i]);
        bw.Flush();
        return ms.ToArray();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        for (int i = 0; i < _clips.Length; i++)
        {
            _clips[i]?.Dispose();
            _clips[i] = null;
        }
    }
}
