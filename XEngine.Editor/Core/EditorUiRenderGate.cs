namespace XEngine.Editor.Core;

/// <summary>
/// When to keep the editor Paper pass alive. Skip-present + UI-thread sleep after the
/// 5s background animation left File-menu catchers and widgets on a dead framebuffer —
/// Windows still reported Responding, but the window looked frozen.
/// </summary>
internal static class EditorUiRenderGate
{
    /// <summary>
    /// Seconds to keep presenting after a consumed click so IMGUI mutations applied after
    /// layout (tree expand, foldout, toggle) and their short <c>AnimateBool</c> windows paint
    /// without waiting for the next mouse move.
    /// </summary>
    public const double PaperClickFollowUpSeconds = 0.2;

    public static bool ShouldKeepUiLive(
        bool modalOrMenuOpen,
        bool windowGroupActive,
        bool pointerOverEditor)
        => modalOrMenuOpen || windowGroupActive || pointerOverEditor;

    /// <summary>Queue a repaint for a button edge that has not yet been consumed by Paper.</summary>
    public static bool ShouldInvalidateForPaperInput(bool hasPendingButtonEdge)
        => hasPendingButtonEdge;

    /// <summary>Queue one internal repaint after a Paper callback changed its laid-out state.</summary>
    public static bool ShouldInvalidateForPaperFollowUp(bool needsFollowUpFrame)
        => needsFollowUpFrame;

    public static bool ShouldRegisterClickFollowUpAnimation(bool needsFollowUpFrame)
        => needsFollowUpFrame;

    /// <summary>Keep the main presentation alive while an Inspector asset animation is playing.</summary>
    public static bool ShouldInvalidateForInspectorPreview(bool hasLiveAnimation)
        => hasLiveAnimation;
}
