using System;

using XEngine.Editor.GUI;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Inspector;

/// <summary>Inspector for imported TrueType/OpenType fonts.</summary>
[CustomAssetEditor(typeof(FontAsset))]
public sealed class FontAssetEditor : AssetImporterEditor
{
    private const string DefaultSampleText = "Aa  The quick brown fox jumps over 123";
    private string _sampleText = DefaultSampleText;

    public override AssetInspectorCapabilities Capabilities => new(
        CanEdit: false,
        HasImporterSettings: true,
        SupportsSubAssets: false,
        SupportsMultiEdit: false,
        SupportsPreview: true,
        PreviewKind: AssetPreviewKind.Font,
        ThumbnailKind: AssetPreviewKind.Font);

    public override bool HasPreview(EngineObject? asset) => asset is FontAsset;

    public override float? PreviewBodyHeight(EngineObject asset) => asset is FontAsset ? 64f : null;

    public override void OnPreviewGUI(Paper paper, string id, EngineObject asset, float width, float height)
    {
        if (asset is not FontAsset fontAsset)
        {
            Origami.Label(paper, $"{id}_empty", "Font preview is unavailable.").Show();
            return;
        }

        try
        {
            var importedFont = fontAsset.FontFile;
            if (importedFont == null)
            {
                Origami.Label(paper, $"{id}_empty", "Font preview unavailable: the imported face has no glyph data.").Show();
                return;
            }

            string sample = string.IsNullOrEmpty(_sampleText) ? DefaultSampleText : _sampleText;
            paper.Box($"{id}_font_preview").Width(width).Height(height)
                .BackgroundColor(EditorTheme.Neutral600)
                .Text(sample, importedFont)
                .TextColor(EditorTheme.Ink300).FontSize(22f)
                .Alignment(TextAlignment.MiddleCenter).Clip().IsNotInteractable();
        }
        catch (Exception)
        {
            Origami.Label(paper, $"{id}_error", "Font preview unavailable: the imported face could not be rasterized.").Show();
        }
    }

    public override void OnGUI(Paper paper, string id, AssetEntry entry, EngineObject? asset)
    {
        id = $"{id}_{entry.Guid:N}";
        var font = EditorTheme.DefaultFont;
        if (font == null) return;

        var fontAsset = asset as FontAsset;
        Origami.Header(paper, $"{id}_header", $"{EditorIcons.Font}  Font").Show();
        if (fontAsset == null)
        {
            Origami.Label(paper, $"{id}_missing", "Font failed to load.").Show();
            return;
        }

        EditorGUI.SectionHeader(paper, $"{id}_summary", "Font");
        InfoRow(paper, $"{id}_family", "Family", fontAsset.FamilyName, font);
        InfoRow(paper, $"{id}_style", "Style", fontAsset.Style.ToString(), font);
        if (!string.IsNullOrEmpty(entry.Path))
            InfoRow(paper, $"{id}_path", "Source", entry.Path, font);
        EditorGUI.Row(paper, $"{id}_sample", "Preview Text", () =>
            Origami.TextField(paper, $"{id}_sample_v", _sampleText, v => _sampleText = v ?? "").Show());
        try
        {
            var importedFont = fontAsset.FontFile;
            if (importedFont != null)
            {
                string sample = string.IsNullOrEmpty(_sampleText) ? DefaultSampleText : _sampleText;
                paper.Box($"{id}_preview").Height(54).Margin(8, 8, 2, 6)
                    .Text(sample, importedFont)
                    .TextColor(EditorTheme.Ink300).FontSize(22).Alignment(TextAlignment.MiddleLeft);
            }
            else
            {
                Origami.Label(paper, $"{id}_preview", "Font preview unavailable: the imported face has no glyph data.").Show();
            }
        }
        catch (Exception)
        {
            Origami.Label(paper, $"{id}_preview", "Font preview unavailable: the imported face could not be rasterized.").Show();
        }
    }

    private static void InfoRow(Paper paper, string id, string label, string value, Scribe.FontFile font)
        => EditorGUI.Row(paper, id, label, () => paper.Box($"{id}_value").Height(EditorTheme.RowHeight)
            .Text(value, font).TextColor(EditorTheme.Ink400).FontSize(EditorTheme.FontSizeSmall)
            .Alignment(TextAlignment.MiddleLeft));
}
