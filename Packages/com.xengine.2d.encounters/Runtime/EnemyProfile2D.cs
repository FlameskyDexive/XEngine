// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Vector;
using XEngine.NodePlay.BT;

namespace XEngine.Runtime;

[Serializable]
public sealed class PhaseSkill2D
{
    public string Name = "Strike";
    public float Weight = 1;
    public float Range;
}

[Serializable]
public sealed class BossPhase2D
{
    public string Name = "Enraged";
    public float HealthFraction = .5f;
    public float AfterSeconds;
    public float Speed = 4;
    public float Recovery = .5f;
    public float Invulnerable;
    public bool Armor;
    public PhaseSkill2D[] Skills = [];
    public string Cue = "";
}

[CreateAssetMenu("2D/Enemy Profile")]
public sealed class EnemyProfile2D : ScriptableObject
{
    public Tactic2D Tactic;
    public string Skill = "Strike", Special = "Nova";
    public float Sight = 9, Hearing = 6, Cone = 240, Memory = 2, Speed = 4;
    public float Range = 1.4f, MinimumRange = 1, SpecialRange, Windup = .25f, Recovery = .7f, Leash = 14;
    public float Think = .1f, HitWeight = 4;
    public BossPhase2D[] Phases = [];
    public AssetRef<NPBehaviourTreeAsset> Tree;
    public void Apply(CombatBrain2D b)
    {
        b.Tactic = Tactic;
        if (Tactic == Tactic2D.Graph && b.GetComponent<XEngine.NodePlay.NPRunner>() is { } runner && Tree.Res is { } tree)
        {
            runner.StopBehaviour();
            runner.SetOverrideGraph(tree);
            runner.StartBehaviour();
        }
        b.Skill = Skill;
        b.Special = Special;
        b.Range = Range;
        b.MinimumRange = MinimumRange;
        b.SpecialRange = SpecialRange;
        b.Windup = Windup;
        b.Recovery = Recovery;
        b.Leash = Leash;
        b.ThinkSeconds = Think;
        b.Phases = Phases;
        b.Motor.Speed = Speed;
        if (b.GetComponent<NavMeshAgent2D>() is { } agent) agent.Speed = Speed;
        var s = b.Senses;
        s.Sight = Sight;
        s.Hearing = Hearing;
        s.ViewAngle = Cone;
        s.Memory = Memory;
        s.HitWeight = HitWeight;
    }
}
