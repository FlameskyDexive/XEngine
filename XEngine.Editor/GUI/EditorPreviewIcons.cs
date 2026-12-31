// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.OrigamiUI;
using XEngine.Quill;
using XEngine.Vector;

using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI;

/// <summary>Inspector preview-pane glyphs — original duotone art (IP-A3.4, IP-A3.0 style B): the
/// material preview shapes (sphere, cube, cylinder, torus, quad) in the mesh-purple family, the
/// fill-light toggle as a lit and an unlit lamp in the amber family, and a resize grip drawn as
/// vertical ridges. Geometry is authored once on a 16-unit grid; the grip stretches procedurally.</summary>
internal static class EditorPreviewIcons
{
    private const string SphereBody = "M1.6 8 A6.4 6.4 0 1 0 14.4 8 A6.4 6.4 0 1 0 1.6 8 Z";
    private const string SphereFace = "M13.04 4.06 A6.4 6.4 0 0 1 7.33 14.36 A10.5 10.5 0 0 0 13.04 4.06 Z";

    private const string CubeTop = "M8 1.4 L14.2 4.9 L8 8.4 L1.8 4.9 Z";
    private const string CubeLeft = "M1.8 4.9 L8 8.4 L8 14.8 L1.8 11.3 Z";
    private const string CubeRight = "M14.2 4.9 L8 8.4 L8 14.8 L14.2 11.3 Z";

    private const string CylinderBody = "M2.6 4.9 V11.1 A5.4 2.2 0 0 0 13.4 11.1 V4.9 A5.4 2.2 0 0 1 2.6 4.9 Z";
    private const string CylinderTop = "M2.6 4.9 A5.4 2.2 0 1 0 13.4 4.9 A5.4 2.2 0 1 0 2.6 4.9 Z";

    private const string TorusBody = "M1.7 8 A6.3 6.3 0 1 0 14.3 8 A6.3 6.3 0 1 0 1.7 8 Z " +
        "M5.3 8 A2.7 2.7 0 1 0 10.7 8 A2.7 2.7 0 1 0 5.3 8 Z";
    private const string TorusFace = "M2.2 6.4 A6.3 6.3 0 0 1 13.8 6.4";

    private const string QuadTop = "M2.4 5.4 L13.6 4.2 L13.6 8.9 L2.4 10.1 Z";
    private const string QuadSide = "M2.4 10.1 L13.6 8.9 L13.6 10.7 L2.4 11.9 Z";

    private const string Bulb = "M8 2.9 C5.9 2.9 4.3 4.5 4.3 6.6 C4.3 7.9 5.0 8.9 5.9 9.6 " +
        "C6.3 9.9 6.4 10.4 6.4 11.0 V11.5 H9.6 V11.0 C9.6 10.4 9.7 9.9 10.1 9.6 " +
        "C11.0 8.9 11.7 7.9 11.7 6.6 C11.7 4.5 10.1 2.9 8 2.9 Z";
    private const string LampBase = "M6.3 12.8 H9.7 M6.9 14.2 H9.1";
    private const string LampRays = "M8 0.8 V1.8 M2.4 2.4 L3.2 3.2 M13.6 2.4 L12.8 3.2";

    private static readonly EditorChromeIcon Sphere = ChromeGlyph.Duotone(ChromeHue.Purple, (SphereBody, ChromeSlot.Body), (SphereFace, ChromeSlot.Face)).WithArtwork("Chrome.PreviewSphere");
    private static readonly EditorChromeIcon Cube = ChromeGlyph.Duotone(ChromeHue.Purple, (CubeTop, ChromeSlot.Face), (CubeLeft, ChromeSlot.Body), (CubeRight, ChromeSlot.Body)).WithArtwork("Chrome.PreviewCube");
    private static readonly EditorChromeIcon Cylinder = ChromeGlyph.Duotone(ChromeHue.Purple, (CylinderBody, ChromeSlot.Body), (CylinderTop, ChromeSlot.Face)).WithArtwork("Chrome.PreviewCylinder");
    private static readonly EditorChromeIcon Torus = EditorChromeIcon.Builder.OfHue(ChromeHue.Purple, mono: false)
        .Fill(TorusBody, ChromeSlot.Body)
        .Stroke(TorusFace, ChromeSlot.Face, 1.8f)
        .ToIcon().WithArtwork("Chrome.PreviewTorus");
    private static readonly EditorChromeIcon Quad = ChromeGlyph.Duotone(ChromeHue.Purple, (QuadTop, ChromeSlot.Face), (QuadSide, ChromeSlot.Body)).WithArtwork("Chrome.PreviewQuad");

    private static readonly EditorChromeIcon LightOn = EditorChromeIcon.Builder.OfHue(ChromeHue.Amber, mono: false)
        .Fill(Bulb, ChromeSlot.Accent)
        .Stroke(LampBase, ChromeSlot.Body, 1.2f)
        .Stroke(LampRays, ChromeSlot.Face, 1.3f)
        .ToIcon().WithArtwork("Chrome.PreviewLightOn");
    private static readonly EditorChromeIcon LightOff = EditorChromeIcon.Builder.OfHue(ChromeHue.Ink, mono: true)
        .Fill(Bulb, ChromeSlot.Accent)
        .Stroke(LampBase, ChromeSlot.Accent, 1.2f)
        .Stroke(LampRays, ChromeSlot.Accent, 1.3f)
        .ToIcon().WithArtwork("Chrome.PreviewLightOff");

    /// <summary>The glyph for a material preview shape button ("Sphere", "Cube", "Cylinder",
    /// "Torus", "Quad") or fill-light toggle ("Light0" off, "Light1" on).</summary>
    internal static IOrigamiIcon ForName(string name) => name switch
    {
        "Cube" => Cube,
        "Cylinder" => Cylinder,
        "Torus" => Torus,
        "Quad" => Quad,
        "Light0" => LightOff,
        "Light1" => LightOn,
        _ => Sphere,
    };

    /// <summary>The preview-pane resize grip: vertical ridges that stretch across the pane strip.</summary>
    internal static readonly IStableOrigamiIcon Grip = new PreviewGripIcon();

    private sealed class PreviewGripIcon : IStableOrigamiIcon
    {
        public object? PaintDependency => null;

        public void Draw(Canvas canvas, Rect rect, Color color, float strokeWidth = 1.5f)
        {
            float master = color.A / 255f;
            float x = (float)rect.Min.X, y = (float)rect.Min.Y;
            float w = (float)rect.Size.X, h = (float)rect.Size.Y;
            if (master <= 0f || w <= 0f || h <= 0f) return;

            var ink = Theming.EditorTheme.Ink300;
            var tint = Color32.FromArgb((byte)Math.Round(179 * master), ink.R, ink.G, ink.B);
            const float step = 5f;
            const float barWidth = 1.5f;
            float barHeight = MathF.Max(0f, h - 1f);
            for (float bx = x + step * 0.5f - barWidth * 0.5f; bx + barWidth <= x + w; bx += step)
                canvas.RectFilled(bx, y + 0.5f, barWidth, barHeight, tint);
        }
    }
}
