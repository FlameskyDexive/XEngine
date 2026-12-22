using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.Quill;
using XEngine.Vector;
using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.Panels;

/// <summary>Original monochrome vector Game-view toolbar glyphs (Resources/Icons/svg/Chrome),
/// cached per kind; the caller tints — active audio toggles use the theme colour.</summary>
internal static class GameViewToolbarIcons
{
    private static readonly IOrigamiIcon?[] Icons = new IOrigamiIcon?[4];

    internal static string ResourceName(int kind, float dpi)
        => "Chrome." + (kind switch { 0 => "GameAudioOn", 1 => "GameAudioOff", 2 => "Pulldown", _ => "DropdownToggle" });

    internal static IOrigamiIcon Get(int kind, float dpi)
    {
        int slot = kind;
        return Icons[slot] ??= Create(kind);
    }

    private static IOrigamiIcon Create(int kind)
    {
        string name = kind switch
        {
            0 => "GameAudioOn",
            1 => "GameAudioOff",
            2 => "Pulldown",
            _ => "DropdownToggle",
        };
        return EditorVectorIcon.TryLoad("Chrome." + name, EditorTheme.Ink400)
            ?? (kind < 2 ? EditorIcons.VolumeHigh_I : EditorIcons.CaretDown_I);
    }
}
