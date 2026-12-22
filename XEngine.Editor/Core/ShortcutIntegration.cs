using XEngine.Editor.GUI.Panels;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.Runtime;

namespace XEngine.Editor.Core;

/// <summary>Game View integration for the editor-wide shortcut dispatcher.</summary>
internal static class ShortcutIntegration
{
    /// <summary>Toolbar tooltip and compact-menu caption of the toggle; on means the shortcuts are ignored.</summary>
    internal const string ToggleLabel = "Ignore Editor Shortcuts In Play Mode";

    private static readonly ShortcutIntegrationPreference s_preference = new(EditorSettings.Instance);

    /// <summary>Unity-compatible preference: shortcuts may be ignored while a Game view is focused in Play mode.</summary>
    internal static bool ignoreWhenPlayModeFocused
    {
        get => s_preference.ignoreWhenPlayModeFocused;
        set => s_preference.ignoreWhenPlayModeFocused = value;
    }

    internal static bool ShouldSuppressEditorShortcuts
        => ShouldSuppressEditorShortcutsFor(ignoreWhenPlayModeFocused, Application.IsPlaying,
            DockSpace.FocusedPanel is GameViewPanel);

    internal static bool ShouldSuppressEditorShortcutsFor(bool ignoreWhenPlayModeFocused, bool isPlaying,
        bool gameViewFocused)
        => ignoreWhenPlayModeFocused && isPlaying && gameViewFocused;

    internal static void ToggleIgnoreWhenPlayModeFocused()
        => ignoreWhenPlayModeFocused = !ignoreWhenPlayModeFocused;
}

/// <summary>Persists the Game View shortcut preference through the normal editor settings file.</summary>
internal sealed class ShortcutIntegrationPreference(EditorSettings settings)
{
    internal bool ignoreWhenPlayModeFocused
    {
        get => settings.IgnoreShortcutsWhenGameViewFocused;
        set
        {
            if (settings.IgnoreShortcutsWhenGameViewFocused == value) return;
            settings.IgnoreShortcutsWhenGameViewFocused = value;
            settings.Save();
        }
    }
}
