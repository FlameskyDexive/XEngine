using XEngine.Animation;
using XEngine.OrigamiUI;

namespace XEngine.Editor.GUI;

internal sealed record AnimationPreviewBindingMessage(string Text, string Details, bool IsWarning)
{
    internal TooltipContent Tooltip { get; } = new() { Title = "Animation preview", Text = Details, MaxWidth = 360 };
}

public partial class PreviewRenderer
{
    private AnimationClipPlayable? _bindingMessagePlayable;
    private uint _bindingMessageRevision;
    private AnimationPreviewBindingMessage? _bindingMessage;

    // Only a single clip has an unambiguous map. Controller/blend tree coverage is separate.
    // Check the revision so imported-asset rebinds invalidate the cached strings too.
    internal AnimationPreviewBindingMessage? AnimationBindingMessage
    {
        get
        {
            AnimationClipPlayable? playable = _previewClipPlayable;
            if (playable == null) return null;
            if (ReferenceEquals(playable, _bindingMessagePlayable) && _bindingMessageRevision == playable.BindingRevision)
                return _bindingMessage;
            _bindingMessagePlayable = playable;
            _bindingMessageRevision = playable.BindingRevision;
            _bindingMessage = CreateBindingMessage(playable.CaptureBindingDiagnostics());
            return _bindingMessage;
        }
    }

    internal static AnimationPreviewBindingMessage? CreateBindingMessage(AnimationBindingDiagnostics info)
    {
        int total = info.PathTracks, bound = info.BoundPathTracks;
        if (bound == total && !info.Humanoid && info.RootTracks == 0) return null;
        bool unassessed = info.Humanoid || info.RootTracks > 0;
        string text;
        bool warning = bound < total && !unassessed;
        if (warning)
            text = bound == 0 ? "No matching animation tracks. Choose another model."
                : $"Animation tracks: {bound}/{total} match this model.";
        else if (bound < total)
            text = $"Path tracks: {bound}/{total} match; other tracks may animate.";
        else if (info.Humanoid)
            text = "Humanoid preview requires a compatible avatar.";
        else
            text = "Root tracks follow the clip's root motion settings.";
        string details = $"Transform paths: {info.BoundTransformTracks}/{info.TransformTracks}\n"
            + $"Blend shapes: {info.BoundBlendShapeTracks}/{info.BlendShapeTracks}\n"
            + $"Properties: {info.BoundPropertyTracks}/{info.PropertyTracks}\n"
            + $"Model-root tracks: {info.RootTracks}; root motion bound: {info.ModelRootMotionBound}.\n"
            + "Counts describe keyed path bindings, not retargeting quality.";
        if (info.Humanoid) details += "\nHumanoid muscle coverage is not assessed by these counts.";
        if (!string.IsNullOrEmpty(info.MissingExamples)) details += "\nUnmatched examples:\n" + info.MissingExamples;
        return new(text, details, warning);
    }

    private void ClearAnimationBindingMessage()
    {
        _bindingMessagePlayable = null;
        _bindingMessageRevision = 0;
        _bindingMessage = null;
    }
}
