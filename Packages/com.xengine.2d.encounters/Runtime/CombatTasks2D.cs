// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.NodePlay;
using XEngine.Runtime;

namespace XEngine.NodePlay.Tasks;

internal static class TaskActor2D
{
    internal static CombatBrain2D? Get(MonoBehaviour? agent) =>
        agent is { IsDisposed: false } ? agent.GetComponent<CombatBrain2D>() : null;
}

/// <summary>FindTarget2D using the bound combat brain.</summary>
[NPName("FindTarget2D"), NPCategory("2D/Combat")]
public sealed class FindTarget2D : NPConditionTask
{
    protected override bool OnCheck() => TaskActor2D.Get(Agent) is { EnabledInHierarchy: true } brain && !brain.Queued && brain.Senses.Observe();
}

/// <summary>CanSeeTarget2D using the bound combat brain.</summary>
[NPName("CanSeeTarget2D"), NPCategory("2D/Combat")]
public sealed class CanSeeTarget2D : NPConditionTask
{
    protected override bool OnCheck() => TaskActor2D.Get(Agent) is { EnabledInHierarchy: true } brain && brain.Senses.Target is { } target && brain.Senses.Visible && brain.Senses.Selectable(target);
}

/// <summary>CanUseAbility2D using the bound combat brain.</summary>
[NPName("CanUseAbility2D"), NPCategory("2D/Combat")]
public sealed class CanUseAbility2D : NPConditionTask
{
    /// <summary>Granted GAS name or blackboard binding.</summary>
    public NPParameter Skill = new() { InlineValue = "Strike" };
    protected override bool OnCheck() => TaskActor2D.Get(Agent) is { EnabledInHierarchy: true } brain && brain.CanUse(Skill.GetValue(Blackboard, brain.Skill));
}

/// <summary>MoveToTarget2D on the bound actor.</summary>
[NPName("MoveToTarget2D"), NPCategory("2D/Combat")]
public sealed class MoveToTarget2D : NPActionTask
{
    private float _elapsed;
    protected override void OnReset() => _elapsed = 0;
    protected override void OnExecute()
    {
        if (TaskActor2D.Get(Agent) is not { EnabledInHierarchy: true } b) { EndAction(false); return; }
        if (b.Senses.Target is null) EndAction(false);
        else if (b.Senses.Visible && XEngine.Vector.Float2.Distance(b.Transform.Position.XY, b.Senses.LastKnown) <= b.Range)
            EndAction();
        else if (b.Go(b.Senses.LastKnown, Decision2D.Chase) || b.Decision == Decision2D.Blocked) EndAction(false);
        else if ((_elapsed += DeltaOfGraph()) > 12) EndAction(false);
    }
    protected override void OnUpdate() => OnExecute();
    protected override void OnStop(bool interrupted) => TaskActor2D.Get(Agent)?.Stop();
}

/// <summary>Patrol2D on the bound actor.</summary>
[NPName("Patrol2D"), NPCategory("2D/Combat")]
public sealed class Patrol2D : NPActionTask
{
    protected override void OnExecute()
    {
        if (TaskActor2D.Get(Agent) is not { EnabledInHierarchy: true } b) { EndAction(false); return; }
        if (b.Senses.Visible) { EndAction(); return; }
        b.Patrol();
    }
    protected override void OnUpdate() => OnExecute();
    protected override void OnStop(bool interrupted) => TaskActor2D.Get(Agent)?.Stop();
}

/// <summary>KeepDistance2D on the bound actor.</summary>
[NPName("KeepDistance2D"), NPCategory("2D/Combat")]
public sealed class KeepDistance2D : NPActionTask
{
    protected override void OnExecute()
    {
        if (TaskActor2D.Get(Agent) is not { EnabledInHierarchy: true } b) { EndAction(false); return; }
        if (b.Senses.Target is null) EndAction(false); else if (b.KeepDistance()) EndAction();
    }
    protected override void OnUpdate() => OnExecute();
    protected override void OnStop(bool interrupted) => TaskActor2D.Get(Agent)?.Stop();
}

/// <summary>FaceTarget2D on the bound actor.</summary>
[NPName("FaceTarget2D"), NPCategory("2D/Combat")]
public sealed class FaceTarget2D : NPActionTask
{
    protected override void OnExecute()
    {
        if (TaskActor2D.Get(Agent) is not { EnabledInHierarchy: true } b) { EndAction(false); return; }
        b.Face(); EndAction(b.Senses.Visible);
    }
}

/// <summary>UseAbility2D on the bound actor.</summary>
[NPName("UseAbility2D"), NPCategory("2D/Combat")]
public sealed class UseAbility2D : NPActionTask
{
    /// <summary>Granted GAS name or blackboard binding.</summary>
    public NPParameter Skill = new() { InlineValue = "Strike" };
    protected override void OnExecute()
    {
        if (TaskActor2D.Get(Agent) is not { EnabledInHierarchy: true } b) { EndAction(false); return; }
        EndAction(b.Use(Skill.GetValue(Blackboard, b.Skill)));
    }
}

/// <summary>WaitForActionEnd2D on the bound actor.</summary>
[NPName("WaitForActionEnd2D"), NPCategory("2D/Combat")]
public sealed class WaitForActionEnd2D : NPActionTask
{
    protected override void OnExecute()
    {
        if (TaskActor2D.Get(Agent) is not { EnabledInHierarchy: true } b) { EndAction(false); return; }
        if (!b.Busy) EndAction();
    }
    protected override void OnUpdate() => OnExecute();
}

/// <summary>Dodge2D on the bound actor.</summary>
[NPName("Dodge2D"), NPCategory("2D/Combat")]
public sealed class Dodge2D : NPActionTask
{
    protected override void OnExecute()
    {
        if (TaskActor2D.Get(Agent) is not { EnabledInHierarchy: true } b) { EndAction(false); return; }
        EndAction(b.Motor.Dodge());
    }
}

/// <summary>Block2D on the bound actor.</summary>
[NPName("Block2D"), NPCategory("2D/Combat")]
public sealed class Block2D : NPActionTask
{
    protected override void OnExecute()
    {
        if (TaskActor2D.Get(Agent) is not { EnabledInHierarchy: true } b) { EndAction(false); return; }
        b.Motor.Guard(Guard2D.Block);
    }
    protected override void OnUpdate() => OnExecute();
    protected override void OnStop(bool interrupted) => TaskActor2D.Get(Agent)?.Motor.Guard(Guard2D.Open);
}

/// <summary>ReturnHome2D on the bound actor.</summary>
[NPName("ReturnHome2D"), NPCategory("2D/Combat")]
public sealed class ReturnHome2D : NPActionTask
{
    protected override void OnExecute()
    {
        if (TaskActor2D.Get(Agent) is not { EnabledInHierarchy: true } b) { EndAction(false); return; }
        if (b.Go(b.Home, Decision2D.Return)) EndAction();
    }
    protected override void OnUpdate() => OnExecute();
    protected override void OnStop(bool interrupted) => TaskActor2D.Get(Agent)?.Stop();
}
