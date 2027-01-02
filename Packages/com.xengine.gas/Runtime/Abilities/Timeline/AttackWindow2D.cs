// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Runtime;

namespace XEngine.GAS;

/// <summary>Editor hook for sampling gizmos without executing the timeline.</summary>
public interface IAttackPreview2D
{
    /// <summary>Draw a transient pose and return any binding warning.</summary>
    string? Preview(AttackWindow2D window, float seconds);
}

/// <summary>Implemented by the optional 2D combat package, or a game's own controller.</summary>
public interface IAttackTarget2D
{
    /// <summary>Start a single action on this actor. Definitions can be shared between actors.</summary>
    void Begin(AbilitySpec spec, AttackWindow2D window);
    /// <summary>Advance to a clip-relative authored frame.</summary>
    void Sample(AbilitySpec spec, AttackWindow2D window, int frame);
    /// <summary>Release the action on interrupt, expiry or cancellation.</summary>
    void Finish(AbilitySpec spec, AttackWindow2D window, bool cancelled);
}

/// <summary>How a continuation pays for a timeline's commit tasks. Only Forced bypasses tags.</summary>
public enum ComboPolicy2D { Independent, InheritCost, ShareCooldown, InheritBoth, Forced }

/// <summary>Data on an ongoing timeline clip. All frame ranges are relative to the clip and exclude the end.</summary>
public sealed class AttackWindow2D : OngoingAbilityTask
{
    /// <summary>Optional sprite/bone action. Unassigned clips can drive static areas.</summary>
    public AssetRef<AnimationClip> Animation;
    /// <summary>First active attack frame.</summary>
    public int Start;
    /// <summary>First recovery frame.</summary>
    public int End = 4;
    /// <summary>Positive values reopen a damage pulse every N active frames.</summary>
    public int Repeat;
    /// <summary>Start of temporary invulnerability.</summary>
    public int InvincibleStart;
    /// <summary>First vulnerable frame after the temporary guard.</summary>
    public int InvincibleEnd;
    /// <summary>First frame that can transition to the next combo ability.</summary>
    public int ComboStart;
    /// <summary>First frame outside the combo window.</summary>
    public int ComboEnd;
    /// <summary>GAS action input for an optional combo continuation. Negative disables chaining.</summary>
    public int ComboInput = -1;
    /// <summary>Name of the granted next ability. Uses the owner's normal buffered input.</summary>
    public string NextCombo = "";
    /// <summary>Default checks the destination ability and commits at its configured release frame.</summary>
    public ComboPolicy2D ComboPolicy;
    /// <summary>First frame where a dodge may interrupt this action.</summary>
    public int CancelStart;
    /// <summary>First non-cancellable frame.</summary>
    public int CancelEnd;
    /// <summary>Burst size emitted on each active pulse.</summary>
    public int Burst;

    private static IAttackTarget2D? Target(AbilitySpec spec) =>
        spec.Owner.OwnerGameObject?.GetComponent(typeof(IAttackTarget2D)) as IAttackTarget2D;

    /// <inheritdoc/>
    public override void OnStart(AbilitySpec spec, int startFrame, int endFrame) => Target(spec)?.Begin(spec, this);
    /// <inheritdoc/>
    public override void OnFrame(AbilitySpec spec, int frame, int startFrame, int endFrame) =>
        Target(spec)?.Sample(spec, this, frame - startFrame);
    /// <inheritdoc/>
    public override void OnEnd(AbilitySpec spec, int currentFrame, bool wasCancelled) =>
        Target(spec)?.Finish(spec, this, wasCancelled);
}
