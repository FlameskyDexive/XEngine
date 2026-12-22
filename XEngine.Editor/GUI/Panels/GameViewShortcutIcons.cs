using XEngine.Editor.Theming;
using XEngine.OrigamiUI;

namespace XEngine.Editor.GUI.Panels;

/// <summary>Original monochrome vector keyboard-shortcut toggle glyphs
/// (Resources/Icons/svg/Chrome) for the Game View toolbar.</summary>
internal static class GameViewShortcutIcons
{
    private static readonly IOrigamiIcon?[] s_icons = new IOrigamiIcon?[2];

    internal static string ResourceName(bool shortcutsIgnored, float dpi)
        => "Chrome.Shortcuts" + (shortcutsIgnored ? "Off" : "On");

    internal static IOrigamiIcon Get(bool shortcutsIgnored, float dpi)
    {
        int slot = shortcutsIgnored ? 1 : 0;
        return s_icons[slot] ??=
            EditorVectorIcon.TryLoad("Chrome.Shortcuts" + (shortcutsIgnored ? "Off" : "On"), EditorTheme.Ink400)
            ?? EditorIcons.Keyboard_I;
    }
}
