// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Editor.GUI;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;
using XEngine.Vector.Spatial;

namespace XEngine.Editor.Inspector;

/// <summary>
/// Inspector for a <see cref="Sprite"/> sub-asset: a preview of its sub-rect in the source texture, its
/// read-only stats, and a button to edit the texture's sprites in the Sprite Editor. Sprites aren't edited
/// here - they're configured on their source texture (Sprite Mode + Sprite Editor).
/// </summary>
[CustomAssetEditor(typeof(Sprite))]
public class SpriteAssetEditor : AssetImporterEditor
{
    public override AssetInspectorCapabilities Capabilities => new(
        CanEdit: false,
        HasImporterSettings: false,
        SupportsSubAssets: false,
        SupportsMultiEdit: false,
        SupportsPreview: true,
        PreviewKind: AssetPreviewKind.Sprite,
        ThumbnailKind: AssetPreviewKind.Sprite);

    public override void OnGUI(Paper paper, string id, AssetEntry entry, EngineObject? asset)
    {
        if (asset is Sprite sprite)
            DrawInspector(paper, id, sprite);
        else
            Origami.Label(paper, $"{id}_none", "Sprite failed to load.").Show();
    }

    /// <summary>Draws the sprite preview + read-only stats + edit button. Reused for sprite sub-assets in the InspectorPanel.</summary>
    public static void DrawInspector(Paper paper, string id, Sprite sprite)
    {
        var m = Origami.Current.Metrics;

        Texture2D? tex = sprite.Texture.Res;
        // Preview is rendered by the Inspector's universal preview bar.

        Origami.Header(paper, $"{id}_hdr", $"{EditorIcons.Image}  Sprite").Show();

        InfoRow(paper, $"{id}_src", "Source Texture", tex?.Name ?? "None");
        InfoRow(paper, $"{id}_rect", "Rect", $"{sprite.Rect.X}, {sprite.Rect.Y}   {sprite.Rect.Width} x {sprite.Rect.Height}");
        InfoRow(paper, $"{id}_pivot", "Pivot", $"{sprite.Pivot.X:0.###}, {sprite.Pivot.Y:0.###}");
        InfoRow(paper, $"{id}_ppu", "Pixels Per Unit", $"{sprite.PixelsPerUnit:0.##}");
        InfoRow(paper, $"{id}_border", "Border (L/T/R/B)", $"{sprite.Border.X:0} / {sprite.Border.Y:0} / {sprite.Border.Z:0} / {sprite.Border.W:0}");

        paper.Box($"{id}_sp").Height(8);

        Guid texGuid = sprite.Texture.AssetID;
        if (texGuid != Guid.Empty)
        {
            // "Edit Sprites" is navigation, not data editing - keep it enabled even in the read-only sub-asset view.
            bool ro = Origami.IsReadOnly;
            if (ro) Origami.EndReadOnly();
            Origami.Button(paper, $"{id}_edit", $"{EditorIcons.PenToSquare}  Edit Sprites",
                () => SpriteEditorWindow.OpenFor(texGuid)).Width(200).Show();
            if (ro) Origami.BeginReadOnly();
        }
    }

    public override bool HasPreview(EngineObject? asset) => asset is Sprite;

    public override void OnPreviewGUI(Paper paper, string id, EngineObject asset, float width, float height)
    {
        if (asset is not Sprite sprite || sprite.Texture.Res is not Texture2D texture)
        {
            Origami.Label(paper, $"{id}_empty", "Sprite preview is unavailable because its source texture is missing.").Show();
            return;
        }

        paper.Box($"{id}_sprite_preview").Width(width).Height(height)
            .BackgroundColor(EditorTheme.Neutral600)
            .StopEventPropagation()
            .OnPostLayout((handle, rect) => paper.Draw(ref handle, (canvas, bounds) =>
            {
                if (texture.IsDisposed) return;
                DrawSpritePreview(canvas, bounds, texture, sprite);
            }));
    }

    private static void DrawSpritePreview(XEngine.Quill.Canvas canvas, XEngine.Vector.Rect bounds,
        Texture2D texture, Sprite sprite)
    {
        float x = (float)bounds.Min.X, y = (float)bounds.Min.Y;
        float width = (float)(bounds.Max.X - bounds.Min.X), height = (float)(bounds.Max.Y - bounds.Min.Y);
        const float cell = 10f;
        var a = Color32.FromArgb(255, 44, 40, 54);
        var b = Color32.FromArgb(255, 34, 30, 44);
        for (int row = 0; row < (int)MathF.Ceiling(height / cell); row++)
            for (int col = 0; col < (int)MathF.Ceiling(width / cell); col++)
                canvas.RectFilled(x + col * cell, y + row * cell,
                    MathF.Min(cell, width - col * cell), MathF.Min(cell, height - row * cell),
                    ((row + col) & 1) == 0 ? a : b);

        float sourceWidth = Math.Max(1f, sprite.Rect.Width);
        float sourceHeight = Math.Max(1f, sprite.Rect.Height);
        float scale = MathF.Min(width / sourceWidth, height / sourceHeight);
        float drawWidth = sourceWidth * scale, drawHeight = sourceHeight * scale;
        float drawX = x + (width - drawWidth) * 0.5f, drawY = y + (height - drawHeight) * 0.5f;
        float uMin = sprite.Rect.X / (float)Math.Max(1u, texture.Width);
        float vMin = sprite.Rect.Y / (float)Math.Max(1u, texture.Height);
        float uSize = sourceWidth / Math.Max(1u, texture.Width);
        float vSize = sourceHeight / Math.Max(1u, texture.Height);
        float sx = drawWidth / Math.Max(0.0001f, uSize);
        float sy = -drawHeight / Math.Max(0.0001f, vSize);
        float tx = drawX - uMin * sx;
        float ty = drawY + drawHeight - vMin * sy;
        canvas.SetBrushTexture(texture);
        canvas.SetBrushTextureTransform(XEngine.Vector.Spatial.Transform2D.CreateTranslation(tx, ty)
            * XEngine.Vector.Spatial.Transform2D.CreateScale(sx, sy));
        canvas.RectFilled(drawX, drawY, drawWidth, drawHeight, Color32.FromArgb(255, 255, 255, 255));
        canvas.ClearBrushTexture();
    }

    private static void InfoRow(Paper paper, string id, string label, string value)
    {
        EditorGUI.Row(paper, id, label, () =>
            paper.Box($"{id}_v").Height(EditorTheme.RowHeight)
                .Text(value, EditorTheme.DefaultFont!).TextColor(EditorTheme.Ink400)
                .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft));
    }
}
