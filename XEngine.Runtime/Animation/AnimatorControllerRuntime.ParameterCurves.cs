namespace XEngine.Animation;

public sealed partial class AnimatorControllerRuntime
{
    private readonly AnimatorParameterCurveTracker _parameterCurves;
    private ulong _parameterCurveEvaluation;

    /// <summary>Whether a real curve write controls this shared parameter in the latest
    /// evaluation. Early-return and synchronized paths do not invent curve writes.</summary>
    public bool IsParameterControlledByCurve(int parameterIndex) => _parameterCurves.IsControlled(parameterIndex);

    internal bool IsCurveWriteCurrent(ulong evaluation, ulong entry, ulong fadeRevision)
        => evaluation == _parameterCurveEvaluation && entry == _graphGeneration
            && _currentPlayable != null && _currentPlayable.FadeRevision == fadeRevision;
}
