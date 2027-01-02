using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;

using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Runtime.Audio.Native;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Importers;

/// <summary>
/// Imports audio files (.wav, .mp3, .ogg, .flac) into AudioClip assets with Unity-aligned
/// import settings (Force To Mono, Load Type, Sample Rate Override) and decoded metadata.
/// </summary>
[ImporterFor(".wav", ".mp3", ".ogg", ".flac")]
public class AudioImporter : AssetImporter
{
    public override int Version => 3;

    // ---- Strongly-typed importer properties for AssetPostprocessor & scripting ----

    public bool ForceToMono
    {
        get => ResolveForceToMono(MetaSettings);
        set => SetBoolSetting("forceToMono", value);
    }

    public bool StreamFromDisk
    {
        get => ResolveStreamFromDisk(MetaSettings);
        set => SetBoolSetting("streamFromDisk", value);
    }

    public bool OverrideSampleRate
    {
        get => ResolveOverrideSampleRate(MetaSettings);
        set => SetBoolSetting("overrideSampleRate", value);
    }

    public int SampleRate
    {
        get => ResolveSampleRate(MetaSettings);
        set => SetIntSetting("sampleRate", value);
    }

    internal static readonly int[] SupportedSampleRates = [8000, 11025, 22050, 44100, 48000];

    public override EchoObject? DefaultSettings()
    {
        var s = EchoObject.NewCompound();
        s["forceToMono"] = new EchoObject(false);
        s["streamFromDisk"] = new EchoObject(false);
        s["overrideSampleRate"] = new EchoObject(false);
        s["sampleRate"] = new EchoObject(44100);
        return s;
    }

    internal static bool ResolveForceToMono(EchoObject? settings)
        => settings != null && settings.TryGet("forceToMono", out EchoObject? v) && v.BoolValue;

    internal static bool ResolveStreamFromDisk(EchoObject? settings)
        => settings != null && settings.TryGet("streamFromDisk", out EchoObject? v) && v.BoolValue;

    internal static bool ResolveOverrideSampleRate(EchoObject? settings)
        => settings != null && settings.TryGet("overrideSampleRate", out EchoObject? v) && v.BoolValue;

    internal static int ResolveSampleRate(EchoObject? settings)
    {
        int sr = settings != null && settings.TryGet("sampleRate", out EchoObject? v) ? v.IntValue : 44100;
        return Array.IndexOf(SupportedSampleRates, sr) >= 0 ? sr : 44100;
    }

    public override bool Import(ImportContext ctx)
    {
        try
        {
            EchoObject? settings = ctx.Settings;
            bool forceToMono = ResolveForceToMono(settings);
            bool streamFromDisk = ResolveStreamFromDisk(settings);
            bool overrideSampleRate = ResolveOverrideSampleRate(settings);
            int targetSampleRate = overrideSampleRate ? ResolveSampleRate(settings) : 0;

            byte[] rawBytes = File.ReadAllBytes(ctx.AbsolutePath);
            byte[] storedBytes = rawBytes;
            int outSampleRate = 0;
            int outChannels = 0;
            double outLength = 0;

            if (AudioImportDecoder.TryDecode(rawBytes, forceToMono ? 1 : 0, targetSampleRate,
                    out AudioDecodedPcm pcm))
            {
                outSampleRate = pcm.SampleRate;
                outChannels = pcm.Channels;
                outLength = pcm.DurationSeconds;
                if ((forceToMono && pcm.Channels == 1) || (overrideSampleRate && pcm.SampleRate == targetSampleRate))
                {
                    // Persist transcoded PCM WAV so Force To Mono and Sample Rate Override take real runtime effect.
                    storedBytes = AudioImportDecoder.EncodePcm16Wav(pcm.Samples, pcm.Channels, pcm.SampleRate);
                }
            }

            AudioClip clip;
            if (streamFromDisk && !forceToMono && !overrideSampleRate)
            {
                clip = new AudioClip(ctx.AbsolutePath, streamFromDisk: true);
            }
            else
            {
                clip = new AudioClip(storedBytes);
            }
            clip.ClipName = Path.GetFileNameWithoutExtension(ctx.AbsolutePath);
            clip.SampleRate = outSampleRate;
            clip.Channels = outChannels;
            clip.LengthSeconds = outLength;
            clip.ForceToMono = forceToMono;
            ctx.SetMainAsset(clip);
        }
        catch (Exception ex)
        {
            Debug.LogError($"Failed to import audio: {ctx.AbsolutePath}\n{ex.Message}");
            return false;
        }
        return true;
    }
}

internal readonly record struct AudioDecodedPcm(int SampleRate, int Channels, double DurationSeconds, float[] Samples);

/// <summary>Decodes encoded audio (managed PCM WAV + native MiniAudioEx fallback for MP3/OGG/FLAC)
/// into normalized float samples for importer transcoding, metadata extraction, and Inspector waveforms.</summary>
internal static class AudioImportDecoder
{
    internal static bool TryDecode(byte[] encodedBytes, int desiredChannels, int desiredSampleRate,
        out AudioDecodedPcm result)
    {
        result = default;
        if (encodedBytes == null || encodedBytes.Length < 12) return false;

        // Fast, zero-native managed PCM/IEEE-float WAV path (also works in headless tests without native DLLs).
        if (TryDecodeManagedWav(encodedBytes, desiredChannels, desiredSampleRate, out result))
            return true;

        // Native MiniAudioEx decoder path for MP3 / OGG / FLAC / compressed WAV.
        return TryDecodeViaMiniAudio(encodedBytes, desiredChannels, desiredSampleRate, out result);
    }

    internal static bool TryDecodeManagedWav(byte[] bytes, int desiredChannels, int desiredSampleRate,
        out AudioDecodedPcm result)
    {
        result = default;
        if (bytes.Length < 12 || bytes[0] != (byte)'R' || bytes[1] != (byte)'I' || bytes[2] != (byte)'F' || bytes[3] != (byte)'F'
            || bytes[8] != (byte)'W' || bytes[9] != (byte)'A' || bytes[10] != (byte)'V' || bytes[11] != (byte)'E')
            return false;

        ushort format = 0, channels = 0, bits = 0, blockAlign = 0;
        uint sampleRate = 0, dataOffset = 0, dataLength = 0;
        int offset = 12;
        while (offset + 8 <= bytes.Length)
        {
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 4, 4));
            int payload = offset + 8;
            if (length > int.MaxValue || payload > bytes.Length || length > (uint)(bytes.Length - payload))
                break;
            if (bytes[offset] == (byte)'f' && bytes[offset + 1] == (byte)'m' && bytes[offset + 2] == (byte)'t' && bytes[offset + 3] == (byte)' '
                && length >= 16)
            {
                format = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(payload, 2));
                channels = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(payload + 2, 2));
                sampleRate = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(payload + 4, 4));
                blockAlign = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(payload + 12, 2));
                bits = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(payload + 14, 2));
            }
            else if (bytes[offset] == (byte)'d' && bytes[offset + 1] == (byte)'a' && bytes[offset + 2] == (byte)'t' && bytes[offset + 3] == (byte)'a')
            {
                dataOffset = (uint)payload;
                dataLength = length;
            }
            long next = (long)payload + length + (length & 1);
            if (next > int.MaxValue) break;
            offset = (int)next;
        }

        if (format is not (1 or 3) || channels is 0 or > 8 || sampleRate == 0 || blockAlign == 0
            || bits is not (8 or 16 or 24 or 32) || dataLength == 0
            || dataOffset > bytes.Length || dataLength > bytes.Length - dataOffset)
            return false;

        int bytesPerSample = bits / 8;
        if (blockAlign < channels * bytesPerSample) return false;

        int frames = (int)(dataLength / blockAlign);
        if (frames <= 0) return false;

        int srcChannels = channels;
        int srcRate = (int)sampleRate;
        int outChannels = desiredChannels == 1 ? 1 : srcChannels;
        int outRate = desiredSampleRate > 0 ? desiredSampleRate : srcRate;

        float[] interleaved = new float[frames * outChannels];
        for (int f = 0; f < frames; f++)
        {
            int row = (int)dataOffset + f * blockAlign;
            if (outChannels == 1 && srcChannels > 1)
            {
                float sum = 0f;
                for (int c = 0; c < srcChannels; c++)
                    sum += ReadWavSample(bytes, row + c * bytesPerSample, bits, format == 3);
                interleaved[f] = sum / srcChannels;
            }
            else
            {
                for (int c = 0; c < outChannels; c++)
                    interleaved[f * outChannels + c] = ReadWavSample(bytes, row + c * bytesPerSample, bits, format == 3);
            }
        }

        if (outRate != srcRate)
        {
            interleaved = ResampleLinear(interleaved, frames, outChannels, srcRate, outRate);
            frames = interleaved.Length / outChannels;
        }

        result = new AudioDecodedPcm(outRate, outChannels, frames / (double)outRate, interleaved);
        return true;
    }

    private static bool TryDecodeViaMiniAudio(byte[] bytes, int desiredChannels, int desiredSampleRate,
        out AudioDecodedPcm result)
    {
        result = default;
        IntPtr srcPtr = IntPtr.Zero;
        IntPtr decodedPtr = IntPtr.Zero;
        try
        {
            srcPtr = Marshal.AllocHGlobal(bytes.Length);
            Marshal.Copy(bytes, 0, srcPtr, bytes.Length);
            decodedPtr = MiniAudioExNative.ma_ex_decode_memory(
                srcPtr, (ulong)bytes.Length,
                out ulong sampleCount, out uint channels, out uint sampleRate,
                (uint)Math.Max(0, desiredChannels), (uint)Math.Max(0, desiredSampleRate));
            if (decodedPtr == IntPtr.Zero || channels == 0 || sampleRate == 0 || sampleCount == 0 || sampleCount > int.MaxValue)
                return false;

            int count = (int)sampleCount;
            float[] samples = new float[count];
            Marshal.Copy(decodedPtr, samples, 0, count);
            double duration = (count / (double)channels) / sampleRate;
            result = new AudioDecodedPcm((int)sampleRate, (int)channels, duration, samples);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (decodedPtr != IntPtr.Zero)
                try { MiniAudioExNative.ma_ex_free(decodedPtr); } catch { }
            if (srcPtr != IntPtr.Zero)
                Marshal.FreeHGlobal(srcPtr);
        }
    }

    internal static byte[] EncodePcm16Wav(float[] samples, int channels, int sampleRate)
    {
        int dataBytes = samples.Length * 2;
        byte[] wav = new byte[44 + dataBytes];
        wav[0] = (byte)'R'; wav[1] = (byte)'I'; wav[2] = (byte)'F'; wav[3] = (byte)'F';
        BinaryPrimitives.WriteUInt32LittleEndian(wav.AsSpan(4, 4), (uint)(36 + dataBytes));
        wav[8] = (byte)'W'; wav[9] = (byte)'A'; wav[10] = (byte)'V'; wav[11] = (byte)'E';
        wav[12] = (byte)'f'; wav[13] = (byte)'m'; wav[14] = (byte)'t'; wav[15] = (byte)' ';
        BinaryPrimitives.WriteUInt32LittleEndian(wav.AsSpan(16, 4), 16u);
        BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(20, 2), 1); // PCM
        BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(22, 2), (ushort)channels);
        BinaryPrimitives.WriteUInt32LittleEndian(wav.AsSpan(24, 4), (uint)sampleRate);
        BinaryPrimitives.WriteUInt32LittleEndian(wav.AsSpan(28, 4), (uint)(sampleRate * channels * 2));
        BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(32, 2), (ushort)(channels * 2));
        BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(34, 2), 16);
        wav[36] = (byte)'d'; wav[37] = (byte)'a'; wav[38] = (byte)'t'; wav[39] = (byte)'a';
        BinaryPrimitives.WriteUInt32LittleEndian(wav.AsSpan(40, 4), (uint)dataBytes);

        for (int i = 0; i < samples.Length; i++)
        {
            short s16 = (short)Math.Clamp((int)MathF.Round(samples[i] * 32767f), short.MinValue, short.MaxValue);
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(44 + i * 2, 2), s16);
        }
        return wav;
    }

    internal static string BuildWaveformString(float[] samples, int channels, int peakCount = 96)
    {
        if (samples.Length == 0 || channels <= 0) return string.Empty;
        int frames = samples.Length / channels;
        if (frames <= 0) return string.Empty;

        const string levels = " ▁▂▃▄▅▆▇█";
        var chars = new char[peakCount];
        for (int bucket = 0; bucket < peakCount; bucket++)
        {
            int first = bucket * frames / peakCount;
            int last = Math.Max(first + 1, (bucket + 1) * frames / peakCount);
            float peak = 0f;
            for (int f = first; f < last && f < frames; f++)
            {
                int row = f * channels;
                for (int c = 0; c < channels; c++)
                    peak = Math.Max(peak, Math.Abs(samples[row + c]));
            }
            chars[bucket] = levels[Math.Clamp((int)MathF.Round(peak * (levels.Length - 1)), 0, levels.Length - 1)];
        }
        return new string(chars);
    }

    private static float[] ResampleLinear(float[] src, int srcFrames, int channels, int srcRate, int dstRate)
    {
        int dstFrames = Math.Max(1, (int)Math.Round(srcFrames * (double)dstRate / srcRate));
        float[] dst = new float[dstFrames * channels];
        double ratio = srcFrames > 1 && dstFrames > 1 ? (srcFrames - 1.0) / (dstFrames - 1.0) : 0.0;
        for (int f = 0; f < dstFrames; f++)
        {
            double pos = f * ratio;
            int i0 = Math.Clamp((int)pos, 0, srcFrames - 1);
            int i1 = Math.Min(i0 + 1, srcFrames - 1);
            float t = (float)(pos - i0);
            for (int c = 0; c < channels; c++)
            {
                float a = src[i0 * channels + c];
                float b = src[i1 * channels + c];
                dst[f * channels + c] = a + (b - a) * t;
            }
        }
        return dst;
    }

    private static float ReadWavSample(byte[] bytes, int offset, int bits, bool floating)
    {
        if (floating && bits == 32)
            return Math.Clamp(BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset, 4))), -1f, 1f);
        return bits switch
        {
            8 => (bytes[offset] - 128) / 128f,
            16 => BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(offset, 2)) / 32768f,
            24 => ((bytes[offset] | (bytes[offset + 1] << 8) | (bytes[offset + 2] << 16)) << 8) / 2147483648f,
            32 => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset, 4)) / 2147483648f,
            _ => 0f,
        };
    }
}
