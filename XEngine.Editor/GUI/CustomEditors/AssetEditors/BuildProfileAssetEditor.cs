using XEngine.Editor.AnimationEditor;
using XEngine.Editor.Build.Profiles;
using XEngine.Editor.GUI;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;

namespace XEngine.Editor.Inspector;

/// <summary>Inspector for per-platform Build Profile assets.</summary>
[CustomAssetEditor(typeof(BuildProfile))]
public sealed class BuildProfileAssetEditor : AssetImporterEditor
{
    private System.Guid _currentGuid;
    private bool _dirty;

    public override AssetInspectorCapabilities Capabilities => new(
        CanEdit: true, HasImporterSettings: false, SupportsSubAssets: false,
        SupportsMultiEdit: false, SupportsPreview: false,
        PreviewKind: AssetPreviewKind.None, ThumbnailKind: AssetPreviewKind.None);

    public override void OnGUI(Paper paper, string id, AssetEntry entry, EngineObject? asset)
    {
        if (_currentGuid != entry.Guid) { _currentGuid = entry.Guid; _dirty = false; }
        id = $"{id}_{entry.Guid:N}";
        Origami.Header(paper, $"{id}_h", $"{EditorIcons.Hammer}  Build Profile").Show();
        Origami.Label(paper, $"{id}_path", $"Path: {entry.Path}").Show();
        if (asset is not BuildProfile profile)
        {
            Origami.Label(paper, $"{id}_none", "Build Profile failed to load.").Show();
            return;
        }

        PropertyGridUtils.Draw(paper, $"{id}_properties", profile, _ => _dirty = true);
        if (!_dirty) return;
        Origami.Separator(paper, $"{id}_save_sep").Show();
        Origami.Button(paper, $"{id}_save", $"{EditorIcons.FloppyDisk}  Save Asset", () =>
        {
            if (AnimationAssetEditorUtil.Save(profile, entry)) _dirty = false;
        }).Show();
    }
}
