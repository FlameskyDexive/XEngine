using XEngine.Editor.AnimationEditor;
using XEngine.Editor.GUI;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Runtime.Audio;

namespace XEngine.Editor.Inspector;

/// <summary>Inspector for AudioMixer assets, including group gains and named snapshots.</summary>
[CustomAssetEditor(typeof(AudioMixer))]
public sealed class AudioMixerAssetEditor : AssetImporterEditor
{
    private System.Guid _currentGuid;
    private bool _dirty;

    public override AssetInspectorCapabilities Capabilities => new(
        CanEdit: true,
        HasImporterSettings: false,
        SupportsSubAssets: false,
        SupportsMultiEdit: false,
        SupportsPreview: false,
        PreviewKind: AssetPreviewKind.None,
        ThumbnailKind: AssetPreviewKind.None);

    public override void OnGUI(Paper paper, string id, AssetEntry entry, EngineObject? asset)
    {
        if (_currentGuid != entry.Guid)
        {
            _currentGuid = entry.Guid;
            _dirty = false;
        }

        id = $"{id}_{entry.Guid:N}";
        var mixer = asset as AudioMixer;
        Origami.Header(paper, $"{id}_h", $"{EditorIcons.VolumeHigh}  Audio Mixer").Show();
        Origami.Label(paper, $"{id}_path", $"Path: {entry.Path}").Show();
        if (mixer == null)
        {
            Origami.Label(paper, $"{id}_none", "AudioMixer failed to load.").Show();
            return;
        }

        mixer.EnsureGroupIds();
        Origami.Header(paper, $"{id}_groups_h", $"Groups ({mixer.Groups.Count})").Show();
        for (int i = 0; i < mixer.Groups.Count; i++)
        {
            var group = mixer.Groups[i];
            string row = $"{id}_g_{i}";
            EditorGUI.Row(paper, $"{row}_name", "Name", () =>
                Origami.TextField(paper, $"{row}_name_v", group.Name, v => { group.Name = v ?? ""; _dirty = true; }).Show());
            EditorGUI.Row(paper, $"{row}_parent", "Parent", () =>
                Origami.TextField(paper, $"{row}_parent_v", group.Parent, v => { group.Parent = v ?? ""; _dirty = true; }).Show());
            EditorGUI.Row(paper, $"{row}_volume", "Volume (dB)", () =>
                Origami.NumericField(paper, $"{row}_volume_v", group.VolumeDB, v => { group.VolumeDB = AudioMixerMath.ClampDB(v); _dirty = true; }).Show());
            EditorGUI.Row(paper, $"{row}_mute", "Mute", () =>
                Origami.Checkbox(paper, $"{row}_mute_v", group.Mute, v => { group.Mute = v; _dirty = true; }).Show());
            EditorGUI.Row(paper, $"{row}_solo", "Solo", () =>
                Origami.Checkbox(paper, $"{row}_solo_v", group.Solo, v => { group.Solo = v; _dirty = true; }).Show());
        }

        Origami.Button(paper, $"{id}_add_group", "Add Group", () =>
        {
            mixer.AddGroup($"Group {mixer.Groups.Count}");
            _dirty = true;
        }).Show();

        Origami.Header(paper, $"{id}_snapshots_h", $"Snapshots ({mixer.Snapshots.Count})").Show();
        for (int i = 0; i < mixer.Snapshots.Count; i++)
        {
            int index = i;
            var snapshot = mixer.Snapshots[i];
            EditorGUI.Row(paper, $"{id}_s_{i}", "Name", () =>
                Origami.TextField(paper, $"{id}_s_{i}_v", snapshot.Name, v => { snapshot.Name = v ?? ""; _dirty = true; }).Show());
            Origami.Button(paper, $"{id}_s_{i}_remove", "Remove", () => { mixer.Snapshots.RemoveAt(index); _dirty = true; }).Show();
        }
        Origami.Button(paper, $"{id}_add_snapshot", "Add Snapshot", () =>
        {
            mixer.Snapshots.Add(new AudioMixerSnapshotData { Name = $"Snapshot {mixer.Snapshots.Count}" });
            _dirty = true;
        }).Show();

        if (!_dirty) return;
        Origami.Separator(paper, $"{id}_save_sep").Show();
        Origami.Button(paper, $"{id}_save", $"{EditorIcons.FloppyDisk}  Save Asset", () =>
        {
            if (AnimationAssetEditorUtil.Save(mixer, entry)) _dirty = false;
        }).Show();
    }
}
