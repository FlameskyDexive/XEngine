using System;
using System.IO;
using System.Runtime.InteropServices;

using XEngine.Echo;
using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.Importers;
using XEngine.Editor.Projects;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Inspector;

/// <summary>
/// Inspector for imported audio clips aligned with Unity 7's <c>AudioImporterInspector</c>:
/// Force To Mono, Load Type, Sample Rate Override, Imported Data facts, Revert / Apply footer,
/// and universal preview bar with Play/Pause, Stop, Loop, Volume, and orange peak waveform.
/// </summary>
[CustomAssetEditor(typeof(AudioClip))]
public sealed class AudioClipAssetEditor : AssetImporterEditor
{
    private static readonly string[] LoadTypeNames = ["Decompress On Load (Memory)", "Streaming"];
    private static readonly string[] SampleRateNames = ["8000 Hz", "11025 Hz", "22050 Hz", "44100 Hz", "48000 Hz"];
    private static readonly System.Drawing.Color WaveformOrange = System.Drawing.Color.FromArgb(255, 255, 168, 60);

    private EchoObject? _settings;
    private Guid _settingsGuid;
    private Project? _settingsProject;
    private string? _loadedMetaHash;
    private string? _conflictMessage;
    private bool _dirty;

    private ulong _waveformHash;
    private ulong _waveformSize;
    private AudioWaveformInfo? _waveform;
    private string? _waveformError;

    public override AssetInspectorCapabilities Capabilities => new(
        CanEdit: true,
        HasImporterSettings: true,
        SupportsSubAssets: false,
        SupportsMultiEdit: false,
        SupportsPreview: true,
        PreviewKind: AssetPreviewKind.AudioWaveform,
        ThumbnailKind: AssetPreviewKind.AudioWaveform);

    public override bool HasPreview(EngineObject? asset) => asset is AudioClip;

    public override float? PreviewBodyHeight(EngineObject asset) => asset is AudioClip ? 96f : null;

    public override void OnPreviewGUI(Paper paper, string id, EngineObject asset, float width, float height)
    {
        if (asset is not AudioClip clip)
        {
            Origami.Label(paper, $"{id}_empty", "Audio preview is unavailable.").Show();
            return;
        }

        AudioWaveformInfo? waveform = GetWaveform(clip);
        bool playing = ReferenceEquals(EditorAudio.PreviewClip, clip) && EditorAudio.PreviewPlaying;
        using (paper.Column($"{id}_audio_preview").Width(width).Height(height)
            .Padding(6, 6, 4, 4).ColBetween(4).Enter())
        {
            using (paper.Row($"{id}_audio_preview_row").Width(UnitValue.Stretch()).Height(22)
                .RowBetween(4).Enter())
            {
                Origami.Button(paper, $"{id}_play", playing ? $"{EditorIcons.Pause}  Pause" : $"{EditorIcons.Play}  Play",
                    () =>
                    {
                        if (playing) EditorAudio.StopPreview();
                        else EditorAudio.TryPlayPreview(clip, out _);
                    }).Width(64).Height(20).Show();
                Origami.Button(paper, $"{id}_stop", EditorIcons.Stop,
                    EditorAudio.StopPreview).Width(24).Height(20).Tooltip("Stop preview").Show();

                bool loop = EditorAudio.PreviewLoop;
                var loopBtn = Origami.Button(paper, $"{id}_loop", "Loop",
                    () => EditorAudio.PreviewLoop = !EditorAudio.PreviewLoop)
                    .Width(42).Height(20).Tooltip("Loop audio preview");
                if (loop) loopBtn.Primary(); else loopBtn.Ghost();
                loopBtn.Show();

                if (width >= 250f)
                {
                    using (paper.Box($"{id}_vol_host").Width(MathF.Min(72f, MathF.Max(44f, width - 190f)))
                        .Height(20).Padding(4, 2, 0, 0).Tooltip("Preview volume").Enter())
                    {
                        Origami.Slider(paper, $"{id}_vol", EditorAudio.PreviewVolume,
                            v => EditorAudio.PreviewVolume = v, 0f, 1f)
                            .ShowValue(false).ShowTooltip(false)
                            .Width(UnitValue.Stretch()).Height(20).Show();
                    }
                }
            }

            paper.Box($"{id}_audio_waveform").Width(UnitValue.Stretch()).Height(UnitValue.StretchOne)
                .BackgroundColor(EditorTheme.Neutral600)
                .Text(waveform is { } preview ? preview.Waveform : string.Empty, EditorTheme.FontMono ?? EditorTheme.DefaultFont!)
                .TextColor(WaveformOrange).FontSize(16f).Alignment(TextAlignment.MiddleCenter)
                .Clip().IsNotInteractable();

            string summary = FormatPreviewSummary(clip, waveform, _waveformError);
            paper.Box($"{id}_audio_preview_info").Width(UnitValue.Stretch()).Height(16)
                .Text(summary, EditorTheme.DefaultFont!)
                .TextColor(EditorTheme.Ink300).FontSize(EditorTheme.FontSizeSmall)
                .Alignment(TextAlignment.MiddleCenter).TextTruncate().IsNotInteractable();
        }
    }

    public override void OnGUI(Paper paper, string id, AssetEntry entry, EngineObject? asset)
    {
        id = $"{id}_{entry.Guid:N}";
        var font = EditorTheme.DefaultFont;
        if (font == null) return;

        var clip = asset as AudioClip;
        if (clip == null)
        {
            Origami.Label(paper, $"{id}_missing", "Audio clip failed to load.").Show();
            return;
        }

        string? metaPath = Project.Current != null && Project.Current.TryGetEditableAssetPath(entry.Path, out string source)
            ? MetaFile.GetMetaPath(source) : null;
        bool hasMeta = !string.IsNullOrEmpty(metaPath) && File.Exists(metaPath);
        if (hasMeta)
            LoadSettings(entry, metaPath!);

        if (_settings != null)
        {
            EchoObject settings = _settings;
            bool forceMono = AudioImporter.ResolveForceToMono(settings);
            bool streamFromDisk = AudioImporter.ResolveStreamFromDisk(settings);
            bool overrideRate = AudioImporter.ResolveOverrideSampleRate(settings);
            int sampleRate = AudioImporter.ResolveSampleRate(settings);

            EditorGUI.SettingsToggle(paper, $"{id}_force_mono", "Force To Mono", forceMono,
                v => { settings["forceToMono"] = new EchoObject(v); _dirty = true; },
                "Downmix multi-channel audio to a single mono channel on import.", separator: false);

            EditorGUI.Row(paper, $"{id}_load_type", "Load Type", () => Popup(
                paper, $"{id}_load_type_v", LoadTypeNames, streamFromDisk ? 1 : 0,
                v => { settings["streamFromDisk"] = new EchoObject(v == 1); _dirty = true; }),
                "Choose whether audio stays in memory or streams from disk.");

            EditorGUI.SettingsToggle(paper, $"{id}_override_sr", "Override Sample Rate", overrideRate,
                v => { settings["overrideSampleRate"] = new EchoObject(v); _dirty = true; },
                "Resample the imported clip to a fixed sample rate.", separator: false);

            if (overrideRate)
            {
                using (paper.Column($"{id}_sr_indent").Height(UnitValue.Auto).Margin(15f, 0, 0, 0).Enter())
                {
                    int rateIdx = Array.IndexOf(AudioImporter.SupportedSampleRates, sampleRate);
                    EditorGUI.Row(paper, $"{id}_sample_rate_opt", "Sample Rate", () => Popup(
                        paper, $"{id}_sample_rate_opt_v", SampleRateNames, rateIdx >= 0 ? rateIdx : 3,
                        v => { settings["sampleRate"] = new EchoObject(AudioImporter.SupportedSampleRates[v]); _dirty = true; }));
                }
            }
        }

        EditorGUI.SectionHeader(paper, $"{id}_summary", "Imported Data");
        InfoRow(paper, $"{id}_name", "Name", string.IsNullOrEmpty(clip.ClipName) ? entry.Path : clip.ClipName, font);
        InfoRow(paper, $"{id}_bytes", "Encoded Size", FormatBytes(clip.DataSize), font);
        InfoRow(paper, $"{id}_stream", "Load Mode", clip.StreamFromDisk ? "Stream from disk" : "Memory", font);

        AudioWaveformInfo? waveform = GetWaveform(clip);
        int sr = clip.SampleRate > 0 ? clip.SampleRate : waveform?.SampleRate ?? 0;
        int ch = clip.Channels > 0 ? clip.Channels : waveform?.Channels ?? 0;
        double dur = clip.LengthSeconds > 0 ? clip.LengthSeconds : waveform?.DurationSeconds ?? 0;
        if (sr > 0) InfoRow(paper, $"{id}_sample_rate", "Sample Rate", $"{sr:N0} Hz", font);
        if (ch > 0) InfoRow(paper, $"{id}_channels", "Channels", ch == 1 ? "Mono" : ch == 2 ? "Stereo" : $"{ch} channels", font);
        if (dur > 0) InfoRow(paper, $"{id}_duration", "Duration", FormatDuration(dur), font);

        if (hasMeta && _settings != null)
        {
            TextureAssetEditor.DrawConflictBanner(paper, id, _conflictMessage, () =>
            {
                _settings = null;
                _dirty = false;
                _conflictMessage = null;
            });

            ImporterFooter.Draw(paper, id, _dirty && !Origami.IsReadOnly,
                () =>
                {
                    _settings = null;
                    _dirty = false;
                    _conflictMessage = null;
                },
                () =>
                {
                    if (!TextureAssetEditor.VerifyMetaUnchanged(metaPath!, _loadedMetaHash, out string? conflict))
                    {
                        _conflictMessage = conflict;
                        return;
                    }
                    var meta = MetaFile.Read(metaPath!);
                    meta.Settings = _settings;
                    MetaFile.Write(metaPath!, meta);
                    _settings = null;
                    _dirty = false;
                    _conflictMessage = null;
                    EditorAssetBackend.Instance?.Reimport(entry.Guid);
                });
        }

        if (EditorAudio.PreviewClip != null && !ReferenceEquals(EditorAudio.PreviewClip, clip))
            EditorAudio.StopPreview();
    }

    private void LoadSettings(AssetEntry entry, string metaPath)
    {
        if (_settings != null && _settingsGuid == entry.Guid && ReferenceEquals(_settingsProject, Project.Current))
            return;
        _loadedMetaHash = TextureAssetEditor.ComputeFileHash(metaPath);
        _conflictMessage = null;
        var meta = MetaFile.Read(metaPath);
        _settings = meta.Settings ?? EchoObject.NewCompound();
        var defaults = new AudioImporter().DefaultSettings();
        if (defaults != null)
            foreach (var kvp in defaults.Tags)
                if (!_settings.TryGet(kvp.Key, out _))
                    _settings[kvp.Key] = kvp.Value.Clone();
        _dirty = false;
        _settingsGuid = entry.Guid;
        _settingsProject = Project.Current;
    }

    private static void Popup(Paper paper, string id, string[] names, int index, Action<int> set)
    {
        var options = new int[names.Length];
        for (int i = 0; i < options.Length; i++) options[i] = i;
        Origami.Dropdown<int>(paper, id, index < 0 ? 0 : index, set, options)
            .Display(i => names[i])
            .PopupListStyle(EditorTheme.UnityInspectorPopupList)
            .Show();
    }

    private static void InfoRow(Paper paper, string id, string label, string value, Scribe.FontFile font)
        => EditorGUI.Row(paper, id, label, () => paper.Box($"{id}_value").Height(EditorTheme.RowHeight)
            .Text(value, font).TextColor(EditorTheme.Ink400).FontSize(EditorTheme.FontSizeSmall)
            .Alignment(TextAlignment.MiddleLeft));

    private static string FormatBytes(ulong bytes)
        => bytes < 1024 ? $"{bytes} B" : bytes < 1024 * 1024 ? $"{bytes / 1024d:0.##} KB" : $"{bytes / (1024d * 1024d):0.##} MB";

    internal static string FormatDuration(double seconds)
    {
        if (seconds <= 0 || !double.IsFinite(seconds)) return "00:00.000";
        var ts = TimeSpan.FromSeconds(seconds);
        return $"{(int)ts.TotalMinutes:00}:{ts.Seconds:00}.{ts.Milliseconds:000}";
    }

    internal static string FormatPreviewSummary(AudioClip clip, AudioWaveformInfo? waveform, string? error)
    {
        int sr = clip.SampleRate > 0 ? clip.SampleRate : waveform?.SampleRate ?? 0;
        int ch = clip.Channels > 0 ? clip.Channels : waveform?.Channels ?? 0;
        double dur = clip.LengthSeconds > 0 ? clip.LengthSeconds : waveform?.DurationSeconds ?? 0;
        if (sr > 0 && ch > 0)
        {
            string chName = ch == 1 ? "Mono" : ch == 2 ? "Stereo" : $"{ch} ch";
            return $"{sr:N0} Hz, {chName}, {FormatDuration(dur)}";
        }
        return error ?? "Waveform unavailable";
    }

    private AudioWaveformInfo? GetWaveform(AudioClip clip)
    {
        ulong hash = clip.Hash;
        ulong size = clip.DataSize;
        if (_waveformHash == hash && _waveformSize == size && (_waveform != null || _waveformError != null))
            return _waveform;

        _waveformHash = hash;
        _waveformSize = size;
        _waveform = null;
        _waveformError = null;
        if (!TryReadWaveform(clip, out AudioWaveformInfo info, out string error))
        {
            _waveformError = error;
            return null;
        }

        _waveform = info;
        return info;
    }

    /// <summary>Decodes metadata and a compact peak waveform for WAV/MP3/OGG/FLAC clips using
    /// <see cref="AudioImportDecoder"/> (managed WAV + native MiniAudioEx fallback).</summary>
    internal static bool TryReadWaveform(AudioClip clip, out AudioWaveformInfo info, out string error)
    {
        info = default;
        error = "Waveform preview requires a valid PCM WAV or supported decoded audio stream.";
        if (clip == null) return false;

        byte[]? bytes = null;
        if (clip.Handle != IntPtr.Zero && clip.DataSize > 0)
        {
            if (clip.DataSize > int.MaxValue)
            {
                error = "Waveform preview is unavailable for clips larger than 2 GB.";
                return false;
            }
            bytes = new byte[(int)clip.DataSize];
            Marshal.Copy(clip.Handle, bytes, 0, bytes.Length);
        }
        else if (!string.IsNullOrWhiteSpace(clip.FilePath) && File.Exists(clip.FilePath))
        {
            bytes = File.ReadAllBytes(clip.FilePath);
        }

        if (bytes == null || bytes.Length < 12) return false;
        if (!AudioImportDecoder.TryDecode(bytes, desiredChannels: 0, desiredSampleRate: 0, out AudioDecodedPcm pcm))
        {
            error = "Audio clip could not be decoded for waveform preview.";
            return false;
        }

        string waveform = AudioImportDecoder.BuildWaveformString(pcm.Samples, pcm.Channels);
        info = new AudioWaveformInfo(pcm.SampleRate, pcm.Channels, 16, pcm.DurationSeconds, waveform);
        error = string.Empty;
        return true;
    }
}

internal readonly record struct AudioWaveformInfo(int SampleRate, int Channels, int BitsPerSample,
    double DurationSeconds, string Waveform);
