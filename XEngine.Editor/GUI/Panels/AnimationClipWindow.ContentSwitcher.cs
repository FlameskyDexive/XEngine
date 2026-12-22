using System;
using System.Drawing;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.Core;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Vector;
using TextAlignment = XEngine.PaperUI.TextAlignment;
using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.Panels;

public partial class AnimationClipWindow
{
    // Compact segmented mode toggle: 80px items, square corners, left divider only.
    private const float ContentSwitcherWidth = 160f;
    private const float ContentSwitcherHeight = 22f;
    // Dark palette overrides the base button-group theme tier.
    private static readonly Color ModeBackground = Color.FromArgb(60, 60, 60);
    private static readonly Color ModeHover = Color.FromArgb(70, 70, 70);
    private static readonly Color ModeChecked = Color.FromArgb(100, 100, 100);
    private static readonly Color ModeBorder = Color.FromArgb(35, 35, 35);
    private static readonly Color ModeText = Color.FromArgb(238, 238, 238);

    private void DrawContentSwitcher(Paper paper)
    {
        HandleContentSwitcherShortcut(paper);
        using (paper.Row("animclip_content_switcher").Width(ContentSwitcherWidth).Height(ContentSwitcherHeight)
            .ColBetween(0).Enter())
        {
            DrawContentMode(paper, false, "Dopesheet");
            DrawContentMode(paper, true, "Curves");
        }
    }

    private void HandleContentSwitcherShortcut(Paper paper)
    {
        AnimationWindowShortcutRegistration.EnsureRegistered();
        // Require this AnimationWindow to own focus and an enabled clip before triggering the shortcut.
        // Leave text entry, modal search, and shortcut rebinding to their owners.
        if (!ReferenceEquals(DockSpace.FocusedPanel, this)
            || _model.Clip is not { IsDisposed: false }
            || _model.Root is { IsDisposed: true }
            || _showAddProperty
            || TextFieldOwnsKeyboard(paper)
            || paper.WantsCaptureKeyboard
            || ShortcutManager.IsRebinding
            || ShortcutIntegration.ShouldSuppressEditorShortcuts)
            return;

        ShortcutBinding? binding = ShortcutManager.GetBinding(AnimationWindowShortcutRegistration.ShowCurvesId);
        if (binding != null && IsBindingPressed(paper, binding))
            ShowCurves = !ShowCurves;
    }

    private static bool IsBindingPressed(Paper paper, ShortcutBinding binding)
    {
        if (!Enum.TryParse(binding.Key.ToString(), out PaperKey key) || !paper.IsKeyPressed(key)) return false;

        bool ctrl = RuntimeUtils.IsMac()
            ? paper.IsKeyDown(PaperKey.LeftSuper) || paper.IsKeyDown(PaperKey.RightSuper)
            : paper.IsKeyDown(PaperKey.LeftControl) || paper.IsKeyDown(PaperKey.RightControl);
        bool shift = paper.IsKeyDown(PaperKey.LeftShift) || paper.IsKeyDown(PaperKey.RightShift);
        bool alt = paper.IsKeyDown(PaperKey.LeftAlt) || paper.IsKeyDown(PaperKey.RightAlt);
        return binding.Ctrl == ctrl && binding.Shift == shift && binding.Alt == alt;
    }

    private void DrawContentMode(Paper paper, bool curves, string text)
    {
        bool enabled = _model.Clip is { IsDisposed: false } && _model.Root is not { IsDisposed: true };
        bool selected = _showCurves == curves;
        string id = curves ? "animclip_mode_curves" : "animclip_mode_dopesheet";
        Color fill = selected ? ModeChecked : ModeBackground;
        var button = paper.Box(id).Width(80).Height(ContentSwitcherHeight).Rounded(0).BorderWidth(0)
            .Padding(4, 4, 0, 0).BackgroundColor(ModeColor(fill, enabled))
            .Text(text, EditorTheme.DefaultFont!).FontSize(11).TextColor(ModeColor(ModeText, enabled))
            .Alignment(TextAlignment.MiddleCenter).Tooltip("Show " + text);
        if (enabled)
            button.Hovered.BackgroundColor(selected ? ModeChecked : ModeHover).End()
                .OnClick(0, (_, _) =>
                {
                    if (_model.Clip is { IsDisposed: false } && _model.Root is not { IsDisposed: true }) ShowCurves = curves;
                });
        else button.IsNotInteractable();
        using (button.Enter())
            paper.Box(id + "_border").PositionType(PositionType.SelfDirected)
                .Left(-4).Top(0).Width(1).Height(ContentSwitcherHeight)
                .BackgroundColor(ModeColor(ModeBorder, enabled)).IsNotInteractable();
    }

    private static Color ModeColor(Color value, bool enabled)
    {
        if (enabled) return value;
        // Native disabled group opacity is .5. This strip has opaque, flat primitives over a
        // known flat toolbar, so precomposing each color is equivalent to group compositing.
        var backdrop = AnimationEditorChrome.Panel;
        return Color.FromArgb((value.R + backdrop.R) / 2, (value.G + backdrop.G) / 2, (value.B + backdrop.B) / 2);
    }
}

internal static class AnimationWindowShortcutRegistration
{
    internal const string ShowCurvesId = "Animation/ShowCurves";
    private static bool _registered;

    [InitializeOnLoad]
    public static void Register() => EnsureRegistered();

    internal static void EnsureRegistered()
    {
        if (_registered) return;
        ShortcutManager.LoadOverrides();
        // Default Animation view shortcut: C toggles between Curves and Dopesheet.
        ShortcutManager.Register(ShowCurvesId, "Switch Between Curves and Dopesheet", KeyCode.C);
        _registered = true;
    }
}
