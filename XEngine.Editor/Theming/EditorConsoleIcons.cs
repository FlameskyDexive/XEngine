using System.Drawing;

using XEngine.Editor.GUI;
using XEngine.OrigamiUI;
using XEngine.Runtime;

namespace XEngine.Editor.Theming;

/// <summary>Console severity glyphs — original XEngine duotone art (IP-A3.4, IP-A3.0 style B):
/// an info disc, a warning triangle and an error octagon with their marks knocked out, shaded in a
/// second tone of the entry's accent hue. Each glyph follows the editor theme; the caller's tint
/// contributes its alpha only, so toolbar chips keep their disabled dimming.</summary>
internal static class EditorConsoleIcons
{
    // 16-unit grid, even-odd holes. Info: solid disc with centered dot + rounded stem knocked out
    // and a subtle top-left highlight arc. Warn: rounded triangle with bar + dot knocked out and a
    // subtle top highlight. Error: rounded octagon with a crisp X knocked out and a soft top highlight.
    private const string InfoBody = "M1.8 8 A6.2 6.2 0 1 0 14.2 8 A6.2 6.2 0 1 0 1.8 8 Z " +
        "M6.9 4.55 A1.1 1.1 0 1 0 9.1 4.55 A1.1 1.1 0 1 0 6.9 4.55 Z " +
        "M7.9 6.85 H8.1 Q8.95 6.85 8.95 7.7 V10.75 Q8.95 11.6 8.1 11.6 H7.9 Q7.05 11.6 7.05 10.75 V7.7 Q7.05 6.85 7.9 6.85 Z";
    private const string InfoFace = "M2.8 5.2 A6.2 6.2 0 0 1 8.0 1.8 A6.2 6.2 0 0 1 11.3 2.75 Q7.2 3.3 2.8 5.2 Z";

    private const string WarnBody = "M7.25 3.31 Q8 1.9 8.75 3.31 L13.17 11.69 Q14.15 13.55 12.05 13.55 " +
        "L3.95 13.55 Q1.85 13.55 2.83 11.69 Z " +
        "M7.9 5.8 H8.1 Q9.0 5.8 9.0 6.7 V9.25 Q9.0 10.15 8.1 10.15 H7.9 Q7.0 10.15 7.0 9.25 V6.7 Q7.0 5.8 7.9 5.8 Z " +
        "M6.9 11.75 A1.1 1.1 0 1 0 9.1 11.75 A1.1 1.1 0 1 0 6.9 11.75 Z";
    private const string WarnFace = "M7.45 2.95 Q8 1.9 8.55 2.95 L9.65 5.0 Q8.0 4.5 6.35 5.0 Z";

    private const string ErrorBody = "M3.78 2.17 Q4.35 1.6 5.15 1.6 L10.85 1.6 Q11.65 1.6 12.22 2.17 " +
        "L13.83 3.78 Q14.4 4.35 14.4 5.15 L14.4 10.85 Q14.4 11.65 13.83 12.22 L12.22 13.83 " +
        "Q11.65 14.4 10.85 14.4 L5.15 14.4 Q4.35 14.4 3.78 13.83 L2.17 12.22 Q1.6 11.65 1.6 10.85 " +
        "L1.6 5.15 Q1.6 4.35 2.17 3.78 Z " +
        "M10.4 11.65 L8 9.25 L5.6 11.65 L4.35 10.4 L6.75 8 L4.35 5.6 L5.6 4.35 L8 6.75 " +
        "L10.4 4.35 L11.65 5.6 L9.25 8 L11.65 10.4 Z";
    private const string ErrorFace = "M4.2 1.85 Q4.7 1.6 5.25 1.6 H10.75 Q11.3 1.6 11.8 1.85 L12.5 2.6 Q8.0 3.2 3.5 2.6 Z";

    private static readonly EditorChromeIcon Info = ChromeGlyph.Duotone(ChromeHue.Blue, (InfoBody, ChromeSlot.Body), (InfoFace, ChromeSlot.Face)).WithArtwork("Chrome.CircleInfo");
    private static readonly EditorChromeIcon Warning = ChromeGlyph.Duotone(ChromeHue.Amber, (WarnBody, ChromeSlot.Body), (WarnFace, ChromeSlot.Face)).WithArtwork("Chrome.TriangleExclamation");
    private static readonly EditorChromeIcon Error = ChromeGlyph.Duotone(ChromeHue.Red, (ErrorBody, ChromeSlot.Body), (ErrorFace, ChromeSlot.Face)).WithArtwork("Chrome.CircleExclamation");
    private static readonly EditorChromeIcon InfoInactive = ChromeGlyph.Duotone(ChromeHue.Ink, (InfoBody, ChromeSlot.Body), (InfoFace, ChromeSlot.Face)).WithArtwork("Chrome.CircleInfo");
    private static readonly EditorChromeIcon WarningInactive = ChromeGlyph.Duotone(ChromeHue.Ink, (WarnBody, ChromeSlot.Body), (WarnFace, ChromeSlot.Face)).WithArtwork("Chrome.TriangleExclamation");
    private static readonly EditorChromeIcon ErrorInactive = ChromeGlyph.Duotone(ChromeHue.Ink, (ErrorBody, ChromeSlot.Body), (ErrorFace, ChromeSlot.Face)).WithArtwork("Chrome.CircleExclamation");

    internal static (IOrigamiIcon Icon, Color Color) GetRow(LogSeverity severity, bool small)
    {
        int level = severity == LogSeverity.Warning ? 1
            : severity is LogSeverity.Error or LogSeverity.Exception ? 2 : 0;
        return Get(level, hasMessages: true);
    }

    internal static (IOrigamiIcon Icon, Color Color) Get(int severity, bool hasMessages)
    {
        EditorChromeIcon icon = severity switch
        {
            1 => hasMessages ? Warning : WarningInactive,
            2 => hasMessages ? Error : ErrorInactive,
            _ => hasMessages ? Info : InfoInactive,
        };
        return (icon, Color.White);
    }
}
