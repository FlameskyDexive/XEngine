using XEngine.Editor.Inspector;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime.Audio;
using XEngine.Editor.Theming;

using XEngine.Editor.GUI;
namespace XEngine.Editor.Projects.Settings;

[ProjectSettings("Audio", EditorIcons.VolumeHigh, order: 25)]
public class AudioSettings : ProjectSettingsBase
{
    public float GlobalVolume = 1.0f;

    public override void Apply()
    {
        AudioContext.MasterVolume = GlobalVolume;
    }

    public override void ResetToDefaults()
    {
        GlobalVolume = 1.0f;
    }

    public override void OnGUI(Paper paper, float width)
    {
        Origami.Header(paper, "audio_hdr", $"{EditorIcons.VolumeHigh}  {XEngine.Rosetta.Loc.Get("settings.audio.title")}").Underline().Show();

        EditorGUI.SettingsSliderField(paper, "audio_vol", XEngine.Rosetta.Loc.Get("settings.audio.global_volume"), GlobalVolume, 0f, 1f,
            v => { GlobalVolume = v; Apply(); });
    }
}
