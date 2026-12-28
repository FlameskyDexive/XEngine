// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Quill;
using XEngine.Rosetta;
using XEngine.Runtime;

using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI;

/// <summary>
/// Unity 6-style embedded open-progress screen: while a <c>--project</c> launch runs its frame-paced
/// open steps (ProjectOpenProgress), the editor window shows this full-cover screen — engine
/// branding, project name, an overall progress bar with the live detail line, and the step list
/// with the current step highlighted — instead of sitting blank and unresponsive. The window keeps
/// pumping OS messages between steps, so it can be moved throughout.
/// </summary>
internal static class StartupProgressScreen
{
    private const float CardWidth = 520f;
    private const float CardHeight = 304f;

    private static NebulaBackground? s_nebula;
    private static float s_shownFraction;

    public static void Draw(Paper paper, float w, float h)
    {
        var font = EditorTheme.DefaultFont;
        if (font == null)
            return;

        float dt = (float)Time.UnscaledDeltaTime;

        // Same animated backdrop the editor chrome uses, so the window already reads as the editor.
        s_nebula ??= new NebulaBackground(paper);
        NebulaBackground.DrawEditorBackground(paper, s_nebula, "sps_bg", w, h, dt);

        // Block input — nothing is openable/clickable until the steps finish.
        paper.Box("sps_blocker")
            .PositionType(PositionType.SelfDirected).Position(0, 0).Size(w, h)
            .OnClick(0, (_, _) => { });

        // The bar glides to the reported value and never runs backwards; a new open starts over.
        float fraction = ProjectOpenProgress.Fraction;
        if (ProjectOpenProgress.DisplayedStep == 0 && fraction == 0f)
            s_shownFraction = 0f;
        else if (fraction > s_shownFraction)
            s_shownFraction += (fraction - s_shownFraction) * (1f - MathF.Exp(-10f * MathF.Min(dt, 0.1f)));

        var card = paper.Column("sps_card")
            .PositionType(PositionType.SelfDirected)
            .Position((w - CardWidth) / 2f, MathF.Max((h - CardHeight) * 0.42f, 24f))
            .Size(CardWidth, CardHeight)
            .Padding(32, 32, 30, 0)
            .BackgroundColor(Color.FromArgb(240, 27, 28, 31))
            .BorderColor(Color.FromArgb(10, 255, 255, 255)).BorderWidth(1)
            .Rounded(12f).Clip()
            .DropShadow(0, 24, 70, 0, Color.FromArgb(150, 0, 0, 0));

        using (card.Enter())
        {
            using (paper.Row("sps_head").Height(44).RowBetween(16).Enter())
            {
                paper.Box("sps_logo").Width(48).Height(44).IsNotInteractable()
                    .OnPostLayout((handle, rect) => paper.Draw(ref handle, (canvas, r) => EditorBranding.Draw(canvas, r)));
                using (paper.Column("sps_title").Height(44).Enter())
                {
                    Text(paper, "sps_project", Projects.Project.Current?.Name ?? string.Empty,
                        EditorTheme.FontSemiBold ?? font, 18f, EditorTheme.Ink500, 25f);
                    Text(paper, "sps_opening", Loc.Get("progress.startup.title"), font, 12f, EditorTheme.Ink300, 19f);
                }
            }

            paper.Box("sps_gap1").Height(22);
            paper.Box("sps_bar").Height(6).IsNotInteractable()
                .OnPostLayout((handle, rect) => paper.Draw(ref handle, (canvas, r) => PaintBar(canvas, r, (float)paper.Time)));
            paper.Box("sps_gap2").Height(7);
            using (paper.Row("sps_state").Height(18).RowBetween(12).Enter())
            {
                // Live detail line (e.g. "Compiling Zonezero.Game (3/18)…" / importing file).
                Text(paper, "sps_detail", ProjectOpenProgress.Detail, font, 11.5f, EditorTheme.Ink300, 18f);
                Text(paper, "sps_percent", $"{(int)(s_shownFraction * 100f)}%", EditorTheme.FontMedium ?? font, 11.5f,
                    EditorTheme.Ink400, 18f, PaperUI.TextAlignment.MiddleRight).Width(40);
            }

            paper.Box("sps_gap3").Height(13);
            paper.Box("sps_line").Height(1).BackgroundColor(Color.FromArgb(7, 255, 255, 255));
            paper.Box("sps_gap4").Height(13);

            // Step list: done = check, current = turning arc, pending = faint ring.
            int current = ProjectOpenProgress.DisplayedStep;
            for (int i = 0; i < ProjectOpenProgress.StepCount; i++)
            {
                using (paper.Row($"sps_step{i}").Height(24).RowBetween(12).Enter())
                {
                    var icon = paper.Box($"sps_stepi{i}").Width(16).Height(24).IsNotInteractable();
                    if (i < current)
                        icon.Text(EditorIcons.Check, EditorTheme.FontIconSolid).TextColor(EditorTheme.Green400)
                            .FontSize(11f).Alignment(PaperUI.TextAlignment.MiddleCenter);
                    else
                    {
                        bool active = i == current;
                        icon.OnPostLayout((handle, rect) => paper.Draw(ref handle, (canvas, r) => PaintRing(canvas, r, active, (float)paper.Time)));
                    }
                    Text(paper, $"sps_stept{i}", Loc.Get(ProjectOpenProgress.StepKeys[i]),
                        i == current ? EditorTheme.FontMedium ?? font : font, 12f,
                        i == current ? EditorTheme.Ink500 : i < current ? EditorTheme.Ink300 : Color.FromArgb(120, EditorTheme.Ink300), 24f);
                }
            }
        }
    }

    private static ElementBuilder Text(Paper paper, string id, string text, Scribe.FontFile font, float size, Color color,
        float height, PaperUI.TextAlignment alignment = PaperUI.TextAlignment.MiddleLeft)
        => paper.Box(id).Height(height).IsNotInteractable().Clip()
            .Text(text, font).TextColor(color).FontSize(size).Alignment(alignment);

    private static void PaintBar(Canvas canvas, Vector.Rect rect, float time)
    {
        float x = (float)rect.Min.X, y = (float)rect.Min.Y, width = (float)rect.Size.X, height = (float)rect.Size.Y;
        float radius = height * 0.5f;
        canvas.RoundedRectFilled(x, y, width, height, radius, ToColor32(Color.White, 10));

        float fill = MathF.Max(height, width * s_shownFraction);
        canvas.SaveState();
        canvas.RoundedRect(x, y, fill, height, radius, radius, radius, radius);
        canvas.SetLinearBrush(x, y, x + fill, y, ToColor32(EditorTheme.Accent, 255), ToColor32(BrightAccent, 255));
        canvas.Fill();

        // A light runs along the filled part, so a long compile step still looks alive. It fades in and out between the
        // round caps, which a plain rectangle would not follow.
        float phase = time * 0.55f % 1f;
        float lightRadius = MathF.Min(60f, (fill - height) * 0.35f);
        float lightX = x + radius + lightRadius + (fill - height - 2f * lightRadius) * phase;
        byte alpha = (byte)(170f * MathF.Sin(phase * MathF.PI));
        canvas.SetRadialBrush(lightX, y + radius, 0f, lightRadius, ToColor32(LightAccent, alpha), ToColor32(LightAccent, 0));
        canvas.RectFilled(x + radius, y, fill - height, height, ToColor32(Color.White, 255));
        canvas.RestoreState();
    }

    private static void PaintRing(Canvas canvas, Vector.Rect rect, bool active, float time)
    {
        float x = (float)(rect.Min.X + rect.Size.X * 0.5), y = (float)(rect.Min.Y + rect.Size.Y * 0.5) + 1f;
        float start = active ? time * 5f % MathF.Tau : 0f;
        canvas.SaveState();
        canvas.BeginPath();
        canvas.Arc(x, y, active ? 5.5f : 4f, start, start + (active ? MathF.PI * 1.45f : MathF.Tau));
        canvas.SetStrokeColor(active ? ToColor32(BrightAccent, 255) : ToColor32(Color.White, 28));
        canvas.SetStrokeWidth(active ? 2f : 1.5f);
        canvas.SetStrokeCap(EndCapStyle.Round);
        canvas.Stroke();
        canvas.RestoreState();
    }

    /// <summary>The accent colour at full brightness; the theme's own is too dark for thin shapes on the card.</summary>
    private static Color BrightAccent
    {
        get
        {
            Color c = EditorTheme.Accent;
            float max = MathF.Max(1f, MathF.Max(c.R, MathF.Max(c.G, c.B)));
            return Color.FromArgb((int)(c.R * 255 / max), (int)(c.G * 255 / max), (int)(c.B * 255 / max));
        }
    }

    private static Color LightAccent
    {
        get
        {
            Color c = BrightAccent;
            return Color.FromArgb((c.R + 255) / 2, (c.G + 255) / 2, (c.B + 255) / 2);
        }
    }

    private static Vector.Color32 ToColor32(Color color, byte alpha) => Vector.Color32.FromArgb(alpha, color.R, color.G, color.B);
}
