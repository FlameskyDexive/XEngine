using XEngine.Editor.Core;
using XEngine.OrigamiUI;
using XEngine.PaperUI;

namespace XEngine.Editor.GUI.Panels;

public partial class AnimationClipWindow
{
    private bool CanHandleAnimationKeyboard(Paper paper)
        => ReferenceEquals(DockSpace.FocusedPanel, this)
            && _model.Clip is { IsDisposed: false }
            && _model.Root is not { IsDisposed: true }
            && !_showAddProperty
            && !Modal.IsOpen
            && !TextFieldOwnsKeyboard(paper)
            && !paper.WantsCaptureKeyboard
            && !ShortcutManager.IsRebinding
            && !ShortcutIntegration.ShouldSuppressEditorShortcuts;
}
