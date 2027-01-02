// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Editor.GUI;
using XEngine.Editor.Importers;
using XEngine.Editor.Inspector;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;

namespace XEngine.Editor.TwoD.Aseprite;

[CustomAssetEditor(typeof(AsepriteAsset))]
public sealed class AsepriteAssetEditor : AssetImporterEditor
{
    private AsepriteImporter? _source;
    private string? _fingerprint;
    private bool _clips;

    private static bool Chinese => EditorSettings.Instance.Locale.StartsWith("zh", StringComparison.OrdinalIgnoreCase);

    public override AssetInspectorCapabilities Capabilities => new(
        CanEdit: true, HasImporterSettings: true, SupportsSubAssets: true,
        SupportsMultiEdit: false, SupportsPreview: false,
        PreviewKind: AssetPreviewKind.None, ThumbnailKind: AssetPreviewKind.Texture2D);

    public override void OnGUI(Paper paper, string id, AssetEntry entry, EngineObject? asset)
    {
        if (asset is not AsepriteAsset document) return;
        id = $"{id}_{entry.Guid:N}";
        bool zh = Chinese;
        Origami.Header(paper, $"{id}_title", "Aseprite").Show();
        Origami.Label(paper, $"{id}_summary", zh
            ? $"{document.Width} × {document.Height}   {document.FrameCount} 帧   {document.AnimationClips.Count} 个动画片段"
            : $"{document.Width} × {document.Height}   {document.FrameCount} frames   {document.AnimationClips.Count} clips").Show();

        if (_source?.AssetGuid != entry.Guid || _fingerprint != entry.MetaFingerprint ||
            _source.RelativeAssetPath != entry.Path)
        {
            _source = AssetImporter.GetAtPath(entry.Path) as AsepriteImporter;
            if (_source == null) return;
            _fingerprint = entry.MetaFingerprint;
            Revert();
        }
        if (Application.IsPlaying || Origami.IsReadOnly) return;

        bool dirty = _clips != _source.ImportAnimation;
        if (_source.CanEditSettings)
        {
            EditorGUI.SettingsToggle(paper, $"{id}_clips", zh ? "生成动画片段" : "Animation Clips", _clips, v => _clips = v,
                zh ? "每个标签生成一个动画片段。没有标签时将全部帧生成为一个片段。"
                   : "Generate a clip for every tag, or one clip for all frames if there are no tags.");

            using (paper.Row($"{id}_actions").Height(UnitValue.Auto).RowBetween(4).Enter())
            {
                Origami.Button(paper, $"{id}_revert", zh ? "还原" : "Revert", Revert).Disabled(!dirty).Show();
                Origami.Button(paper, $"{id}_apply", zh ? "应用" : "Apply", () => Apply(entry)).Disabled(!dirty).Show();
            }
        }

        if (document.AnimationClips.Count > 0)
        {
            Origami.Label(paper, $"{id}_hint", "Window → 2D → Sprite Animation").Show();
            Origami.Label(paper, $"{id}_edit", zh ? "安装 2D Animation 后，在窗口中点“添加所选”。"
                : "With 2D Animation installed, click Add Selection.").Show();
        }
    }

    private void Revert()
    {
        if (_source == null) return;
        _clips = _source.ImportAnimation;
    }

    private void Apply(AssetEntry entry)
    {
        // Read the current metadata again to retain unrelated changes such as extraction remaps.
        if (AssetImporter.GetAtPath(entry.Path) is not AsepriteImporter current ||
            current.AssetGuid != entry.Guid || !current.CanEditSettings) return;
        current.ImportAnimation = _clips;
        current.SaveAndReimport();
        _source = null;
    }
}
