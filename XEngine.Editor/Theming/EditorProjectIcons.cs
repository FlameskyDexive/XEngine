// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Editor.GUI;
using XEngine.OrigamiUI;

using Color = System.Drawing.Color;

namespace XEngine.Editor.Theming;

/// <summary>Original XEngine vector glyphs for the Project browser chrome and the Inspector's
/// asset-label strip (IP-A3.5a), drawn in the IP-A3.0 style B family: single-colour line art on
/// the shared 16-unit grid with round caps and joins, parsed once and re-tinted per draw. Glyphs
/// that live on chrome which follows the editor theme (toolbar, folder tree, content grid) take
/// the theme ink; glyphs that sit on theme-fixed dark surfaces (the toolbar search field and the
/// asset-label strip keep their charcoal look in both themes) use a fixed light ink so the
/// contrast cannot flip with the polarity.</summary>
internal static class EditorProjectIcons
{
    // 16-unit grid path data, authored for XEngine. The magnifier, plus and cross are the shared
    // geometric primitives of the catalog (circle + handle stroke, two crossing segments) at the
    // catalog's 1.5-1.8 stroke weights.
    private const string PlusBody = "M8 3.2 V12.8 M3.2 8 H12.8";
    private const string MagnifierBody = "M7.1 3.1 A4 4 0 1 0 7.1 11.1 A4 4 0 1 0 7.1 3.1 Z M10.1 10.1 L13.2 13.2";
    private const string ClearBody = "M4.7 4.7 L11.3 11.3 M11.3 4.7 L4.7 11.3";
    private const string FunnelBody = "M2.9 3.7 H13.1 L9.5 8.3 V12.5 L6.5 10.9 V8.3 Z";
    // Classic label tag: a diamond with the eyelet corner squared off and a punched hole.
    private const string TagBody = "M3.4 3.4 L8.2 3.4 L13.1 8.3 L8.3 13.1 L3.4 8.2 Z";
    private const string TagHole = "M6.55 5.4 A1.15 1.15 0 1 0 4.25 5.4 A1.15 1.15 0 1 0 6.55 5.4 Z";
    private const string StarBody = "M8 3.2 L9.3 6.8 L13.1 6.9 L10.1 9.3 L11.2 13 L8 10.9 L4.8 13 " +
        "L5.9 9.3 L2.9 6.9 L6.7 6.8 Z";
    private const string EyeBody = "M2.7 8 Q8 3.3 13.3 8 Q8 12.7 2.7 8 Z";
    private const string EyeIris = "M9.7 8 A1.7 1.7 0 1 0 6.3 8 A1.7 1.7 0 1 0 9.7 8 Z";
    private const string EyeSlashBody = "M3.1 12.9 L12.9 3.1";

    /// <summary>The near-white ink for chrome that stays dark in both themes.</summary>
    private static readonly Color FixedLightInk = Color.FromArgb(226, 226, 226);

    /// <summary>Project toolbar "Create" button: a plain construction plus (1.8 stroke).</summary>
    internal static readonly EditorChromeIcon Create = ChromeGlyph.Line(ChromeHue.Ink, (PlusBody, 1.8f)).WithArtwork("Chrome.Plus");

    /// <summary>Saved-search marker in the folder tree: theme-ink magnifier.</summary>
    internal static readonly EditorChromeIcon TreeSearch = ChromeGlyph.Line(ChromeHue.Ink, (MagnifierBody, 1.5f)).WithArtwork("Chrome.MagnifyingGlass");

    /// <summary>Favorites header in the folder tree and the toolbar "save search" button.</summary>
    internal static readonly EditorChromeIcon Favorite = ChromeGlyph.Line(ChromeHue.Ink, (StarBody, 1.5f)).WithArtwork("Chrome.Star");

    /// <summary>"Filter by type" toolbar button: theme-ink funnel.</summary>
    internal static readonly EditorChromeIcon FilterByType = ChromeGlyph.Line(ChromeHue.Ink, (FunnelBody, 1.5f)).WithArtwork("Chrome.FilterByType");

    /// <summary>"Filter by label" toolbar button: theme-ink tag with a punched hole.</summary>
    internal static readonly EditorChromeIcon FilterByLabel = ChromeGlyph.Line(ChromeHue.Ink, (TagBody, 1.5f), (TagHole, 1.5f)).WithArtwork("Chrome.Tag");

    /// <summary>Packages-visibility toggle when hidden packages are shown: theme-ink eye with iris.</summary>
    internal static readonly EditorChromeIcon PackagesVisible = ChromeGlyph.Line(ChromeHue.Ink, (EyeBody, 1.45f), (EyeIris, 1.4f)).WithArtwork("Chrome.Eye");

    /// <summary>Packages-visibility toggle when hidden packages are folded away: slashed eye.</summary>
    internal static readonly EditorChromeIcon PackagesHidden = ChromeGlyph.Line(ChromeHue.Ink, (EyeBody, 1.5f), (EyeSlashBody, 1.6f)).WithArtwork("Chrome.EyeSlash");

    /// <summary>Leading glyph of the toolbar search field (fixed-dark chrome, so fixed light ink).</summary>
    internal static readonly EditorChromeIcon SearchFieldSearch = ChromeGlyph.Custom(_ => FixedLightInk, (MagnifierBody, 1.5f)).WithArtwork("Chrome.MagnifyingGlass");

    /// <summary>Clear glyph of the toolbar search field.</summary>
    internal static readonly EditorChromeIcon SearchFieldClear = ChromeGlyph.Custom(_ => FixedLightInk, (ClearBody, 1.6f)).WithArtwork("Chrome.Xmark");

    /// <summary>The "edit asset labels" tag button at the end of the Inspector's label strip.</summary>
    internal static readonly EditorChromeIcon AssetLabelTag = ChromeGlyph.Custom(_ => FixedLightInk, (TagBody, 1.5f), (TagHole, 1.5f)).WithArtwork("Chrome.Tag");
}
