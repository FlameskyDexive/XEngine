using XEngine.Editor.AnimationEditor;
using XEngine.Editor.GUI;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Inspector;

/// <summary>Inspector for Sprite Atlas packing settings and baked output facts.</summary>
[CustomAssetEditor(typeof(SpriteAtlas))]
public sealed class SpriteAtlasAssetEditor : AssetImporterEditor
{
    private System.Guid _currentGuid;
    private bool _dirty;

    public override AssetInspectorCapabilities Capabilities => new(
        CanEdit: true,
        HasImporterSettings: false,
        SupportsSubAssets: true,
        SupportsMultiEdit: false,
        SupportsPreview: false,
        PreviewKind: AssetPreviewKind.None,
        ThumbnailKind: AssetPreviewKind.Sprite);

    public override void OnGUI(Paper paper, string id, AssetEntry entry, EngineObject? asset)
    {
        if (_currentGuid != entry.Guid)
        {
            _currentGuid = entry.Guid;
            _dirty = false;
        }

        id = $"{id}_{entry.Guid:N}";
        var atlas = asset as SpriteAtlas;
        Origami.Header(paper, $"{id}_h", $"{EditorIcons.Images}  Sprite Atlas").Show();
        Origami.Label(paper, $"{id}_path", $"Path: {entry.Path}").Show();
        if (atlas == null)
        {
            Origami.Label(paper, $"{id}_none", "SpriteAtlas failed to load.").Show();
            return;
        }

        Origami.Header(paper, $"{id}_settings_h", "Packing Settings").Show();
        EditorGUI.Row(paper, $"{id}_padding", "Padding", () =>
            Origami.NumericField(paper, $"{id}_padding_v", atlas.Padding, v => { atlas.Padding = System.Math.Max(0, (int)v); _dirty = true; }).Show());
        EditorGUI.Row(paper, $"{id}_extrude", "Extrude", () =>
            Origami.NumericField(paper, $"{id}_extrude_v", atlas.Extrude, v => { atlas.Extrude = System.Math.Max(0, (int)v); _dirty = true; }).Show());
        EditorGUI.Row(paper, $"{id}_max", "Max Size", () =>
            Origami.NumericField(paper, $"{id}_max_v", atlas.MaxSize, v => { atlas.MaxSize = System.Math.Max(1, (int)v); _dirty = true; }).Show());
        EditorGUI.Row(paper, $"{id}_trim", "Trim", () =>
            Origami.Checkbox(paper, $"{id}_trim_v", atlas.Trim, v => { atlas.Trim = v; _dirty = true; }).Show());

        Origami.Header(paper, $"{id}_output_h", "Packed Data").Show();
        EditorGUI.Row(paper, $"{id}_size", "Size", () =>
            Origami.Label(paper, $"{id}_size_v", $"{atlas.PackedWidth} × {atlas.PackedHeight}").Show());
        Origami.Label(paper, $"{id}_hint", "Reimport or bake the source sprites to rebuild the atlas output.").Show();

        if (!_dirty) return;
        Origami.Separator(paper, $"{id}_save_sep").Show();
        Origami.Button(paper, $"{id}_save", $"{EditorIcons.FloppyDisk}  Save Asset", () =>
        {
            if (AnimationAssetEditorUtil.Save(atlas, entry)) _dirty = false;
        }).Show();
    }
}
