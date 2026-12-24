// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Editor.Theming;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime.Resources;
using XEngine.Vector;
using XEngine.Vector.Spatial;
using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI;

/// <summary>
/// Shared Unity-style 2D image preview renderer for the Inspector's bottom preview pane
/// (used by XGUI Image / RawImage and legacy UIImage editors).
/// </summary>
public static class UiImagePreview
{
    public const float DefaultBodyHeight = 200f;
    private const float CaptionHeight = 36f;

    /// <summary>Draws a sprite preview (or an empty 0x0 preview when <paramref name="sprite"/> is null).</summary>
    public static void DrawSprite(Paper paper, string id, Sprite? sprite, Vector.Color tint,
        float width, float height, string emptyLabel = "Image")
    {
        Texture2D? tex = sprite?.Texture.ResWeak ?? sprite?.Texture.Res;
        if (sprite == null || tex == null || tex.IsDisposed || tex.Width == 0 || tex.Height == 0)
        {
            Draw(paper, id, null, new Rect(0f, 0f, 1f, 1f), tint, width, height,
                emptyLabel, "Image Size: 0x0");
            return;
        }

        float texW = tex.Width;
        float texH = tex.Height;
        float u0 = sprite.Rect.X / texW;
        float v0 = sprite.Rect.Y / texH;
        float u1 = (sprite.Rect.X + sprite.Rect.Width) / texW;
        float v1 = (sprite.Rect.Y + sprite.Rect.Height) / texH;
        int w = Math.Max(0, (int)MathF.Round(sprite.Rect.Width));
        int h = Math.Max(0, (int)MathF.Round(sprite.Rect.Height));
        string title = string.IsNullOrEmpty(sprite.Name) ? emptyLabel : sprite.Name;
        Draw(paper, id, tex, new Rect(u0, v0, u1, v1), tint, width, height,
            title, $"Image Size: {w}x{h}");
    }

    /// <summary>Draws a texture preview with an optional UV sub-rect (or an empty 0x0 preview when null).</summary>
    public static void DrawTexture(Paper paper, string id, Texture2D? texture, Rect uvRect, Vector.Color tint,
        float width, float height, string emptyLabel = "Raw Image")
    {
        if (texture == null || texture.IsDisposed || texture.Width == 0 || texture.Height == 0)
        {
            Draw(paper, id, null, new Rect(0f, 0f, 1f, 1f), tint, width, height,
                emptyLabel, "Image Size: 0x0");
            return;
        }

        float uvW = MathF.Abs(uvRect.Size.X);
        float uvH = MathF.Abs(uvRect.Size.Y);
        int w = Math.Max(0, (int)MathF.Round(texture.Width * (uvW > 0f ? uvW : 1f)));
        int h = Math.Max(0, (int)MathF.Round(texture.Height * (uvH > 0f ? uvH : 1f)));
        string title = string.IsNullOrEmpty(texture.Name) ? emptyLabel : texture.Name;
        Draw(paper, id, texture, uvRect, tint, width, height,
            title, $"Image Size: {w}x{h}");
    }

    private static void Draw(Paper paper, string id, Texture2D? texture, Rect uvRect, Vector.Color tint,
        float width, float height, string title, string sizeText)
    {
        float captionH = MathF.Min(CaptionHeight, MathF.Max(0f, height));
        float viewH = MathF.Max(0f, height - captionH);
        var bg = Color.FromArgb(255, 50, 50, 50);

        using (paper.Column(id).Width(width).Height(height).BackgroundColor(bg).Clip().Enter())
        {
            if (viewH >= 1f)
            {
                paper.Box($"{id}_img").Width(width).Height(viewH).BackgroundColor(bg)
                    .OnPostLayout((handle, _) => paper.Draw(ref handle, (canvas, rect) =>
                    {
                        if (texture == null || texture.IsDisposed) return;
                        DrawTexturedQuad(canvas, rect, texture, uvRect, tint);
                    }));
            }

            if (captionH >= 1f && EditorTheme.DefaultFont is { } font)
            {
                using (paper.Column($"{id}_cap").Width(width).Height(captionH)
                    .Padding(6, 6, 2, 4).BackgroundColor(bg).IsNotInteractable().Enter())
                {
                    paper.Box($"{id}_title").Width(UnitValue.Stretch()).Height(MathF.Max(0f, captionH * 0.5f - 2f))
                        .Text(title, font).FontSize(EditorTheme.FontSizeSmall)
                        .TextColor(EditorTheme.Ink500).Alignment(TextAlignment.MiddleCenter).TextTruncate();
                    paper.Box($"{id}_size").Width(UnitValue.Stretch()).Height(MathF.Max(0f, captionH * 0.5f - 2f))
                        .Text(sizeText, font).FontSize(EditorTheme.FontSizeSmall)
                        .TextColor(EditorTheme.Ink400).Alignment(TextAlignment.MiddleCenter).TextTruncate();
                }
            }
        }
    }

    private static void DrawTexturedQuad(Quill.Canvas canvas, Rect bounds,
        Texture2D texture, Rect uvRect, Vector.Color tint)
    {
        float rx = (float)bounds.Min.X;
        float ry = (float)bounds.Min.Y;
        float rw = (float)bounds.Size.X;
        float rh = (float)bounds.Size.Y;
        if (rw <= 2f || rh <= 2f) return;

        // Checkerboard so transparent pixels read clearly (matching Texture/Sprite previews).
        const float cell = 10f;
        var ca = Color32.FromArgb(255, 62, 62, 66);
        var cb = Color32.FromArgb(255, 48, 48, 52);
        int cols = (int)MathF.Ceiling(rw / cell);
        int rows = (int)MathF.Ceiling(rh / cell);
        for (int cy = 0; cy < rows; cy++)
        {
            for (int cx = 0; cx < cols; cx++)
            {
                float px = rx + cx * cell;
                float py = ry + cy * cell;
                float cw = MathF.Min(cell, rx + rw - px);
                float ch = MathF.Min(cell, ry + rh - py);
                canvas.RectFilled(px, py, cw, ch, ((cx + cy) & 1) == 0 ? ca : cb);
            }
        }

        float pad = 8f;
        float availW = MathF.Max(1f, rw - pad * 2f);
        float availH = MathF.Max(1f, rh - pad * 2f);

        float u0 = uvRect.Min.X;
        float v0 = uvRect.Min.Y;
        float du = uvRect.Size.X;
        float dv = uvRect.Size.Y;
        if (MathF.Abs(du) < 1e-5f) du = 1f;
        if (MathF.Abs(dv) < 1e-5f) dv = 1f;

        float srcW = MathF.Max(1f, texture.Width * MathF.Abs(du));
        float srcH = MathF.Max(1f, texture.Height * MathF.Abs(dv));
        float scale = MathF.Min(availW / srcW, availH / srcH);
        float drawW = srcW * scale;
        float drawH = srcH * scale;
        float drawX = rx + (rw - drawW) * 0.5f;
        float drawY = ry + (rh - drawH) * 0.5f;

        // Flip V because runtime textures are Y-up while Paper UI is Y-down.
        float sx = drawW / du;
        float sy = -drawH / dv;
        float tx = drawX - u0 * sx;
        float ty = (drawY + drawH) - v0 * sy;

        var color = Color32.FromArgb(
            Math.Clamp((int)MathF.Round(tint.A * 255f), 0, 255),
            Math.Clamp((int)MathF.Round(tint.R * 255f), 0, 255),
            Math.Clamp((int)MathF.Round(tint.G * 255f), 0, 255),
            Math.Clamp((int)MathF.Round(tint.B * 255f), 0, 255));

        canvas.SetBrushTexture(texture);
        canvas.SetBrushTextureTransform(
            Transform2D.CreateTranslation(tx, ty) * Transform2D.CreateScale(sx, sy));
        canvas.RectFilled(drawX, drawY, drawW, drawH, color);
        canvas.ClearBrushTexture();
    }
}
