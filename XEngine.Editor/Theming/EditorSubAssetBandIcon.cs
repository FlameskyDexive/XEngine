// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Editor.GUI;
using XEngine.OrigamiUI;
using XEngine.Quill;
using XEngine.Vector;

using Color = System.Drawing.Color;

namespace XEngine.Editor.Theming;

/// <summary>Procedural sub-asset grouping band for the Project grid (IP-A3.5a) — replaces the
/// extracted cap/middle bitmap strips with one stretched painting. A translucent accent panel
/// spans the whole run of expanded sub-asset cells, closed off by a rounded end when the run
/// stops, or left open-ended when the run continues on the next grid row; solid spine rails on
/// the outer edges bracket the group. The accent resolves from the editor theme at draw time and
/// the tint contributes only its alpha, so the band follows Dark/Light like the rest of the
/// IP-A3 chrome and scales to any run width at any DPI.</summary>
internal sealed class EditorSubAssetBandIcon : IStableOrigamiIcon
{
    /// <summary>The run ends inside the current row (rounded right end + spine).</summary>
    internal static readonly EditorSubAssetBandIcon Closed = new(continuesOnNextRow: false);

    /// <summary>The run continues on the next row (square right edge, no right spine).</summary>
    internal static readonly EditorSubAssetBandIcon OpenEnded = new(continuesOnNextRow: true);

    private const float SpineWidth = 3f;
    private const float SpineRadius = 1.4f;
    private const byte FillAlpha = 36;
    private const byte SpineAlpha = 186;

    private static readonly OrigamiTheme PinnedLight = OrigamiTheme.CreateUnity7Light();
    private static readonly OrigamiTheme PinnedDark = OrigamiTheme.CreateUnity7Dark();

    private readonly bool _continues;

    private EditorSubAssetBandIcon(bool continuesOnNextRow) => _continues = continuesOnNextRow;

    public object? PaintDependency => null;

    public void Draw(Canvas canvas, Rect rect, Color color, float strokeWidth = 1.5f)
    {
        float master = color.A / 255f;
        float x = (float)rect.Min.X, y = (float)rect.Min.Y;
        float w = (float)rect.Size.X, h = (float)rect.Size.Y;
        if (master <= 0f || w <= 0f || h <= 0f) return;

        Color accent = EditorChromeIcon.ChromeThemeLightOverride is bool pinned
            ? (pinned ? PinnedLight : PinnedDark).Blue.C500
            : Theming.EditorTheme.Blue400;

        // One translucent panel behind the whole run; the right end stays square while the band
        // continues on the next row so consecutive rows read as one bracket.
        float radius = MathF.Min(3f, h * 0.22f);
        canvas.RoundedRectFilled(x, y, w, h,
            radius, _continues ? 0f : radius, _continues ? 0f : radius, radius,
            Color32.FromArgb((byte)Math.Round(FillAlpha * master), accent.R, accent.G, accent.B));

        canvas.RoundedRectFilled(x, y, MathF.Min(SpineWidth, w), h, SpineRadius, SpineRadius, SpineRadius, SpineRadius,
            Color32.FromArgb((byte)Math.Round(SpineAlpha * master), accent.R, accent.G, accent.B));
        if (!_continues && w > SpineWidth * 2f)
            canvas.RoundedRectFilled(x + w - SpineWidth, y, SpineWidth, h, SpineRadius, SpineRadius, SpineRadius, SpineRadius,
                Color32.FromArgb((byte)Math.Round(SpineAlpha * master), accent.R, accent.G, accent.B));
    }
}
